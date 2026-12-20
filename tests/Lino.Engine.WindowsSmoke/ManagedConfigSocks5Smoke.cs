using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedConfigRouteSmoke
{
    internal static async Task RunSocks5Async(string verifiedExe)
    {
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        using var origin=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        origin.Start();
        var upstreamAddress=(IPEndPoint)upstream.LocalEndpoint;
        var originAddress=(IPEndPoint)origin.LocalEndpoint;
        int ingressPort;
        using(var ingress=ReservePort()) ingressPort=((IPEndPoint)ingress.LocalEndPoint!).Port;
        byte[] config=ManagedSingBoxConfig.Build(new SavedProxyProfile(
            Guid.NewGuid(),"Owned SOCKS5 test upstream",$"socks5://{upstreamAddress}"),ingressPort);

        // The origin is reachable, but it must receive no direct TCP connection
        // either during the successful proxy exchange or after upstream refusal.
        using var watch=new CancellationTokenSource();
        var direct=origin.AcceptTcpClientAsync(watch.Token).AsTask();
        try
        {
            await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,_,token)=>
            {
                using(var socket=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token))
                using(var stream=new NetworkStream(socket,ownsSocket:false))
                    await Task.WhenAll(
                        ProbeAsync(stream,originAddress.ToString(),token),
                        ServeFixedSocks5Async(upstream,originAddress,reject:false,token));

                using var denied=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token);
                using var deniedStream=new NetworkStream(denied,ownsSocket:false);
                await Task.WhenAll(
                    ProbeDeniedAsync(deniedStream,originAddress.ToString(),token),
                    ServeFixedSocks5Async(upstream,originAddress,reject:true,token));
            });
        }
        finally
        {
            watch.Cancel();
            try
            {
                using var connected=await direct.WaitAsync(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("The SOCKS5 managed route contacted the origin directly.");
            }
            catch(OperationCanceledException) when (watch.IsCancellationRequested) { }
        }
        Console.WriteLine("PASS SOCKS5 no-auth CONNECT reached the exact owned authority, returned the marker, and refused without direct fallback");
    }

    private static async Task ServeFixedSocks5Async(TcpListener upstream,IPEndPoint origin,
        bool reject,CancellationToken token)
    {
        using var peer=await upstream.AcceptTcpClientAsync(token);
        using var stream=peer.GetStream();
        // RFC 1928 IPv4 TCP CONNECT. This single-target stub never dials
        // any destination and offers only the no-auth method.
        byte[] greeting=new byte[3];
        await stream.ReadExactlyAsync(greeting.AsMemory(),token);
        if(!greeting.AsSpan().SequenceEqual(new byte[]{5,1,0}))
            throw new InvalidOperationException("Expected the pinned SOCKS5 client's single no-auth method.");
        await stream.WriteAsync(new byte[]{5,0}.AsMemory(),token);

        byte[] request=new byte[10];
        await stream.ReadExactlyAsync(request.AsMemory(),token);
        if(!request.AsSpan(0,4).SequenceEqual(new byte[]{5,1,0,1}) ||
           !request.AsSpan(4,4).SequenceEqual(IPAddress.Loopback.GetAddressBytes()) ||
           BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(8,2))!=origin.Port)
            throw new InvalidOperationException("SOCKS5 did not CONNECT to the exact synthetic loopback authority.");
        byte code=reject?(byte)5:(byte)0;
        await stream.WriteAsync(new byte[]{5,code,0,1,127,0,0,1,0,0}.AsMemory(),token);
        if(reject) return;

        string inner=await ReadHeaderAsync(stream,token);
        if(inner!=$"GET /managed-ci HTTP/1.1\r\nHost: {origin}\r\nConnection: close\r\n\r\n")
            throw new InvalidOperationException("The SOCKS5 stub received an unexpected origin request.");
        await WriteAsync(stream,"HTTP/1.1 200 OK\r\nContent-Length: 10\r\nConnection: close\r\n\r\nmanaged-ok",token);
    }
}
