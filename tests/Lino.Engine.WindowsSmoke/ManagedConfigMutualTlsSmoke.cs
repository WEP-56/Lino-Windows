using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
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
    private const string BackendTlsName="lino-owned-tls-backend.invalid";

    internal static async Task RunMutualTlsAsync(string verifiedExe)
    {
        const string authority="lino-owned-tls-marker.invalid:80";
        using var upstream=new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        upstream.Start();
        int ingressPort;
        using(var reserved=ReservePort()) ingressPort=((IPEndPoint)reserved.LocalEndPoint!).Port;
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned TLS fixture",$"http://{upstream.LocalEndpoint}");

        DateTimeOffset now=DateTimeOffset.UtcNow;
        using var authorityKey=RSA.Create(2048);
        var rootRequest=new CertificateRequest("CN=Lino disposable backend CA "+Guid.NewGuid().ToString("N"),
            authorityKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey,false));
        using var ca=rootRequest.CreateSelfSigned(now.AddMinutes(-5),now.AddHours(1));
        using var serverKey=RSA.Create(2048);
        using var server=IssueMutualTlsLeaf(ca,serverKey,BackendTlsName,forServer:true,now);
        using var clientKey=RSA.Create(2048);
        using var leaf=IssueMutualTlsLeaf(ca,clientKey,"Lino disposable backend client",forServer:false,now);
        using var client=ForWindowsTls(leaf);
        byte[] config=WithFixtureMutualTls(route,ingressPort,ca,server,serverKey);
        try
        {
            await WithPinnedAsync(verifiedExe,config,ingressPort,async (child,_,token)=>
            {
                using(var watch=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    var upstreamContact=upstream.AcceptTcpClientAsync(watch.Token).AsTask();
                    try
                    {
                        using var socket=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token);
                        using var stream=new NetworkStream(socket,ownsSocket:false);
                        using var tls=new SslStream(stream,leaveInnerStreamOpen:true);
                        // Exactly the same server trust as the positive control,
                        // but this client does not provide a certificate.
                        try
                        {
                            await tls.AuthenticateAsClientAsync(BackendTlsOptions(ca,client:null),token);
                            throw new InvalidOperationException("The backend accepted TLS without the client identity.");
                        }
                        catch(Exception error) when(error is AuthenticationException or IOException) { }
                    }
                    finally
                    {
                        watch.Cancel();
                        if(await WasContactedAsync(upstreamContact,watch.Token))
                            throw new InvalidOperationException("An unauthenticated TLS peer reached the upstream.");
                    }
                }
                using var verified=await OwnedLoopbackConnection.ConnectAsync(child,ingressPort,token);
                using var network=new NetworkStream(verified,ownsSocket:false);
                using var authenticated=new SslStream(network,leaveInnerStreamOpen:true);
                await authenticated.AuthenticateAsClientAsync(BackendTlsOptions(ca,client),token);
                if(!authenticated.IsMutuallyAuthenticated)
                    throw new InvalidOperationException("The expected client identity was not used by TLS.");
                await Task.WhenAll(
                    ProbeAsync(authenticated,authority,token),
                    ServeFixedUpstreamAsync(upstream,authority,token));
            },TimeSpan.FromSeconds(25));
        }
        finally { CryptographicOperations.ZeroMemory(config); }
        Console.WriteLine("PASS private-CA TLS rejected an unauthenticated backend peer; mutually authenticated peer returned the exact owned marker");
    }

    private static byte[] WithFixtureMutualTls(SavedProxyProfile route,int port,X509Certificate2 ca,
        X509Certificate2 server,RSA serverKey)
    {
        var config=JsonNode.Parse(ManagedSingBoxConfig.BuildForTemporaryBrowser(route,port))!.AsObject();
        var inbound=config["inbounds"]!.AsArray().Single()!.AsObject();
        inbound["tls"]=JsonSerializer.SerializeToNode(new
        {
            enabled=true,
            certificate=new[]{server.ExportCertificatePem()},
            key=new[]{serverKey.ExportPkcs8PrivateKeyPem()},
            client_authentication="require-and-verify",
            client_certificate=new[]{ca.ExportCertificatePem()},
            min_version="1.2",
            max_version="1.2"
        });
        return JsonSerializer.SerializeToUtf8Bytes(config);
    }

    private static SslClientAuthenticationOptions BackendTlsOptions(X509Certificate2 ca,X509Certificate2? client)
    {
        var chain=new X509ChainPolicy
        {
            TrustMode=X509ChainTrustMode.CustomRootTrust,
            RevocationMode=X509RevocationMode.NoCheck, // No online revocation for the disposable CA.
            DisableCertificateDownloads=true
        };
        chain.CustomTrustStore.Add(ca);
        return new SslClientAuthenticationOptions
        {
            TargetHost=BackendTlsName, // Match SAN; this name is never resolved.
            EnabledSslProtocols=SslProtocols.Tls12,
            AllowTlsResume=false,
            CertificateChainPolicy=chain,
            ClientCertificateContext=client is null ? null :
                SslStreamCertificateContext.Create(client,new X509Certificate2Collection { ca },offline:true)
        };
    }

    private static X509Certificate2 IssueMutualTlsLeaf(X509Certificate2 issuer,RSA key,string name,bool forServer,
        DateTimeOffset now)
    {
        var request=new CertificateRequest("CN="+name,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(forServer?"1.3.6.1.5.5.7.3.1":"1.3.6.1.5.5.7.3.2") },true));
        if(forServer)
        {
            var names=new SubjectAlternativeNameBuilder();
            names.AddDnsName(name);
            request.CertificateExtensions.Add(names.Build());
        }
        using var unsigned=request.Create(issuer,now.AddMinutes(-4),now.AddMinutes(30),RandomNumberGenerator.GetBytes(16));
        return unsigned.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 ForWindowsTls(X509Certificate2 certificate)
    {
        // Schannel does not reliably accept EphemeralKeySet. A transient
        // current-user key container is deleted on disposal; never install trust.
        byte[] pfx=certificate.Export(X509ContentType.Pkcs12);
        try { return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
}
