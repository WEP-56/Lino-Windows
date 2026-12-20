using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace Lino.Windows.Privacy;

/// <summary>A bounded byte relay for a caller-owned local proxy, not a trust boundary by address alone.</summary>
internal sealed class OwnedLoopbackRelay : IAsyncDisposable
{
    private const int WorkerCount=8, Backlog=16, InspectionMilliseconds=500;
    private readonly Socket listener;
    private readonly Process child;
    private readonly int backendPort;
    private readonly Func<int,bool> authorize;
    private readonly Func<int,Func<int?>,CancellationToken,Task>? observeDeniedPeer;
    private readonly CancellationTokenSource accepting=new(), forwarding=new();
    private readonly object lifecycle=new();
    private readonly Task[] workers;
    private readonly Task childWatch;
    private Task? disposal;
    private bool denied;

    internal int Port { get; }

    // Caller retains the live Process until disposal completes. Authorization
    // is a fast synchronous check of the observed PID (no blocking I/O).
    // Diagnostic fixture only: the rejected socket is never exposed for I/O.
    internal OwnedLoopbackRelay(Process expectedChild,int backendPort,Func<int,bool> authorizeFrontPeer,
        Func<int,Func<int?>,CancellationToken,Task>? observeDeniedPeer=null)
    {
        ArgumentNullException.ThrowIfNull(expectedChild);
        ArgumentNullException.ThrowIfNull(authorizeFrontPeer);
        ArgumentOutOfRangeException.ThrowIfLessThan(backendPort,1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(backendPort,IPEndPoint.MaxPort);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (expectedChild.HasExited) throw new IOException("The managed loopback proxy has exited.");

        child=expectedChild;
        this.backendPort=backendPort;
        authorize=authorizeFrontPeer;
        this.observeDeniedPeer=observeDeniedPeer;
        listener=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            listener.ExclusiveAddressUse=true;
            listener.Bind(new IPEndPoint(IPAddress.Loopback,0));
            listener.Listen(Backlog);
            Port=((IPEndPoint)listener.LocalEndPoint!).Port;
        }
        catch
        {
            listener.Dispose();
            accepting.Dispose();
            forwarding.Dispose();
            throw;
        }

        // A worker owns at most one accepted connection; excess arrivals
        // wait in the bounded kernel backlog, not in a managed task queue.
        workers=new Task[WorkerCount];
        for(int i=0;i<workers.Length;i++) workers[i]=AcceptAsync();
        childWatch=WatchChildAsync();
    }

    // Irrevocable: close active links and reject future connections while
    // retaining the listener, so an old browser cannot hit a reused port.
    internal void Deny()
    {
        lock(lifecycle)
        {
            if (denied) return;
            denied=true;
            forwarding.Cancel();
        }
    }

    private async Task WatchChildAsync()
    {
        try { await child.WaitForExitAsync(accepting.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (accepting.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        finally { Deny(); }
    }

    private async Task AcceptAsync()
    {
        while(!accepting.IsCancellationRequested)
        {
            Socket front;
            try { front=await listener.AcceptAsync(accepting.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (accepting.IsCancellationRequested) { return; }
            catch (ObjectDisposedException) when (accepting.IsCancellationRequested) { return; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            { continue; }
            catch (SocketException) { Deny(); return; }

            using (front)
            {
                if (forwarding.IsCancellationRequested) continue;
                try { await ForwardAsync(front,forwarding.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or
                    OperationCanceledException or TimeoutException or Win32Exception)
                {
                    // Reject/retire this link without logging request data.
                }
            }
        }
    }

    private async Task ForwardAsync(Socket front,CancellationToken stop)
    {
        using var closeFront=stop.Register(CloseSocket,front);
        using (var inspect=CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            inspect.CancelAfter(InspectionMilliseconds);
            var elapsed=Stopwatch.StartNew();
            int? peer;
            while ((peer=LoopbackTcpOwner.TryGetPeerProcessId(front)) is null)
                await Task.Delay(25,inspect.Token).ConfigureAwait(false);
            inspect.Token.ThrowIfCancellationRequested();
            bool allowed;
            try { allowed=authorize(peer.Value); }
            catch (Exception) { return; } // An unavailable policy never authorizes a client.
            if (!allowed)
            {
                if (observeDeniedPeer is not null && !inspect.IsCancellationRequested &&
                    elapsed.ElapsedMilliseconds<InspectionMilliseconds)
                {
                    int open=1;
                    int? Recheck()=>Volatile.Read(ref open)==1 && !inspect.IsCancellationRequested &&
                        elapsed.ElapsedMilliseconds<InspectionMilliseconds ? LoopbackTcpOwner.TryGetPeerProcessId(front) : null;
                    try {await observeDeniedPeer(peer.Value,Recheck,inspect.Token).WaitAsync(inspect.Token).ConfigureAwait(false);}
                    catch (Exception) { } // A diagnostic can never change a denial.
                    finally {Volatile.Write(ref open,0);}
                }
                return;
            }
            inspect.Token.ThrowIfCancellationRequested();
            if (elapsed.ElapsedMilliseconds>=InspectionMilliseconds) return;
            // The callback approves only the exact still-established peer.
            if (LoopbackTcpOwner.TryGetPeerProcessId(front)!=peer) return;
            inspect.Token.ThrowIfCancellationRequested();
            if (elapsed.ElapsedMilliseconds>=InspectionMilliseconds) return;
        }

        using var backend=await OwnedLoopbackConnection.ConnectAsync(child,backendPort,stop).ConfigureAwait(false);
        using var closeBackend=stop.Register(CloseSocket,backend);
        stop.ThrowIfCancellationRequested();
        using var inbound=new NetworkStream(front,ownsSocket:false);
        using var outbound=new NetworkStream(backend,ownsSocket:false);

        // Neither side is read before both ownership/authorization gates pass.
        var request=CopyAsync(inbound,outbound,backend,stop);
        var response=CopyAsync(outbound,inbound,front,stop);
        var first=await Task.WhenAny(request,response).ConfigureAwait(false);
        if (!first.IsCompletedSuccessfully)
        {
            CloseSocket(front);
            CloseSocket(backend);
        }
        await Task.WhenAll(request,response).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream from,Stream to,Socket destination,CancellationToken stop)
    {
        await from.CopyToAsync(to,16*1024,stop).ConfigureAwait(false);
        try { destination.Shutdown(SocketShutdown.Send); } // Let the opposite direction drain.
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private static void CloseSocket(object? socket)
    {
        try { ((Socket)socket!).Dispose(); }
        catch (SocketException) { }
    }

    // Call only after the old browser no longer depends on the reserved port.
    public ValueTask DisposeAsync()
    {
        lock(lifecycle) { return new ValueTask(disposal ??= StopAsync()); }
    }

    private async Task StopAsync()
    {
        Deny();
        accepting.Cancel();
        listener.Dispose();
        try { await Task.WhenAll(workers.Append(childWatch)).ConfigureAwait(false); }
        finally { accepting.Dispose(); forwarding.Dispose(); }
    }
}
