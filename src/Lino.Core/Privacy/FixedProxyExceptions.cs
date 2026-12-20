using System.Globalization;
using System.Net;

namespace Lino.Core.Privacy;

/// <summary>Ordinary fixed-proxy direct exceptions. Not a general Chromium rule language.</summary>
public static class FixedProxyExceptions
{
    public const string Preference="network.fixedProxyExceptions";
    public const int MaxText=2048;
    private const int MaxHosts=16;

    public static string NormalizeHosts(string text)
    {
        if(text.Length>MaxText) throw Invalid();
        var result=new SortedSet<string>(StringComparer.Ordinal);
        foreach(var raw in text.Split([',','，','\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            string host;
            try {host=new IdnMapping {UseStd3AsciiRules=true}.GetAscii(raw).ToLowerInvariant();}
            catch(ArgumentException) {throw Invalid();}
            if(host.Length>253 || !host.Contains('.') || IPAddress.TryParse(host,out _) ||
                host.EndsWith(".localhost",StringComparison.Ordinal) ||
                host.Split('.').Any(label=>label.Length is <1 or >63 || label.StartsWith('-') ||
                    label.EndsWith('-') || label.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-')))
                throw Invalid();
            // Numeric final components include ambiguous browser IP-literal spellings.
            string suffix=host[(host.LastIndexOf('.')+1)..];
            if(!suffix.Any(char.IsAsciiLetter) || suffix.StartsWith("0x",StringComparison.Ordinal)) throw Invalid();
            result.Add(host);
            if(result.Count>MaxHosts) throw Invalid();
        }
        var normalized=string.Join(',',result);
        return normalized.Length<=MaxText?normalized:throw Invalid();
    }

    public static string? Bind(string? endpoint,string text)
    {
        var hosts=NormalizeHosts(text);
        if(hosts.Length==0) return null;
        if(endpoint is null) throw Invalid();
        return ProxyEndpoint.Normalize(endpoint)+"|"+hosts;
    }

    public static string Display(IReadOnlyDictionary<string,string> preferences) =>
        preferences.GetValueOrDefault(Preference)?.Split('|',2) is [_,var hosts] ? hosts : "";

    public static string? RequireBoundHosts(IReadOnlyDictionary<string,string> preferences,string? endpoint)
    {
        if(!preferences.TryGetValue(Preference,out var value)) return null;
        if(value is null || value.Length>MaxText+321 || value.Split('|',2) is not [_,var hosts] ||
            Bind(endpoint,hosts)!=value)
            throw new FormatException("The direct exceptions no longer match this fixed proxy. Clear or review them in Space settings.");
        return hosts;
    }

    public static string BrowserArguments(string endpoint,string? bound)
    {
        var normalized=ProxyEndpoint.Normalize(endpoint);
        if(bound is null) return "--proxy-server="+normalized;
        var hosts=RequireBoundHosts(new Dictionary<string,string> { [Preference]=bound },normalized);
        return "--proxy-server="+normalized+" --proxy-bypass-list="+hosts!.Replace(',',';');
    }

    private static FormatException Invalid() =>
        new("Enter up to 16 exact multi-label domain names, separated by commas or newlines.");
}
