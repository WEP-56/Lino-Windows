namespace Lino.Core.Privacy;

public static class BrowserWebRtcPolicy
{
    // UI stays gated until the product path proves same-profile enable/disable.
    public const bool ProductEnabled=false;
    public const string Preference="privacy.restrictNonProxiedWebRtc";

    public static bool IsEnabled(IReadOnlyDictionary<string,string> preferences) =>
        preferences.TryGetValue(Preference,out var value) && bool.TryParse(value,out var enabled) && enabled;
}
