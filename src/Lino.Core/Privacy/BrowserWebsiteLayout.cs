namespace Lino.Core.Privacy;

/// <summary>Actual webpage layout preference, not a reported device identity or fingerprint control.</summary>
public static class BrowserWebsiteLayout
{
    public const string Preference="websiteLayout";
    public const string Narrow="narrow-responsive";
    public const double NarrowMaxWidth=420;
    public static bool IsNarrow(IReadOnlyDictionary<string,string> prefs) =>
        prefs.GetValueOrDefault(Preference)==Narrow;
}
