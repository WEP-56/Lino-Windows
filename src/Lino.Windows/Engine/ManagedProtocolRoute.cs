using System.Buffers;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Lino.Core.Privacy;
using Lino.Windows.Privacy;

namespace Lino.Windows.Engine;

// An explicit temporary-window protocol selection. Never persisted, used as a
// normal Chromium proxy, or exported to a saved catalog. The non-secret
// internal endpoint is HTTPS-shaped only to reuse the validated authority
// wrapper; it is never used by the ordinary outbound generator.
internal enum ManagedProtocol { Vless, VMess, Shadowsocks, Trojan, Hysteria2 }

internal sealed class ManagedProtocolRoute : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    internal static IReadOnlyList<string> ShadowsocksMethods { get; }=Array.AsReadOnly(new[]
        {"aes-128-gcm","aes-192-gcm","aes-256-gcm","chacha20-ietf-poly1305","xchacha20-ietf-poly1305"});

    private SecureString? secret;
    private int used;
    private readonly ManagedProtocol protocol;
    private readonly string server, serverName;
    private readonly int port;
    private readonly string? method, caPem;

    internal bool SupportsMixedTcpExit=>protocol==ManagedProtocol.Vless;
    internal SavedProxyProfile Profile {get;}
    internal SavedManagedProxyNode? SavedNodeOrigin {get;private set;}
    internal string Label=>protocol switch
    {
        ManagedProtocol.Vless=>"VLESS",ManagedProtocol.VMess=>"VMess",ManagedProtocol.Shadowsocks=>"Shadowsocks",
        ManagedProtocol.Trojan=>"Trojan",ManagedProtocol.Hysteria2=>"Hysteria2",_=>throw Invalid()
    };

    internal ManagedProtocolRoute(ManagedProtocol protocol,string authority,string? tlsServerName,
        string? method,SecureString secret,string? caPem=null)
    {
        this.protocol=protocol;
        if(!Enum.IsDefined(protocol)) throw Invalid();
        // No userinfo, query, path, options, shorthand numeric addresses, or raw flags.
        int colon=authority.StartsWith('[')?authority.IndexOf(']')+1:authority.IndexOf(':');
        if(colon<1 || colon>=authority.Length-1 || authority[colon]!=':') throw Invalid();
        var endpoint=ProxyEndpoint.Normalize("https://"+authority);
        var uri=new Uri(endpoint);
        server=uri.IdnHost.Trim('[',']');
        port=uri.Port;
        if(IPAddress.TryParse(server,out var ip))
        {
            if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
            if(ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) throw Invalid();
        }
        bool shadowsocks=protocol==ManagedProtocol.Shadowsocks;
        if(shadowsocks)
        {
            if(tlsServerName is not (null or "") || caPem is not null ||
                method is null || !ShadowsocksMethods.Contains(method,StringComparer.Ordinal)) throw Invalid();
            this.method=method;
            serverName="";
        }
        else
        {
            if(method is not (null or "")) throw Invalid();
            serverName=string.IsNullOrEmpty(tlsServerName)?server:NormalizeServerName(tlsServerName);
            this.caPem=caPem is null?null:ValidatePublicCa(caPem);
        }
        Profile=new(Guid.NewGuid(),Label,endpoint);
        if(secret.Length is <1 or >256) throw Invalid();
        this.secret=secret.Copy();
        try
        {
            this.secret.MakeReadOnly();
            UseSecret(this.secret,chars=>
            {
                if(chars.Any(char.IsControl) || StrictUtf8.GetByteCount(chars)>1024) throw Invalid();
                if((protocol is ManagedProtocol.Vless or ManagedProtocol.VMess) &&
                    (!Guid.TryParseExact(chars.AsSpan(),"D",out var uuid) || uuid==Guid.Empty)) throw Invalid();
            });
        }
        catch(EncoderFallbackException) {Dispose();throw Invalid();}
        catch {Dispose();throw;}
    }

    internal SavedManagedProxyNode ProtectForReuse(string label,Guid id)
    {
        RequireFor(Profile);
        var metadata=new SavedManagedProxyNode(id,ProxySubscriptionSources.NormalizeName(label),protocol.ToString(),
            Profile.Endpoint,protocol==ManagedProtocol.Shadowsocks?null:serverName,method,"");
        string binding=SavedManagedProxyNodes.BindingDigest(metadata);
        // Sized ahead of any secret write. The optional public CA is stored
        // within the encrypted payload too; no plaintext secret/config file.
        var buffer=new ArrayBufferWriter<byte>(256*1024);
        byte[]? plain=null;
        try
        {
            using(var writer=new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                UseSecret(secret??throw Invalid(),chars=>writer.WriteString("credential",chars.AsSpan()));
                if(caPem is not null) writer.WriteString("ca",caPem);
                writer.WriteEndObject();
                writer.Flush();
            }
            plain=buffer.WrittenSpan.ToArray();
            var protectedPayload=VaultDpapi.ProtectManagedProxyPayload(plain,id,binding);
            var saved=metadata with {ProtectedPayload=protectedPayload};
            SavedManagedProxyNodes.Validate([saved]);
            return saved;
        }
        finally
        {
            if(plain is not null) CryptographicOperations.ZeroMemory(plain);
            buffer.Clear();
        }
    }

    internal static ManagedProtocolRoute OpenSaved(SavedManagedProxyNode node)
    {
        SavedManagedProxyNodes.Validate([node]);
        if(!Enum.TryParse<ManagedProtocol>(node.Protocol,out var kind) || !Enum.IsDefined(kind)) throw Invalid();
        byte[] plain=VaultDpapi.OpenManagedProxyPayload(node.ProtectedPayload,node.Id,SavedManagedProxyNodes.BindingDigest(node));
        var chars=new char[256];
        using var credential=new SecureString();
        try
        {
            var reader=new Utf8JsonReader(plain);
            if(!reader.Read() || reader.TokenType!=JsonTokenType.StartObject ||
                !reader.Read() || reader.TokenType!=JsonTokenType.PropertyName || !reader.ValueTextEquals("credential"u8) ||
                !reader.Read() || reader.TokenType!=JsonTokenType.String) throw Invalid();
            int length=reader.CopyString(chars.AsSpan());
            if(length<1) throw Invalid();
            for(int i=0;i<length;i++) credential.AppendChar(chars[i]);
            if(!reader.Read()) throw Invalid();
            string? ca=null;
            if(reader.TokenType==JsonTokenType.PropertyName && reader.ValueTextEquals("ca"u8))
            {
                if(!reader.Read() || reader.TokenType!=JsonTokenType.String) throw Invalid();
                ca=reader.GetString();
                if(!reader.Read()) throw Invalid();
            }
            if(reader.TokenType!=JsonTokenType.EndObject || reader.Read()) throw Invalid();
            var route=new ManagedProtocolRoute(kind,node.Endpoint["https://".Length..],node.TlsServerName,node.Cipher,credential,ca);
            if(route.Profile.Endpoint!=node.Endpoint ||
                (kind==ManagedProtocol.Shadowsocks?null:route.serverName)!=node.TlsServerName || route.method!=node.Cipher)
            {route.Dispose();throw Invalid();}
            route.SavedNodeOrigin=node;
            return route;
        }
        catch(Exception error) when(error is JsonException or ArgumentException)
        {throw Invalid();}
        finally {Array.Clear(chars);CryptographicOperations.ZeroMemory(plain);}
    }

    internal void RequireFor(SavedProxyProfile selected,int ingressPort=0)
    {
        if(secret is null || Volatile.Read(ref used)!=0 || selected!=Profile || port==ingressPort) throw Invalid();
    }

    internal void WriteOutbound(Utf8JsonWriter writer,string tag,int ingressPort,string? detourTag=null)
    {
        RequireFor(Profile,ingressPort);
        if(detourTag is not null && (!SupportsMixedTcpExit || tag!="saved-upstream" || detourTag!="saved-first-hop"))throw Invalid();
        var protectedSecret=secret ?? throw Invalid();
        if(Interlocked.Exchange(ref used,1)!=0) throw Invalid();
        writer.WriteStartObject();
        writer.WriteString("type",protocol switch
        {
            ManagedProtocol.Vless=>"vless",ManagedProtocol.VMess=>"vmess",ManagedProtocol.Shadowsocks=>"shadowsocks",
            ManagedProtocol.Trojan=>"trojan",ManagedProtocol.Hysteria2=>"hysteria2",_=>throw Invalid()
        });
        writer.WriteString("tag",tag);
        if(detourTag is not null)writer.WriteString("detour",detourTag);
        writer.WriteString("server",server);
        writer.WriteNumber("server_port",port);
        writer.WriteString("network","tcp"); // Only browser TCP destinations, not a VPN or UDP isolation.
        if(protocol==ManagedProtocol.Shadowsocks)
            writer.WriteString("method",method);
        if(protocol==ManagedProtocol.VMess)
        {
            writer.WriteString("security","auto");
            writer.WriteNumber("alter_id",0); // AEAD only, no legacy VMess.
        }
        string field=protocol is ManagedProtocol.Vless or ManagedProtocol.VMess?"uuid":"password";
        UseSecret(protectedSecret,chars=>writer.WriteString(field,chars.AsSpan()));
        if(protocol!=ManagedProtocol.Shadowsocks)
        {
            writer.WriteStartObject("tls");
            writer.WriteBoolean("enabled",true);
            writer.WriteBoolean("insecure",false);
            writer.WriteString("server_name",serverName);
            writer.WriteString("min_version","1.2");
            if(caPem is not null)
            {
                writer.WriteStartArray("certificate");
                writer.WriteStringValue(caPem); // Session-only public trust root; no OS trust changes.
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    private static string NormalizeServerName(string value)
    {
        // Reuse the strict authority parser, but reject ports and permit a plain IPv6 address.
        string authority=value.Contains(':') && !value.StartsWith('[')
            ? $"[{value}]" : value;
        var normalized=ProxyEndpoint.Normalize("https://"+authority);
        var uri=new Uri(normalized);
        string host=uri.IdnHost.Trim('[',']');
        if(value.Contains(':') && !IPAddress.TryParse(value.Trim('[',']'),out _)) throw Invalid();
        return host;
    }

    internal static (string Pem,string Subject,string Thumbprint) ReadPublicCa(string path)
    {
        PinnedSingBoxRelease.RejectReparsePath(new FileInfo(path));
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        byte[] bytes=new byte[32769];
        int n=stream.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        if(n>32768) throw Invalid();
        string pem;
        try {pem=StrictUtf8.GetString(bytes,0,n);}
        catch(DecoderFallbackException) {throw Invalid();}
        using var cert=ParsePublicCa(pem);
        return (cert.ExportCertificatePem(),cert.Subject,cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
    }

    internal static string ValidatePublicCa(string pem)
    {
        using var cert=ParsePublicCa(pem);
        return cert.ExportCertificatePem();
    }

    private static X509Certificate2 ParsePublicCa(string pem)
    {
        if(pem.Length is <1 or >32768 || !PemEncoding.TryFind(pem.AsSpan(),out var fields) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("CERTIFICATE".AsSpan()) ||
            pem.AsSpan()[..fields.Location.Start.GetOffset(pem.Length)].Trim().Length!=0 ||
            pem.AsSpan()[fields.Location.End.GetOffset(pem.Length)..].Trim().Length!=0)
            throw Invalid();
        X509Certificate2 certificate;
        try {certificate=X509Certificate2.CreateFromPem(pem);}
        catch(System.Security.Cryptography.CryptographicException) {throw Invalid();}
        var constraints=certificate.Extensions.OfType<X509BasicConstraintsExtension>().ToArray();
        if(certificate.HasPrivateKey || constraints.Length!=1 || !constraints[0].CertificateAuthority)
        {
            certificate.Dispose();
            throw Invalid();
        }
        return certificate;
    }

    public void Dispose()=>Interlocked.Exchange(ref secret,null)?.Dispose();

    private static void UseSecret(SecureString secret,Action<char[]> action)
    {
        var chars=new char[secret.Length];
        IntPtr pointer=Marshal.SecureStringToGlobalAllocUnicode(secret);
        try {Marshal.Copy(pointer,chars,0,chars.Length);action(chars);}
        finally {Array.Clear(chars);Marshal.ZeroFreeGlobalAllocUnicode(pointer);}
    }
    private static FormatException Invalid()=>new("Invalid temporary protocol route, credentials, server identity or public CA.");
}
