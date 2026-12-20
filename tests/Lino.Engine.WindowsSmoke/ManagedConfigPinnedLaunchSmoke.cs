using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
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
            using(connection)
            using(var network=new NetworkStream(connection,ownsSocket:false))
            using(var anonymous=new SslStream(network,leaveInnerStreamOpen:true))
            using(var stopAnonymous=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var forwarded=upstream.AcceptTcpClientAsync(stopAnonymous.Token).AsTask();
                try
                {
                    var withoutClient=child.CreateBackendTlsOptions();
                    withoutClient.ClientCertificateContext=null;
                    try
                    {
                        await anonymous.AuthenticateAsClientAsync(withoutClient,token);
                        throw new InvalidOperationException("The launched backend accepted an anonymous TLS peer.");
                    }
                    catch(Exception error) when(error is AuthenticationException or IOException) { }
                }
                finally
                {
                    stopAnonymous.Cancel();
                    if(await WasContactedAsync(forwarded,stopAnonymous.Token))
                        throw new InvalidOperationException("An anonymous launched backend peer reached upstream.");
                }
            }

            using var owned=await OwnedLoopbackConnection.ConnectAsync(child.Process,ingressPort,token);
            using var stream=await child.OpenAuthenticatedBackendAsync(owned,token);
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
                    using var denied=await child.OpenAuthenticatedBackendAsync(blocked,token);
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
        Console.WriteLine("PASS private pinned launch rejected anonymous TLS, authenticated the owned marker, and denied local destinations");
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
