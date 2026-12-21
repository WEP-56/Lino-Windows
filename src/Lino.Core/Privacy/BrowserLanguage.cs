namespace Lino.Core.Privacy;

/// <summary>A Space's preferred website language, independent of the app UI locale.</summary>
public static class BrowserLanguage
{
    public const string Preference = "privacy.browserLanguage";
    public const string MatchTimeDisplay = "match-site-time-display";
    public static IReadOnlyList<(string Tag, string Label)> Choices { get; } = Array.AsReadOnly(new[]
    {
        ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"), ("en-US", "English (US)"),
        ("en-GB", "English (UK)"), ("ja", "日本語"), ("ko", "한국어"),
        ("fr", "Français"), ("de", "Deutsch"), ("es", "Español"), ("pt-BR", "Português (Brasil)")
    });

    // Selection is a persisted UI mode; Resolve is always an actual BCP-47
    // language or the existing system default. Never pass our mode marker to WebView2.
    public static string? Selection(IReadOnlyDictionary<string, string> preferences)
    {
        if (!preferences.TryGetValue(Preference, out var raw) || string.IsNullOrWhiteSpace(raw))
            return null;
        if (string.Equals(raw,MatchTimeDisplay,StringComparison.Ordinal)) return MatchTimeDisplay;
        foreach (var option in Choices)
            if (string.Equals(option.Tag, raw.Trim(), StringComparison.OrdinalIgnoreCase))
                return option.Tag;
        return null;
    }

    public static string? Resolve(IReadOnlyDictionary<string,string> preferences,string? resolvedProxyZone=null)
    {
        var choice=Selection(preferences);
        if (choice!=MatchTimeDisplay) return choice;
        string? zone=BrowserTimeDisplay.IsFollowingProxy(preferences)?resolvedProxyZone:
            preferences.GetValueOrDefault(BrowserTimeDisplay.Preference);
        return zone switch
        {
            "Asia/Shanghai" => "zh-CN",
            "Asia/Tokyo" => "ja",
            // Edge's supported display languages do not include en-SG.
            "Asia/Singapore" => "en-US",
            "Europe/London" => "en-GB",
            "America/New_York" or "America/Los_Angeles" => "en-US",
            // UTC, system default and unknown zones imply no language.
            _ => null
        };
    }
}
