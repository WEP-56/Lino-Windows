namespace Lino.Core.Privacy;

/// <summary>A Space's preferred website language, independent of the app UI locale.</summary>
public static class BrowserLanguage
{
    public const string Preference = "privacy.browserLanguage";
    public static IReadOnlyList<(string Tag, string Label)> Choices { get; } = Array.AsReadOnly(new[]
    {
        ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"), ("en-US", "English (US)"),
        ("en-GB", "English (UK)"), ("ja", "日本語"), ("ko", "한국어"),
        ("fr", "Français"), ("de", "Deutsch"), ("es", "Español"), ("pt-BR", "Português (Brasil)")
    });

    public static string? Resolve(IReadOnlyDictionary<string, string> preferences)
    {
        if (!preferences.TryGetValue(Preference, out var raw) || string.IsNullOrWhiteSpace(raw))
            return null;
        foreach (var option in Choices)
            if (string.Equals(option.Tag, raw.Trim(), StringComparison.OrdinalIgnoreCase))
                return option.Tag;
        return null;
    }
}
