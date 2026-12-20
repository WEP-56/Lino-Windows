using System.Globalization;

namespace Lino.Core.Privacy;

/// <summary>A cookie-domain comparison, not an origin or a registrable-site comparison.</summary>
public static class SiteCookieScope
{
    public static string? NormalizeHost(string? input)
    {
        if (input is null) return null;
        var host=input.Trim().TrimEnd('.');
        if (host.Length is 0 or > 253 || host.StartsWith('.') || host.Any(char.IsWhiteSpace)) return null;
        try
        {
            string ascii=new IdnMapping { UseStd3AsciiRules=true }.GetAscii(host);
            return Uri.CheckHostName(ascii) is UriHostNameType.Dns or UriHostNameType.IPv4
                ? ascii.ToLowerInvariant() : null;
        }
        catch(ArgumentException) {return null;}
    }

    public static bool IsExactDomain(string normalizedHost,string cookieDomain) =>
        string.Equals(normalizedHost,NormalizeHost(cookieDomain.TrimStart('.')),StringComparison.Ordinal);
}
