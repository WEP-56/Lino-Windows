namespace Lino.Core.Privacy;

public static class BrowserWebRtcPolicy
{
    // Native hosted ordinary-Space A/B/A' with same-UDF enable/recovery passed.
    // Still opt-in per Space; failure to verify the runtime blocks navigation.
    public const bool ProductEnabled=true;
    public const string Preference="privacy.restrictNonProxiedWebRtc";

    public static bool IsEnabled(IReadOnlyDictionary<string,string> preferences) =>
        preferences.TryGetValue(Preference,out var value) && bool.TryParse(value,out var enabled) && enabled;
}
