using Lino.Core.Privacy;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    public Task<int> ClearSpaceHostCookiesAsync(string spaceId,string host)
    {
        var normalized=SiteCookieScope.NormalizeHost(host) ?? throw new ArgumentException("Enter a host name, not a URL.",nameof(host));
        var cookies=NormalSpaceProfile(spaceId).CookieManager;
        return ClearAsync();

        async Task<int> ClearAsync()
        {
            // No URL filter here: a URL at "/" excludes cookies scoped to other paths.
            // Inspect domain metadata only; neither the UI nor logs receive cookie values.
            var entries=await cookies.GetCookiesAsync("");
            int count=0;
            foreach(var cookie in entries)
                if(SiteCookieScope.IsExactDomain(normalized,cookie.Domain))
                {
                    cookies.DeleteCookie(cookie);
                    count++;
                }
            return count;
        }
    }
}
