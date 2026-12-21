using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lino.Core.Privacy;

namespace Lino.Windows.Engine;

// One fresh CA and pair of distinct leaves per child. No trust-store changes.
// The server key is used only while generating the child's stdin configuration.
internal sealed class BackendTlsMaterial : IDisposable
{
    private const string ServerName="lino-managed-backend.invalid";
    private readonly X509Certificate2 _ca;
    private readonly X509Certificate2 _client;
    private readonly SslStreamCertificateContext _clientContext;
    private int _disposed;

    private BackendTlsMaterial(X509Certificate2 ca,X509Certificate2 client)
    {
        _ca=ca;
        _client=client;
        _clientContext=SslStreamCertificateContext.Create(client,new X509Certificate2Collection{ca},offline:true);
    }

    internal static BackendTlsMaterial Create(SavedProxyProfile profile,int ingressPort,out byte[] config,
        ManagedUpstreamCredentials? credentials=null,SavedProxyProfile? secondHop=null,ManagedProtocolRoute? protocol=null)
    {
        var now=DateTimeOffset.UtcNow;
        using var caKey=RSA.Create(2048);
        var rootRequest=new CertificateRequest("CN=Lino backend "+Guid.NewGuid().ToString("N"),
            caKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey,false));
        using var root=rootRequest.CreateSelfSigned(now.AddMinutes(-5),now.AddHours(25));
        using var serverKey=RSA.Create(2048);
        using var server=IssueLeaf(root,serverKey,ServerName,forServer:true,now);
        using var clientKey=RSA.Create(2048);
        using var leaf=IssueLeaf(root,clientKey,"Lino managed backend client",forServer:false,now);

        var ca=X509CertificateLoader.LoadCertificate(root.RawData);
        try
        {
            var client=ImportTemporaryWindowsClientKey(leaf);
            try
            {
                var material=new BackendTlsMaterial(ca,client);
                config=ManagedSingBoxConfig.BuildForTemporaryBrowser(profile,ingressPort,new(
                    [server.ExportCertificatePem()],[serverKey.ExportPkcs8PrivateKeyPem()],[ca.ExportCertificatePem()]),credentials,secondHop,protocol);
                return material;
            }
            catch {client.Dispose();throw;}
        }
        catch {ca.Dispose();throw;}
    }

    internal SslClientAuthenticationOptions CreateClientOptions()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed)!=0,this);
        var chain=new X509ChainPolicy
        {
            TrustMode=X509ChainTrustMode.CustomRootTrust,
            RevocationMode=X509RevocationMode.NoCheck, // Isolated short-lived CA, no network revocation.
            DisableCertificateDownloads=true
        };
        chain.CustomTrustStore.Add(_ca);
        return new SslClientAuthenticationOptions
        {
            TargetHost=ServerName,
            EnabledSslProtocols=SslProtocols.Tls12,
            AllowTlsResume=false,
            CertificateChainPolicy=chain,
            ClientCertificateContext=_clientContext
        };
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref _disposed,1)!=0) return;
        _client.Dispose();
        _ca.Dispose();
    }

    private static X509Certificate2 IssueLeaf(X509Certificate2 issuer,RSA key,string name,bool forServer,
        DateTimeOffset now)
    {
        var request=new CertificateRequest("CN="+name,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection{new(forServer?"1.3.6.1.5.5.7.3.1":"1.3.6.1.5.5.7.3.2")},true));
        if(forServer)
        {
            var names=new SubjectAlternativeNameBuilder();
            names.AddDnsName(name);
            request.CertificateExtensions.Add(names.Build());
        }
        using var unsigned=request.Create(issuer,now.AddMinutes(-4),now.AddHours(24),RandomNumberGenerator.GetBytes(16));
        return forServer?new X509Certificate2(unsigned):unsigned.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 ImportTemporaryWindowsClientKey(X509Certificate2 leaf)
    {
        // Schannel does not reliably accept EphemeralKeySet. Use a temporary
        // user key container without PersistKeySet rather than a key/runtime file.
        byte[] pfx=leaf.Export(X509ContentType.Pkcs12);
        try {return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet);}
        finally {CryptographicOperations.ZeroMemory(pfx);}
    }
}
