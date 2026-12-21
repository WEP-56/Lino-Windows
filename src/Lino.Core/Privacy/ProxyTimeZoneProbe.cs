using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Lino.Core.Privacy;

/// <summary>One disclosed lookup through one fixed no-auth proxy. The HTTP
/// handler's physical socket callback refuses every other destination even if
/// proxy configuration fails. No browser profile, cookies, redirects, global
/// proxy settings, or exit IP are retained.</summary>
internal static class ProxyTimeZoneProbe
{
    internal static readonly Uri Provider=new("https://ipwho.is/?fields=success,ip,timezone.id");
    private const int MaxBody=16*1024;
    private const string Failure="Could not resolve the fixed proxy's exit time zone. Restart Lino to try again or choose a manual time zone or Follow system.";

    internal static Task<string> ResolveAsync(string endpoint,CancellationToken token) =>
        ResolveCoreAsync(endpoint,Provider,null,token);

    // Only the isolated native fixture supplies its own CA and synthetic
    // provider. No production setting, service URL or trust override.
    internal static Task<string> ResolveFixtureAsync(string endpoint,Uri provider,X509Certificate2 fixtureRoot,
        CancellationToken token)=>ResolveCoreAsync(endpoint,provider,fixtureRoot,token);

    private sealed class FixedProxy(Uri endpoint) : IWebProxy
    {
        public ICredentials? Credentials { get=>null; set { if(value!=null)throw new NotSupportedException(); } }
        public Uri GetProxy(Uri _) => endpoint;
        public bool IsBypassed(Uri _) => false;
    }

    private static string Host(string host)=>host.Trim('[',']');

    private static async Task<string> ResolveCoreAsync(string endpoint,Uri provider,X509Certificate2? fixtureRoot,
        CancellationToken token)
    {
        var proxy=new Uri(ProxyEndpoint.Normalize(endpoint));
        if(proxy.Scheme is not ("http" or "socks5") || provider.Scheme!="https" ||
            !string.IsNullOrEmpty(provider.UserInfo) || provider.Fragment.Length!=0 ||
            proxy.Port==provider.Port && string.Equals(Host(proxy.IdnHost),Host(provider.IdnHost),StringComparison.OrdinalIgnoreCase))
            throw new FormatException("The selected fixed proxy cannot be used to follow exit time.");

        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var chainPolicy=new X509ChainPolicy
        {
            DisableCertificateDownloads=true,
            // Keep system chain validation and hostname checks; no separate
            // certificate download or revocation network connection.
            RevocationMode=X509RevocationMode.NoCheck
        };
        if(fixtureRoot!=null)
        {
            chainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust;
            chainPolicy.CustomTrustStore.Add(fixtureRoot);
        }
        using var handler=new SocketsHttpHandler
        {
            UseProxy=true, Proxy=new FixedProxy(proxy), UseCookies=false,
            AllowAutoRedirect=false, AutomaticDecompression=DecompressionMethods.None,
            Credentials=null, DefaultProxyCredentials=null, PreAuthenticate=false,
            ActivityHeadersPropagator=null,
            ConnectTimeout=TimeSpan.FromSeconds(4), MaxResponseHeadersLength=16,
            SslOptions=new SslClientAuthenticationOptions { CertificateChainPolicy=chainPolicy },
            ConnectCallback=async (context,ct)=>{
                var destination=context.DnsEndPoint;
                if(destination.Port!=proxy.Port ||
                    !string.Equals(Host(destination.Host),Host(proxy.IdnHost),StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException("No direct lookup socket is permitted.");
                var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
                try
                {
                    await socket.ConnectAsync(destination,ct).ConfigureAwait(false);
                    return new NetworkStream(socket,ownsSocket:true);
                }
                catch{socket.Dispose();throw;}
            }
        };
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,provider)
        {
            Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Accept.ParseAdd("application/json");
        try
        {
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token)
                .ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentLength is >MaxBody ||
                response.Content.Headers.ContentEncoding.Count!=0 ||
                !string.Equals(response.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            using var stream=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var bytes=new byte[MaxBody+1];
            int total=0;
            while(total<bytes.Length)
            {
                int n=await stream.ReadAsync(bytes.AsMemory(total),deadline.Token).ConfigureAwait(false);
                if(n==0)break;
                total+=n;
            }
            if(total>MaxBody)throw new InvalidDataException();
            return Parse(bytes.AsMemory(0,total));
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception e) when(e is HttpRequestException or IOException or InvalidDataException or JsonException or
            FormatException or OperationCanceledException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
        {
            // Avoid the raw endpoint, response, exit IP or exception details
            // in browser UI/logs (the provider may return untrusted text).
            throw new InvalidOperationException(Failure,fixtureRoot is null?null:e);
        }
    }

    private static string Parse(ReadOnlyMemory<byte> bytes)
    {
        using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=8});
        var root=json.RootElement;
        static JsonElement Once(JsonElement obj,string key)
        {
            if(obj.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
            JsonElement result=default;
            int count=0;
            foreach(var property in obj.EnumerateObject())
                if(property.NameEquals(key)){result=property.Value;count++;}
            if(count!=1)throw new InvalidDataException();
            return result;
        }
        if(Once(root,"success").ValueKind!=JsonValueKind.True)throw new InvalidDataException();
        var ip=Once(root,"ip");
        var id=Once(Once(root,"timezone"),"id");
        if(ip.ValueKind!=JsonValueKind.String || ip.GetString() is not { Length:>0 and <=64 } text ||
            text.Contains('%') || !IPAddress.TryParse(text,out var address) || !PublicAddress(address) ||
            id.ValueKind!=JsonValueKind.String || id.GetString() is not {} zone ||
            !BrowserTimeDisplay.IsResolvedProxyZoneSupported(zone))
            throw new InvalidDataException();
        // Use only the OS-recognized, syntactically bounded IANA zone. Never retain or display IP.
        return zone;
    }

    private static bool PublicAddress(IPAddress ip)
    {
        if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
        if(IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||
            ip.IsIPv6LinkLocal||ip.IsIPv6Multicast||ip.IsIPv6SiteLocal)return false;
        var b=ip.GetAddressBytes();
        if(b.Length==16)return (b[0]&0xfe)!=0xfc && (b[0]&0xe0)==0x20;
        if(b.Length!=4)return false;
        return b[0] is >0 and <224 and not 10 and not 127 &&
            !(b[0]==169&&b[1]==254) && !(b[0]==172&&b[1] is >=16 and <=31) &&
            !(b[0]==192&&b[1]==168) && !(b[0]==100&&b[1] is >=64 and <=127);
    }
}
