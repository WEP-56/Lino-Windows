using System.Net;
using System.Net.Sockets;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedConfigRouteSmoke
{
    internal static async Task RunPinnedLaunchAsync(string archivePath)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=deadline.Token;
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        const string authority="lino-pinned-allowed.invalid:80";
        using var localTarget=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        localTarget.Start();
        int ingressPort;
        using(var reserved=ReservePort()) ingressPort=((IPEndPoint)reserved.LocalEndPoint!).Port;
        var profile=new SavedProxyProfile(Guid.NewGuid(),"Private pinned launch",$"http://{upstream.LocalEndpoint}");
        await using (var child=await PinnedSingBoxChild.StartAsync(archivePath,profile,ingressPort,token))
        {
            Socket connection;
            for (;;)
            {
                token.ThrowIfCancellationRequested();
                try { connection=await OwnedLoopbackConnection.ConnectAsync(child.Process,ingressPort,token); break; }
                catch(SocketException error) when (error.SocketErrorCode==SocketError.ConnectionRefused)
                {
                    await Task.Delay(40,token);
                }
            }
            using var stream=new NetworkStream(connection,ownsSocket:true);
            await Task.WhenAll(
                ProbeAsync(stream,authority,token),
                ServeFixedUpstreamAsync(upstream,authority,token));
            using var watch=CancellationTokenSource.CreateLinkedTokenSource(token);
            var forbiddenForward=upstream.AcceptTcpClientAsync(watch.Token).AsTask();
            var forbiddenDirect=localTarget.AcceptTcpClientAsync(watch.Token).AsTask();
            try
            {
                foreach(string target in new[]{localTarget.LocalEndpoint.ToString()!,"lino-denied.localhost.:80"})
                {
                    using var blocked=await OwnedLoopbackConnection.ConnectAsync(child.Process,ingressPort,token);
                    using var denied=new NetworkStream(blocked,ownsSocket:false);
                    await ProbeDeniedAsync(denied,target,token);
                }
            }
            finally
            {
                watch.Cancel();
                bool forwarded=await WasContactedAsync(forbiddenForward,watch.Token);
                bool direct=await WasContactedAsync(forbiddenDirect,watch.Token);
                if (forwarded || direct)
                    throw new InvalidOperationException("A blocked browser destination reached the upstream or local target.");
            }
            if (child.Process.HasExited) throw new InvalidOperationException("The private pinned child stopped before Job disposal.");
        }
        Console.WriteLine("PASS private pinned launch delivered the owned marker; local browser destinations got no forwarding or direct access");
    }

    private static async Task<bool> WasContactedAsync(Task<TcpClient> attempt,CancellationToken cancellation)
    {
        try
        {
            using var peer=await attempt.WaitAsync(TimeSpan.FromSeconds(2));
            return true;
        }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested) { return false; }
    }
}
