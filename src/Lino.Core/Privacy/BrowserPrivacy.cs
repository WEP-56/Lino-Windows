using System.Collections.Frozen;
using System.Globalization;

namespace Lino.Core.Privacy;

/// <summary>Offline network request policy. This never inspects page bodies.</summary>
public sealed class BrowserPrivacy
{
    public const string Ads = "privacy.ads", Trackers = "privacy.trackers",
        Regional = "privacy.regional", Annoyances = "privacy.annoyances", AllowedSites = "privacy.allowedSites";
    public const string StrictTracking = "privacy.strictTracking";
    public static bool PrefersStrictTracking(IReadOnlyDictionary<string,string> prefs) =>
        prefs.TryGetValue(StrictTracking,out var value) && bool.TryParse(value,out var enabled) && enabled;

    public static BrowserPrivacy Default { get; } = new();
    private static readonly Lazy<NetworkRules> Rules = new(NetworkRules.ReadBundled);
    private static readonly Lazy<CosmeticRules> Styles = new(CosmeticRules.ReadBundled);
    private static readonly Lazy<ScriptletRules> Scriptlets = new(ScriptletRules.ReadBundled);
    private ScriptletRules? fixtureScriptlets;
    private readonly Lazy<string?> scriptletData;
    internal string ScriptletPolicyKey { get; }
    internal string? ScriptletData()=>scriptletData.Value;
    private string? BuildScriptletData()
    {
        if(_mask==0)return null;
        try { return (fixtureScriptlets??Scriptlets.Value).Payload(_mask,_allow); }
        catch(Exception e) when(e is IOException or InvalidDataException or FormatException or ArgumentException)
        { return null; } // Optional subset fails off without disabling normal filtering.
    }
    internal static BrowserPrivacy ForScriptletFixture(ScriptletRules rules,bool blockAds=true,bool blockTrackers=true,
        IEnumerable<string>? allowedSites=null) =>
        new BrowserPrivacy(blockAds,blockTrackers,blockRegional:false,blockAnnoyances:false,allowedSites:allowedSites)
            { fixtureScriptlets=rules };
    private readonly FrozenSet<string> _allow;
    private readonly int _mask;

    public BrowserPrivacy(bool blockAds = true, bool blockTrackers = true, bool blockRegional = true,
                          bool blockAnnoyances = false, IEnumerable<string>? allowedSites = null)
    {
        // Like the upstream ad blocker, Ads is the master switch. Edge profile tracking
        // prevention is separate from this list and may still be enabled on its own.
        _mask = blockAds ? 1 | (blockTrackers ? 2 : 0) | (blockRegional ? 4 : 0) | (blockAnnoyances ? 8 : 0) : 0;
        _allow = (allowedSites ?? []).Select(NormalizeSite).OfType<string>().ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        ScriptletPolicyKey=_mask.ToString(CultureInfo.InvariantCulture)+"\n"+string.Join('\n',_allow.Order(StringComparer.OrdinalIgnoreCase));
        scriptletData=new(BuildScriptletData);
    }

    public static BrowserPrivacy FromPreferences(IReadOnlyDictionary<string, string> prefs)
    {
        bool IsOn(string key, bool fallback) => prefs.TryGetValue(key, out var text) && bool.TryParse(text, out var b) ? b : fallback;
        prefs.TryGetValue(AllowedSites, out var sites);
        return new(IsOn(Ads,true), IsOn(Trackers,true), IsOn(Regional,true), IsOn(Annoyances,false),
                   sites?.Split([',',';', ' ', '\r','\n','\t'],StringSplitOptions.RemoveEmptyEntries));
    }

    public bool ShouldBlock(string? topLevelUrl, string? resourceUrl, ResourceKind kind = ResourceKind.Unknown)
    {
        // Oversize requests skip this entire filter, not just scoped rules:
        // dropping a large-path exception while enforcing broad blocks could
        // break an explicitly exempt request.
        if (_mask == 0 || resourceUrl is { Length: > 16_384 } || !TryWebHost(resourceUrl, out var uri, out var resource)) return false;
        string? site = TryWebHost(topLevelUrl, out _, out var host) ? host : null;
        if (site != null && IsAllowed(site)) return false;
        return Rules.Value.ShouldBlock(_mask,site,resource,uri,kind);
    }

    public string? CosmeticStyle(string? topLevelUrl) =>
        _mask == 0 || !TryWebHost(topLevelUrl,out _,out var host) || IsAllowed(host) ? null : Styles.Value.Style(_mask,host);

    private bool IsAllowed(string site)
    {
        if (_allow.Count == 0) return false;
        for (int from = 0; from < site.Length;) {
            if (_allow.Contains(site[from..])) return true;
            int dot = site.IndexOf('.',from);
            if (dot < 0) break;
            from = dot+1;
        }
        return false;
    }

    private static bool TryWebHost(string? url, out Uri uri, out string host)
    {
        host = "";
        uri = null!;
        if (!Uri.TryCreate(url,UriKind.Absolute,out var web) || (web.Scheme != "http" && web.Scheme != "https")
            || web.HostNameType != UriHostNameType.Dns) return false;
        try { host = web.IdnHost.TrimEnd('.'); } catch (UriFormatException) { return false; }
        uri = web;
        return host.Length != 0;
    }

    public static string? NormalizeSite(string value)
    {
        string raw = value.Trim().Trim('.'); if (!raw.Contains('.')) return null;
        try {
            var host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(raw);
            return Uri.CheckHostName(host) == UriHostNameType.Dns ? host : null;
        } catch (ArgumentException) { return null; }
    }

}
