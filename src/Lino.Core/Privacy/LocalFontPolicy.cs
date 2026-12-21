namespace Lino.Core.Privacy;

/// <summary>Opt-in denial of the permission-gated Local Font Access API, not font emulation.</summary>
public static class LocalFontPolicy
{
    public const string Preference = "privacy.denyLocalFonts";

    public static bool IsEnabled(IReadOnlyDictionary<string,string> preferences) =>
        preferences.TryGetValue(Preference,out var value) && bool.TryParse(value,out var enabled) && enabled;
}
