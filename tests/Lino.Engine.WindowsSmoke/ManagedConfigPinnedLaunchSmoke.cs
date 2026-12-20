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
        using var origin=ReservePort();
        string authority=origin.LocalEndPoint!.ToString()!;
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
            if (child.Process.HasExited) throw new InvalidOperationException("The private pinned child stopped before Job disposal.");
        }
        Console.WriteLine("PASS private pinned launch delivered the owned HTTP marker and ended through its Job");
    }
}
