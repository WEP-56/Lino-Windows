using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace Lino.Windows.Privacy;

internal static class OwnedLoopbackConnection
{
    // The caller owns expectedChild and must keep that process handle alive.
    // A returned socket belongs to the caller; every failure disposes it here.
    internal static async Task<Socket> ConnectAsync(Process expectedChild,int port,
        CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(expectedChild);
        ArgumentOutOfRangeException.ThrowIfLessThan(port,1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port,IPEndPoint.MaxPort);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedChild.HasExited) throw new IOException("The managed loopback proxy has exited.");
        int expectedPid=expectedChild.Id;

        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        Socket? socket=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),deadline.Token).ConfigureAwait(false);
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                int? owner=LoopbackTcpOwner.TryGetPeerProcessId(socket);
                if (owner.HasValue && owner.Value!=expectedPid)
                    throw new IOException("The loopback connection belongs to a different process.");
                if (expectedChild.HasExited)
                    throw new IOException("The managed loopback proxy has exited.");
                if (owner.HasValue)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var verified=socket;
                    socket=null;
                    return verified;
                }
                await Task.Delay(25,deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out connecting to or verifying the managed loopback proxy.");
        }
        finally { socket?.Dispose(); }
    }
}
