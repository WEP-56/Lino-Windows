namespace Lino.Core.Privacy;

/// <summary>Explicit choices for top-level website time display. Missing means the runtime default.</summary>
public static class BrowserTimeDisplay
{
    public const string Preference = "browserTimeDisplayZone";
    public const string FollowProxyExit = "follow-fixed-proxy-exit";
    public static bool IsFollowingProxy(IReadOnlyDictionary<string,string> prefs) =>
        prefs.GetValueOrDefault(Preference)==FollowProxyExit;
    public static bool IsEligibleProxy(string? endpoint,string? directExceptions) =>
        directExceptions is null && endpoint is not null &&
        (endpoint.StartsWith("http://",StringComparison.Ordinal)||endpoint.StartsWith("socks5://",StringComparison.Ordinal));
    public static bool CanFollowProxy(IReadOnlyDictionary<string,string> prefs,IReadOnlyList<SavedProxyProfile> catalog)
    {
        if(ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs)||prefs.ContainsKey(FixedProxyExceptions.Preference))return false;
        try{return IsEligibleProxy(SavedProxyProfiles.Resolve(prefs,catalog),null);}
        catch(FormatException){return false;}
    }

    // Only offer values covered by the native display canary.
    public static IReadOnlyList<(string Tag, string Label, string ChineseLabel)> Choices { get; } =
        Array.AsReadOnly(new[]
        {
            ("Asia/Shanghai", "Beijing / Shanghai (Asia/Shanghai)", "北京 / 上海（Asia/Shanghai）"),
            ("Asia/Singapore", "Singapore (Asia/Singapore)", "新加坡（Asia/Singapore）"),
            ("Asia/Tokyo", "Tokyo (Asia/Tokyo)", "东京（Asia/Tokyo）"),
            ("UTC", "UTC", "协调世界时 UTC"),
            ("Europe/London", "London (Europe/London)", "伦敦（Europe/London）"),
            ("America/New_York", "New York (America/New_York)", "纽约（America/New_York）"),
            ("America/Los_Angeles", "Los Angeles (America/Los_Angeles)", "洛杉矶（America/Los_Angeles）")
        });

    /// <summary>Provider input must be a bounded IANA identifier that the OS can map and resolve.
    /// Native WebView2 must additionally verify the effective ID before navigation.</summary>
    public static bool IsResolvedProxyZoneSupported(string? value)
    {
        if(IsSupported(value))return true;
        if(value is null || value.Length is <1 or >128 || value.Split('/').Any(part=>
            part.Length==0 || !char.IsAsciiLetter(part[0]) || part.Any(c=>
                !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '+'))))return false;
        return TimeZoneInfo.TryConvertIanaIdToWindowsId(value,out var windowsId) && windowsId is not null &&
            TimeZoneInfo.TryFindSystemTimeZoneById(windowsId,out _);
    }

    public static bool IsSupported(string? value) =>
        value is not null && Choices.Any(option => string.Equals(option.Tag, value, StringComparison.Ordinal));
}
