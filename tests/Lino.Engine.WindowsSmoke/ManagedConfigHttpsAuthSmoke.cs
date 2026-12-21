using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedConfigRouteSmoke
{
    internal static async Task RunHttpsUpstreamAuthAsync(string verifiedExe)
    {
        const string target="lino-owned-https-marker.invalid:80";
        var certificates=CreateFixtureHttpsCertificates();
        using var rootPublic=certificates.Root;
        using var leaf=certificates.Leaf;
        var serverContext=SslStreamCertificateContext.Create(leaf,new X509Certificate2Collection{rootPublic},offline:true);
        string user="fixture-"+Guid.NewGuid().ToString("N"), password=Guid.NewGuid().ToString("N");

        foreach(var (trustFixtureCa, wrongName) in new[]{(true,false),(false,false),(true,true)})
        {
            bool expectSuccess=trustFixtureCa && !wrongName;
            string scenario=expectSuccess?"fixture CA accepted":wrongName?"wrong-name rejection":"untrusted CA rejection";
            void Phase(string stage)=>Console.WriteLine($"Pinned HTTPS {scenario}: {stage}");
            Phase("configure exact owned upstream");
            using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            upstream.Start();
            int ingressPort;
            using(var reserved=ReservePort()) ingressPort=((IPEndPoint)reserved.LocalEndPoint!).Port;
            var route=new SavedProxyProfile(Guid.NewGuid(),"Owned HTTPS upstream",$"https://{upstream.LocalEndpoint}");
            using var protectedPassword=new SecureString();
            foreach(char value in password) protectedPassword.AppendChar(value);
            using var credentials=new ManagedUpstreamCredentials(route,user,protectedPassword);
            using var backendTls=BackendTlsMaterial.Create(route,ingressPort,out byte[] baseConfig,credentials);
            byte[]? config=null;
            try
            {
                var document=JsonNode.Parse(baseConfig)!.AsObject();
                var outbound=document["outbounds"]!.AsArray().Single()!.AsObject();
                // Credentials above came from the production one-shot writer.
                var tls=outbound["tls"]!.AsObject();
                // The untrusted-root control leaves verified production TLS
                // options untouched. Only this disposable test config may trust
                // the fixture CA or use a deliberate mismatched name.
                if(trustFixtureCa) tls["certificate"]=rootPublic.ExportCertificatePem();
                if(wrongName) tls["server_name"]="lino-wrong-https-name.invalid";
                config=JsonSerializer.SerializeToUtf8Bytes(document);
                CryptographicOperations.ZeroMemory(baseConfig);
                await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,_,token)=>
                {
                    await using var relay=new OwnedLoopbackRelay(child,ingressPort,pid=>pid==Environment.ProcessId,
                        backendTlsOptions:backendTls.CreateClientOptions);
                    Phase("pinned child ready; connect test relay");
                    using var frontend=await ConnectFixtureFrontendAsync(relay.Port,token);
                    Phase("test relay accepted local connection; start client and upstream assertions");
                    var client=expectSuccess?ProbeAsync(frontend,target,token):ProbeDeniedAsync(frontend,target,token);
                    var server=ServeHttpsAuthFixtureAsync(upstream,serverContext,target,EncodeFixtureAuth(user,password),
                        expectSuccess,token,Phase);
                    try {await Task.WhenAll(client,server);}
                    finally
                    {
                        Phase($"client={DescribeFixtureTask(client)}; upstream={DescribeFixtureTask(server)}");
                    }
                },TimeSpan.FromSeconds(25));
                if(upstream.Pending()) throw new InvalidOperationException("The HTTPS proxy attempted an unexpected retry.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(baseConfig);
                if(config is not null) CryptographicOperations.ZeroMemory(config);
            }
        }
        Console.WriteLine("PASS HTTPS upstream carried authentication only over validated TLS; untrusted CA and wrong-name peers received no HTTP");
    }

    private static string DescribeFixtureTask(Task task) => task.Exception is { } error
        ? $"{task.Status} ({string.Join(",",error.Flatten().InnerExceptions.Select(cause=>cause.GetType().Name))})"
        : task.Status.ToString();

    internal static (X509Certificate2 Root,X509Certificate2 Leaf) CreateFixtureHttpsCertificates(bool wrongName=false)
    {
        DateTimeOffset now=DateTimeOffset.UtcNow;
        using var rootKey=RSA.Create(2048);
        var rootRequest=new CertificateRequest("CN=Lino HTTPS fixture "+Guid.NewGuid().ToString("N"),rootKey,
            HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey,false));
        using var root=rootRequest.CreateSelfSigned(now.AddMinutes(-5),now.AddHours(1));

        using var leafKey=RSA.Create(2048);
        var leafRequest=new CertificateRequest("CN=127.0.0.1",leafKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();
        if(wrongName)names.AddDnsName("lino-owned-wrong-san.invalid");
        else names.AddIpAddress(IPAddress.Loopback);
        leafRequest.CertificateExtensions.Add(names.Build());
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new("1.3.6.1.5.5.7.3.1")},true));
        using var leafPublic=leafRequest.Create(root,now.AddMinutes(-4),now.AddMinutes(30),RandomNumberGenerator.GetBytes(16));
        using var leafWithKey=leafPublic.CopyWithPrivateKey(leafKey);
        var publicRoot=X509CertificateLoader.LoadCertificate(root.RawData);
        try {return (publicRoot,ForWindowsTls(leafWithKey));}
        catch {publicRoot.Dispose();throw;}
    }

    internal static async Task ServeHttpsAuthFixtureAsync(TcpListener upstream,SslStreamCertificateContext serverContext,
        string authority,string expected,bool expectSuccess,CancellationToken token,Action<string>? phase=null)
    {
        using var peer=await upstream.AcceptTcpClientAsync(token);
        phase?.Invoke("owned upstream accepted TCP");
        var first=new byte[1];
        if(await peer.Client.ReceiveAsync(first.AsMemory(),SocketFlags.Peek,token)!=1 || first[0]!=0x16)
            throw new InvalidOperationException("The HTTPS upstream did not start with a TLS handshake record.");
        phase?.Invoke("owned upstream observed TLS handshake, not plaintext");
        using var network=peer.GetStream();
        using var stream=new SslStream(network,leaveInnerStreamOpen:true);
        try
        {
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext=serverContext,
                EnabledSslProtocols=SslProtocols.Tls12,
                AllowTlsResume=false
            },token);
        }
        catch(Exception error) when(!expectSuccess && error is (AuthenticationException or IOException))
        {
            phase?.Invoke("TLS refused before HTTP");
            return; // Rejected during TLS, before any HTTP credentials could be received.
        }
        if(!expectSuccess) throw new InvalidOperationException("An invalid HTTPS upstream certificate completed TLS.");
        phase?.Invoke("TLS authenticated; check synthetic HTTP credentials and marker");
        await ServeFixtureHttpAuthStreamAsync(stream,authority,expected,required:expected,token);
        phase?.Invoke("upstream finished exact authenticated marker response");
    }
}
