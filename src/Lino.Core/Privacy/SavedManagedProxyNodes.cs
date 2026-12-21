using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lino.Core.Privacy;

// Metadata is sufficient to display a named advanced node without opening its
// credential. Endpoint is an HTTPS-shaped canonical authority carrier, never
// a binding to an ordinary WebView2 proxy. Payload is DPAPI ciphertext only.
public sealed record SavedManagedProxyNode(Guid Id,string Name,string Protocol,string Endpoint,
    string? TlsServerName,string? Cipher,string ProtectedPayload)
{
    public override string ToString()=>"Saved managed proxy node (protected)";
}
public sealed record ManagedProxyNodeSnapshot(long Revision,IReadOnlyList<SavedManagedProxyNode> Nodes);

public static class SavedManagedProxyNodes
{
    public const int MaxNodes=64;
    private static readonly string[] Protocols=["Vless","VMess","Shadowsocks","Trojan","Hysteria2"];
    private static readonly string[] Ciphers=["aes-128-gcm","aes-192-gcm","aes-256-gcm","chacha20-ietf-poly1305","xchacha20-ietf-poly1305"];

    public static void ValidateMetadata(SavedManagedProxyNode node)
    {
        if(node.Id==Guid.Empty || node.Name is null || ProxySubscriptionSources.NormalizeName(node.Name)!=node.Name ||
            node.Protocol is null || !Protocols.Contains(node.Protocol,StringComparer.Ordinal) ||
            node.Endpoint is null || !node.Endpoint.StartsWith("https://",StringComparison.Ordinal) ||
            ProxyEndpoint.Normalize(node.Endpoint)!=node.Endpoint)
            throw new FormatException("Invalid protected managed proxy node metadata.");
        if(node.Protocol=="Shadowsocks")
        {
            if(node.TlsServerName is not null || node.Cipher is null || !Ciphers.Contains(node.Cipher,StringComparer.Ordinal))
                throw new FormatException("Invalid Shadowsocks node metadata.");
        }
        else if(node.Cipher is not null || string.IsNullOrEmpty(node.TlsServerName) || node.TlsServerName.Length>253 ||
            node.TlsServerName.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))
            throw new FormatException("Invalid TLS managed proxy metadata.");
    }

    public static string BindingDigest(SavedManagedProxyNode node)
    {
        ValidateMetadata(node);
        // The DPAPI entropy changes if any credential routing field or the
        // record identity is modified. Copying a blob to an unrelated proxy
        // cannot cause a credential to be sent to the new authority.
        var binding=JsonSerializer.Serialize(new {node.Id,node.Name,node.Protocol,node.Endpoint,node.TlsServerName,node.Cipher});
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
    }

    public static void Validate(IReadOnlyList<SavedManagedProxyNode> nodes)
    {
        if(nodes.Count>MaxNodes) throw new FormatException("Too many saved managed proxy nodes.");
        var ids=new HashSet<Guid>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var node in nodes)
        {
            if(node is null) throw new FormatException("Invalid saved managed node.");
            ValidateMetadata(node);
            if(!ids.Add(node.Id) || !names.Add(node.Name) || node.ProtectedPayload is null ||
                node.ProtectedPayload.Length is <4 or >131_072)
                throw new FormatException("Invalid protected node catalog.");
            byte[] cipher=new byte[98_304];
            if(!Convert.TryFromBase64String(node.ProtectedPayload,cipher,out int n) || n is <1 or >98_304 ||
                !Convert.ToBase64String(cipher,0,n).Equals(node.ProtectedPayload,StringComparison.Ordinal))
                throw new FormatException("Invalid protected node payload.");
        }
    }
}
