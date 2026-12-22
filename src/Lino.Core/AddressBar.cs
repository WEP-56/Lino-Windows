namespace Lino.Core;

/// <summary>Local resolution only: typing does not transmit anything to a suggestion provider.</summary>
public static partial class AddressBar
{
    private static readonly Dictionary<string, string> Templates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Google"] = "https://www.google.com/search?q=",
        ["DuckDuckGo"] = "https://duckduckgo.com/?q=",
        ["Bing"] = "https://www.bing.com/search?q=",
        ["Baidu"] = "https://www.baidu.com/s?wd=",
        ["Kagi"] = "https://kagi.com/search?q=",
        ["YouTube"] = "https://www.youtube.com/results?search_query=",
        ["ChatGPT"] = "https://chatgpt.com/?q=",
        ["Claude"] = "https://claude.ai/?q=",
        ["Grok"] = "https://grok.com/?q=",
        ["Perplexity"] = "https://www.perplexity.ai/search?q=",
        ["Reddit"] = "https://www.reddit.com/search/?q=",
        ["T3Chat"] = "https://t3.chat/new?q=",
        ["X"] = "https://x.com/search?q=",
        ["Gemini"] = "https://gemini.google.com/app?q=",
        ["Copilot"] = "https://copilot.microsoft.com/?q=",
        ["GitHub Copilot"] = "https://github.com/copilot?q=",
        ["Meta AI"] = "https://www.meta.ai/?q=",
    };

    public static IReadOnlyList<string> SearchEngines { get; } = Array.AsReadOnly(Templates.Keys.ToArray());

    public const string SpaceSearchEnginePreference = "search.engine";

    public static IEnumerable<string> AvailableSearchEngines(BrowserSettings settings) =>
        SearchEngines.Concat(settings.CustomSearchEngines.Select(e => e.Name)).Distinct(StringComparer.OrdinalIgnoreCase);

    public static bool TryValidateCustomEngine(string name, string template, out string? error)
    {
        error = "Choose a unique non-empty name that is not a built-in search engine.";
        if (string.IsNullOrWhiteSpace(name) || Templates.ContainsKey(name.Trim())) return false;
        error = "Use a valid HTTP(S) address with one {query} in its path, query string, or fragment.";
        const string marker = "{query}";
        int at = template.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0 || at != template.LastIndexOf(marker, StringComparison.Ordinal) || template.Any(char.IsControl)) return false;
        var a = WebUrl(template.Replace(marker,"alpha",StringComparison.Ordinal));
        var b = WebUrl(template.Replace(marker,"beta",StringComparison.Ordinal));
        if (a == null || b == null || a.Authority != b.Authority || a.Scheme != b.Scheme) return false;
        error = null;
        return true;
    }

    public static Uri? Resolve(string input, BrowserSettings settings, SpaceState? space = null, string? engineOverride = null)
    {
        string engine = engineOverride ?? DefaultSearch(settings,space);
        if (!HasEngine(settings,engine))engine=DefaultSearch(settings,space);
        return ResolveCore(input, engine, CustomTemplate(settings,engine));
    }

    public static Uri? Resolve(string input, string searchEngine = "Google") => ResolveCore(input,searchEngine,null);

    private static Uri? ResolveCore(string input,string searchEngine,string? custom)
    {
        var direct=Classify(input,out var query);
        if(direct!=null || query==null)return direct;
        return QueryUrl(query,searchEngine,custom);
    }

    private static Uri? Classify(string input,out string? query)
    {
        query=null;
        var text = input.Trim();
        if (text.Length == 0 || text.Any(char.IsControl)) return null;
        if (text.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return new Uri("about:blank");
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return WebUrl(text);

        // Never turn local paths, explicit schemes, or URL credentials into public search queries.
        if (text.StartsWith('/') || text.Contains('\\')) return null;
        if (!text.Any(char.IsWhiteSpace))
        {
            var candidate = WebUrl("https://" + text);
            if (candidate is not null && (candidate.Host.Contains('.') || candidate.IsLoopback ||
                    candidate.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6))
            {
                if (candidate.IsLoopback)
                    return WebUrl("http://" + text);
                return candidate;
            }
            if (text.Contains('@') && (text.Contains('/') || text.Contains(':'))) return null;
        }
        int colon = text.IndexOf(':');
        if (colon > 0 && Uri.CheckSchemeName(text[..colon]) &&
            !new[] {"site", "filetype", "intitle", "inurl", "before", "after"}.Contains(text[..colon],StringComparer.OrdinalIgnoreCase)) return null;
        query=text;
        return null;
    }

    private static Uri? QueryUrl(string text,string searchEngine,string? custom)
    {
        var escaped = Uri.EscapeDataString(text);
        if (custom != null) return WebUrl(custom.Replace("{query}",escaped,StringComparison.Ordinal));
        var template = Templates.GetValueOrDefault(searchEngine, Templates["Google"]);
        return new Uri(template + escaped);
    }

    internal static Uri? WebUrl(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            url.Host.Length == 0 || url.UserInfo.Length != 0 || address.Contains('\\')) return null;
        return url;
    }
}
