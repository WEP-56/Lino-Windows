using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedConfigRouteSmoke
{
    internal static async Task RunHttpUpstreamAuthAsync(string verifiedExe)
    {
        const string authority="lino-owned-auth-marker.invalid:80";
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        int ingressPort;
        using(var reserved=ReservePort()) ingressPort=((IPEndPoint)reserved.LocalEndPoint!).Port;
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned authenticated HTTP fixture",$"http://{upstream.LocalEndpoint}");
        string user="fixture-"+Guid.NewGuid().ToString("N");
        string password=Guid.NewGuid().ToString("N");
        string expected=EncodeFixtureAuth(user,password);
        string changed=EncodeFixtureAuth(user,"changed-"+Guid.NewGuid().ToString("N"));

        using var backendTls=BackendTlsMaterial.Create(route,ingressPort,out byte[] baseConfig);
        byte[]? config=null;
        try
        {
            // Fixture-only: add only the standard upstream credentials to the
            // already typed mTLS route. This is not a product config/import API.
            var document=JsonNode.Parse(baseConfig)!.AsObject();
            var outbound=document["outbounds"]!.AsArray().Single()!.AsObject();
            outbound["username"]=user;
            outbound["password"]=password;
            config=JsonSerializer.SerializeToUtf8Bytes(document);
            CryptographicOperations.ZeroMemory(baseConfig);
            await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,_,token)=>
            {
                await using var relay=new OwnedLoopbackRelay(child,ingressPort,pid=>pid==Environment.ProcessId,
                    backendTlsOptions:backendTls.CreateClientOptions);
                using(var client=await ConnectFixtureFrontendAsync(relay.Port,token))
                    await Task.WhenAll(
                        ProbeAsync(client,authority,token),
                        ServeFixtureHttpAuthAsync(upstream,authority,expected,required:expected,token));
                using(var denied=await ConnectFixtureFrontendAsync(relay.Port,token))
                    await Task.WhenAll(
                        ProbeDeniedAsync(denied,authority,token),
                        ServeFixtureHttpAuthAsync(upstream,authority,expected,required:changed,token));
                if(upstream.Pending())
                    throw new InvalidOperationException("An unexpected extra request reached the owned authentication fixture.");
            },TimeSpan.FromSeconds(25));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(baseConfig);
            if(config is not null) CryptographicOperations.ZeroMemory(config);
        }
        Console.WriteLine("PASS exact HTTP upstream authentication returned the local marker; changed credentials failed without an origin request");
    }

    private static async Task<NetworkStream> ConnectFixtureFrontendAsync(int port,CancellationToken token)
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),token);
            return new NetworkStream(socket,ownsSocket:true);
        }
        catch {socket.Dispose();throw;}
    }

    private static async Task ServeFixtureHttpAuthAsync(TcpListener upstream,string authority,
        string expected,string required,CancellationToken token)
    {
        using var peer=await upstream.AcceptTcpClientAsync(token);
        using var stream=peer.GetStream();
        await ServeFixtureHttpAuthStreamAsync(stream,authority,expected,required,token);
    }

    private static async Task ServeFixtureHttpAuthStreamAsync(Stream stream,string authority,
        string expected,string required,CancellationToken token)
    {
        string header=await ReadHeaderAsync(stream,token);
        if(!header.StartsWith($"CONNECT {authority} HTTP/1.1\r\n",StringComparison.Ordinal))
            throw new InvalidOperationException("Expected CONNECT only to the owned authentication marker.");
        const string authHeader="Proxy-Authorization:";
        string[] fields=header.Split("\r\n",StringSplitOptions.None)
            .Where(line=>line.StartsWith(authHeader,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(fields.Length!=1 || !string.Equals(fields[0][authHeader.Length..].Trim(),expected,StringComparison.Ordinal))
            throw new InvalidOperationException("The upstream did not receive exactly the configured synthetic authentication.");
        if(!string.Equals(expected,required,StringComparison.Ordinal))
        {
            // This fixture changes its requirement between the two requests, so
            // the same configured authorization is now rejected. No destination
            // is ever dialed; bytes cannot reach any real origin.
            await WriteAsync(stream,"HTTP/1.1 407 Proxy Authentication Required\r\n"+
                "Proxy-Authenticate: Basic realm=\"lino-fixture\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",token);
            return;
        }

        await WriteAsync(stream,"HTTP/1.1 200 Connection Established\r\n\r\n",token);
        string request=await ReadHeaderAsync(stream,token);
        if(request!=$"GET /managed-ci HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\n\r\n")
            throw new InvalidOperationException("The synthetic origin request changed or contained unexpected headers.");
        await WriteAsync(stream,"HTTP/1.1 200 OK\r\nContent-Length: 10\r\nConnection: close\r\n\r\nmanaged-ok",token);
    }

    private static string EncodeFixtureAuth(string user,string password)
    {
        byte[] bytes=Encoding.ASCII.GetBytes(user+":"+password);
        try {return "Basic "+Convert.ToBase64String(bytes);}
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
}
