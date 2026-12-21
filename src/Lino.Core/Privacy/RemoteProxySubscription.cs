using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Lino.Core.Privacy;

/// <summary>
/// An explicit one-shot subscription fetch, not a browser navigation or
/// background refresher. The URL and returned credential-bearing text are
/// never persisted or returned to the caller. Only typed sanitized draft rows
/// can be saved, and only through the existing explicit catalog Save.
/// </summary>
public static class RemoteProxySubscription
{
    public static Task<(IReadOnlyList<SavedProxyProfile> Profiles,int Unsupported,int Duplicates)> PreviewAsync(
        string url,IReadOnlyList<SavedProxyProfile> existing,CancellationToken caller) =>
        FetchAsync(url,(response,token)=>ReadPreviewAsync(response,existing,token),caller);

    public static Task<AdvancedProxyImportBatch> PreviewAdvancedAsync(string url,CancellationToken caller) =>
        FetchAsync(url,(response,token)=>ReadTypedAsync(response,AdvancedProxySubscriptionContent.Preview,token),caller);

    private static async Task<T> FetchAsync<T>(string url,Func<HttpResponseMessage,CancellationToken,Task<T>> project,CancellationToken caller)
    {
        Uri target=ValidateUrl(url);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(caller);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token=limit.Token;
        using var handler=new SocketsHttpHandler
        {
            UseProxy=false, // Explicitly disclosed in the calling dialog.
            AllowAutoRedirect=false,UseCookies=false,Credentials=null,PreAuthenticate=false,
            AutomaticDecompression=DecompressionMethods.None,MaxResponseHeadersLength=16,
            ConnectTimeout=TimeSpan.FromSeconds(8),
            PooledConnectionLifetime=TimeSpan.Zero,
            // DNS is resolved once for each connection, and the actual socket
            // dials only an address checked in that exact resolution answer.
            ConnectCallback=async (context,ct)=>
            {
                if(context.DnsEndPoint.Port!=443 ||
                    !StringComparer.OrdinalIgnoreCase.Equals(context.DnsEndPoint.Host,target.IdnHost))
                    throw Invalid();
                var answers=await Dns.GetHostAddressesAsync(target.IdnHost,ct).ConfigureAwait(false);
                var ipv4=answers.Where(ip=>ip.AddressFamily==AddressFamily.InterNetwork).Distinct().ToArray();
                // Refuse mixed public/private IPv4 answers, loopback, local and
                // reserved special-use ranges. IPv6 is not connected in this mode.
                if(ipv4.Length is <1 or >16 || ipv4.Any(ip=>!IsPublicIPv4(ip))) throw Invalid();
                foreach(var ip in ipv4)
                {
                    ct.ThrowIfCancellationRequested();
                    var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(ip,443),ct).ConfigureAwait(false);
                        return new NetworkStream(socket,ownsSocket:true);
                    }
                    catch(SocketException) {socket.Dispose();}
                    catch {socket.Dispose();throw;}
                }
                throw Invalid();
            }
        };
        using var http=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,target)
        {
            Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.UserAgent.ParseAdd("Lino-Windows-Subscription/1");
        request.Headers.Accept.ParseAdd("text/plain");
        try
        {
            token.ThrowIfCancellationRequested();
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            return await project(response,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(caller.IsCancellationRequested) {throw;}
        catch(Exception error) when(error is HttpRequestException or IOException or OperationCanceledException or
            SocketException or FormatException or InvalidOperationException)
        {
            // The URL path/query may itself be a subscription credential.
            // Deliberately discard the exception and its inner URL details.
            throw Invalid();
        }
    }

    public static void RequireSupportedUrl(string raw)=>_ = ValidateUrl(raw);

    internal static Uri ValidateUrl(string raw)
    {
        if(string.IsNullOrEmpty(raw) || raw.Length>2048 || !raw.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
            raw.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c=='\\') ||
            !Uri.TryCreate(raw,UriKind.Absolute,out var uri) ||
            uri.Scheme!=Uri.UriSchemeHttps || uri.Port!=443 || uri.UserInfo.Length!=0 ||
            raw.Contains('#') || uri.HostNameType!=UriHostNameType.Dns || uri.IsLoopback ||
            uri.IdnHost.EndsWith('.') || uri.IdnHost.Split('.').Length<2)
            throw Invalid();
        string host=uri.IdnHost.ToLowerInvariant();
        if(host is "localhost" || new[]{"local","localhost","internal","lan","home","invalid","test","example","onion"}
            .Any(suffix=>host.EndsWith("."+suffix,StringComparison.Ordinal)))
            throw Invalid();
        // Refuse ambiguous authority spellings, including encoded host/port.
        int end=raw.IndexOfAny(['/', '?'],8);
        string authority=end<0?raw[8..]:raw[8..end];
        if(authority.Contains('%') || authority.Contains('@') ||
            ProxyEndpoint.Normalize("https://"+authority)!="https://"+host+":443")
            throw Invalid();
        return uri;
    }

    internal static bool IsPublicIPv4(IPAddress address)
    {
        if(address.AddressFamily!=AddressFamily.InterNetwork) return false;
        var a=address.GetAddressBytes();
        return a[0] switch
        {
            0 or 10 or 127 or >=224=>false,
            100 when a[1] is >=64 and <=127=>false,
            169 when a[1]==254=>false,
            172 when a[1] is >=16 and <=31=>false,
            192 when a[1]==0 && a[2] is 0 or 2=>false,
            192 when a[1]==88 && a[2]==99=>false,
            192 when a[1]==168=>false,
            198 when a[1] is 18 or 19=>false,
            198 when a[1]==51 && a[2]==100=>false,
            203 when a[1]==0 && a[2]==113=>false,
            _=>true
        };
    }

    internal static Task<(IReadOnlyList<SavedProxyProfile> Profiles,int Unsupported,int Duplicates)> ReadPreviewAsync(
        HttpResponseMessage response,IReadOnlyList<SavedProxyProfile> existing,CancellationToken token) =>
        ReadTypedAsync(response,text=>SavedProxySubscriptionContent.Preview(text,existing,includeLabels:false),token);

    private static async Task<T> ReadTypedAsync<T>(HttpResponseMessage response,Func<string,T> project,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // No redirects, challenges, partial bodies, compressed responses, or
        // automatic interpretation as executable/raw sing-box configuration.
        if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count!=0 ||
            response.Content.Headers.ContentLength is >SavedProxySubscriptionContent.MaxInputBytes)
            throw Invalid();
        byte[] bytes=new byte[SavedProxySubscriptionContent.MaxInputBytes+1];
        try
        {
            using var content=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            int count=await content.ReadAtLeastAsync(bytes.AsMemory(),bytes.Length,throwOnEndOfStream:false,token).ConfigureAwait(false);
            if(count>SavedProxySubscriptionContent.MaxInputBytes ||
                (response.Content.Headers.ContentLength is long length && length!=count))
                throw Invalid();
            using var bounded=new MemoryStream(bytes,0,count,writable:false);
            string snapshot=SavedProxySubscriptionContent.ReadText(bounded);
            return project(snapshot);
        }
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }

    private static FormatException Invalid()=>new("Expected a reachable public IPv4 HTTPS subscription on port 443, within the text and time limits. No URL was saved.");
}
