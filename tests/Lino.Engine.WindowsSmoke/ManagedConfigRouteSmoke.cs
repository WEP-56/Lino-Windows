using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedConfigRouteSmoke
{
    // Only call with the executable just extracted from the fixture's
    // verified release. The upstream fixture never opens a connection.
    internal static async Task RunAsync(string verifiedExe)
    {
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        int upstreamPort=((IPEndPoint)upstream.LocalEndpoint).Port;
        // Keep the synthetic origin exclusive and unlistened. A direct
        // connection cannot deliver the response, even if one is attempted.
        using var origin=ReservePort();
        string authority=$"127.0.0.1:{((IPEndPoint)origin.LocalEndPoint!).Port}";
        int ingressPort;
        using(var ingress=ReservePort()) ingressPort=((IPEndPoint)ingress.LocalEndPoint!).Port;
        byte[] config=ManagedSingBoxConfig.Build(
            new SavedProxyProfile(Guid.NewGuid(),"Owned CI upstream",$"http://127.0.0.1:{upstreamPort}"),ingressPort);

        await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,job,token)=>
        {
            await using var relay=new OwnedLoopbackRelay(child,ingressPort,pid=>pid==Environment.ProcessId);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,relay.Port),token);
            using var clientStream=new NetworkStream(socket,ownsSocket:false);
            await Task.WhenAll(
                ProbeAsync(clientStream,authority,token),
                ServeFixedUpstreamAsync(upstream,authority,token));
            job.Dispose();
            await child.WaitForExitAsync().WaitAsync(token);
            await VerifyDenyRetainsPortAsync(relay.Port,token);
        });
        Console.WriteLine("PASS generated managed HTTP config reached the exact owned upstream and returned its local response");
    }

    internal static async Task RunTwoHopAsync(string verifiedExe)
    {
        using var first=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        using var second=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        first.Start();
        second.Start();
        var firstEndpoint=(IPEndPoint)first.LocalEndpoint;
        var secondEndpoint=(IPEndPoint)second.LocalEndpoint;
        using var origin=ReservePort();
        string authority=origin.LocalEndPoint!.ToString()!;
        int ingressPort;
        using(var ingress=ReservePort()) ingressPort=((IPEndPoint)ingress.LocalEndPoint!).Port;
        byte[] config=ManagedSingBoxConfig.Build(
            new SavedProxyProfile(Guid.NewGuid(),"Owned first hop",$"http://{firstEndpoint}"),
            new SavedProxyProfile(Guid.NewGuid(),"Owned second hop",$"http://{secondEndpoint}"),ingressPort);

        using var watch=new CancellationTokenSource();
        Task<TcpClient>? unexpected=null;
        try
        {
            await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,_,token)=>
            {
                using(var socket=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token))
                using(var stream=new NetworkStream(socket,ownsSocket:false))
                    await Task.WhenAll(
                        ProbeAsync(stream,authority,token),
                        ServeFirstHopAsync(first,secondEndpoint,authority,reject:false,token),
                        ServeFixedUpstreamAsync(second,authority,token));

                // Keep B reachable and actively observe any unexpected connect
                // throughout the negative control, including child shutdown.
                unexpected=second.AcceptTcpClientAsync(watch.Token).AsTask();
                using var denied=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token);
                using var deniedStream=new NetworkStream(denied,ownsSocket:false);
                await Task.WhenAll(
                    ProbeDeniedAsync(deniedStream,authority,token),
                    ServeFirstHopAsync(first,secondEndpoint,authority,reject:true,token));
            });
        }
        finally
        {
            watch.Cancel();
            if(unexpected!=null)
            {
                try
                {
                    using var contacted=await unexpected.WaitAsync(TimeSpan.FromSeconds(2));
                    throw new InvalidOperationException("First-hop rejection still contacted the second hop.");
                }
                catch(OperationCanceledException) when (watch.IsCancellationRequested) { }
            }
        }
        Console.WriteLine("PASS HTTP two-hop chain carried the exact marker; first-hop rejection returned no marker and never touched hop two");
    }

    internal static async Task RunWebViewFrontendAsync(string archivePath,string profileRoot)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token=deadline.Token;
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        int upstreamPort=((IPEndPoint)upstream.LocalEndpoint).Port;
        int ingressPort;
        using(var ingress=ReservePort()) ingressPort=((IPEndPoint)ingress.LocalEndPoint!).Port;
        var profile=new SavedProxyProfile(Guid.NewGuid(),"Owned WebView frontend upstream",$"http://127.0.0.1:{upstreamPort}");
        await using var child=await PinnedSingBoxChild.StartAsync(archivePath,profile,ingressPort,token);

        // Do not initialize a browser against an unowned or not-yet-ready port.
        // Only startup connection refusal retries; any ownership failure aborts.
        for(;;)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var ready=await OwnedLoopbackConnection.ConnectAsync(child.Process,ingressPort,token);
                ready.LingerState=new LingerOption(true,0);
                break;
            }
            catch(SocketException error) when (error.SocketErrorCode==SocketError.ConnectionRefused)
            {
                await Task.Delay(40,token);
            }
        }

        // This owns deny and WebView retirement. Release the Job and verified
        // file leases only after the same-listener check has fully unwound.
        await WebViewPinnedUtilitySmoke.RunAsync(child.Process,ingressPort,upstream,profileRoot,token);
    }

    private static async Task WithPinnedAsync(string verifiedExe,byte[] config,int ingressPort,
        Func<Process,OwnedProcessJob,CancellationToken,Task> run,TimeSpan? allowance=null)
    {
        using var deadline=new CancellationTokenSource(allowance ?? TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        using var job=OwnedProcessJob.Create();
        var start=new ProcessStartInfo(verifiedExe) {
            WorkingDirectory=Path.GetDirectoryName(verifiedExe)!,
            UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false)
        };
        start.ArgumentList.Add("run");start.ArgumentList.Add("-c");start.ArgumentList.Add("stdin");
        using var child=Process.Start(start)??throw new InvalidOperationException("Could not start the pinned managed-route fixture.");
        var output=child.StandardOutput.ReadToEndAsync();
        var errors=child.StandardError.ReadToEndAsync();
        bool enrolled=false;
        try
        {
            job.EnrollChild(child);
            enrolled=true;
            await child.StandardInput.BaseStream.WriteAsync(config.AsMemory(),token);
            child.StandardInput.Close();
            for(;;)
            {
                token.ThrowIfCancellationRequested();
                if(child.HasExited)
                    throw new InvalidOperationException("Pinned sing-box rejected the managed config: "+await errors.WaitAsync(token));
                try
                {
                    using var ready=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token);
                    ready.LingerState=new LingerOption(true,0);
                    break;
                }
                catch(SocketException e) when (e.SocketErrorCode==SocketError.ConnectionRefused)
                {
                    await Task.Delay(40,token);
                }
            }
            await run(child,job,token);
        }
        finally
        {
            job.Dispose();
            try
            {
                if(!enrolled && !child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await Task.WhenAll(output,errors).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                if(!child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                throw;
            }
        }
    }

    private static async Task ProbeDeniedAsync(Stream stream,string authority,CancellationToken token)
    {
        // Pinned HTTP ingress sends a CONNECT acknowledgement before dialing;
        // use a plain proxy GET so the actual upstream failure is reported as 502.
        await WriteAsync(stream,$"GET http://{authority}/managed-ci HTTP/1.1\r\nHost: {authority}\r\n\r\n",token);
        var header=await ReadHeaderAsync(stream,token);
        if(!header.StartsWith("HTTP/1.1 502 ",StringComparison.Ordinal))
            throw new InvalidOperationException("Rejected first hop did not produce a Bad Gateway response.");
        var body=new byte[12];
        await stream.ReadExactlyAsync(body.AsMemory(),token);
        if(!body.AsSpan().SequenceEqual("Bad Gateway\n"u8))
            throw new InvalidOperationException("Rejected route returned something other than the upstream failure.");
    }

    private static async Task ServeFirstHopAsync(TcpListener listener,IPEndPoint second,string authority,
        bool reject,CancellationToken token)
    {
        using var peer=await listener.AcceptTcpClientAsync(token);
        using var incoming=peer.GetStream();
        var connect=await ReadHeaderAsync(incoming,token);
        if(!connect.StartsWith($"CONNECT {second} HTTP/1.1\r\n",StringComparison.Ordinal))
            throw new InvalidOperationException("Hop one did not receive CONNECT to the exact owned hop two.");
        if(reject)
        {
            await WriteAsync(incoming,"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",token);
            return;
        }

        // The request target never chooses where this fixture dials.
        using var next=new TcpClient(AddressFamily.InterNetwork);
        await next.ConnectAsync(second.Address,second.Port,token);
        using var outgoing=next.GetStream();
        await WriteAsync(incoming,"HTTP/1.1 200 Connection Established\r\n\r\n",token);
        connect=await ReadHeaderAsync(incoming,token);
        if(!connect.StartsWith($"CONNECT {authority} HTTP/1.1\r\n",StringComparison.Ordinal))
            throw new InvalidOperationException("Hop two CONNECT did not target the synthetic origin.");
        await WriteAsync(outgoing,connect,token);
        string established=await ReadHeaderAsync(outgoing,token);
        if(established!="HTTP/1.1 200 Connection Established\r\n\r\n")
            throw new InvalidOperationException("Owned hop two did not establish its socket.");
        await WriteAsync(incoming,established,token);

        string request=await ReadHeaderAsync(incoming,token);
        if(request!=$"GET /managed-ci HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n")
            throw new InvalidOperationException("The chain relayed an unexpected origin request.");
        await WriteAsync(outgoing,request,token);
        string response=await ReadHeaderAsync(outgoing,token);
        if(response!="HTTP/1.1 200 OK\r\nContent-Length: 10\r\nConnection: close\r\n\r\n")
            throw new InvalidOperationException("Owned hop two sent an unexpected reply.");
        byte[] marker=new byte[10];
        await outgoing.ReadExactlyAsync(marker.AsMemory(),token);
        await WriteAsync(incoming,response,token);
        await incoming.WriteAsync(marker.AsMemory(),token);
    }

    private static async Task VerifyDenyRetainsPortAsync(int port,CancellationToken token)
    {
        var frontend=new IPEndPoint(IPAddress.Loopback,port);
        using (var conflicting=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)
            { ExclusiveAddressUse=true })
        {
            try
            {
                conflicting.Bind(frontend);
                throw new InvalidOperationException("Denying forwarding released the old browser's port.");
            }
            catch(SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied) { }
        }

        using var blocked=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await blocked.ConnectAsync(frontend,token);
        int bytes=await blocked.ReceiveAsync(new byte[1].AsMemory(),SocketFlags.None,token);
        if(bytes!=0) throw new InvalidOperationException("The denied frontend returned data.");
        Console.WriteLine("PASS child exit closes new relay clients without releasing the reserved browser port");
    }

    private static Socket ReservePort()
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp) { ExclusiveAddressUse=true };
        try { socket.Bind(new IPEndPoint(IPAddress.Loopback,0)); return socket; }
        catch { socket.Dispose(); throw; }
    }

    private static async Task ProbeAsync(Stream stream,string authority,CancellationToken token)
    {
        await WriteAsync(stream,$"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n",token);
        var connect=await ReadHeaderAsync(stream,token);
        if(!connect.StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal) &&
           !connect.StartsWith("HTTP/1.0 200 ",StringComparison.Ordinal))
            throw new InvalidOperationException("Managed ingress did not establish an HTTP tunnel.");
        await WriteAsync(stream,$"GET /managed-ci HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n",token);
        var response=await ReadHeaderAsync(stream,token);
        if(!response.StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal))
            throw new InvalidOperationException("Managed ingress did not return the synthetic origin response.");
        var body=new byte[10];
        await stream.ReadExactlyAsync(body.AsMemory(),token);
        if(!body.AsSpan().SequenceEqual("managed-ok"u8))
            throw new InvalidOperationException("Managed ingress did not return the exact upstream body.");
    }

    private static async Task ServeFixedUpstreamAsync(TcpListener upstream,string authority,CancellationToken token)
    {
        using var peer=await upstream.AcceptTcpClientAsync(token);
        using var stream=peer.GetStream();
        var header=await ReadHeaderAsync(stream,token);
        if(!header.StartsWith($"CONNECT {authority} HTTP/1.1\r\n",StringComparison.Ordinal))
            throw new InvalidOperationException("Pinned sing-box did not CONNECT to the exact synthetic authority.");
        await WriteAsync(stream,"HTTP/1.1 200 Connection Established\r\n\r\n",token);
        var request=await ReadHeaderAsync(stream,token);
        if(request!=$"GET /managed-ci HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n")
            throw new InvalidOperationException("The fixture got an unexpected origin request.");
        await WriteAsync(stream,"HTTP/1.1 200 OK\r\nContent-Length: 10\r\nConnection: close\r\n\r\nmanaged-ok",token);
    }

    private static ValueTask WriteAsync(Stream stream,string data,CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(data).AsMemory(),token);

    private static async Task<string> ReadHeaderAsync(Stream stream,CancellationToken token)
    {
        var bytes=new byte[4096];
        for(int i=0;i<bytes.Length;i++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(i,1),token);
            if(i>=3 && bytes.AsSpan(i-3,4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(bytes,0,i+1);
        }
        throw new InvalidOperationException("Fixture HTTP header exceeded 4096 bytes.");
    }
}
