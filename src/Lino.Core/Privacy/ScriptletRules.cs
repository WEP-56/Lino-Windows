using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lino.Core.Privacy;

/// <summary>Five fixed operations on explicitly audited top-level ad
/// names and DOM pairs; a row is data, never script code or a property path.</summary>
internal sealed partial class ScriptletRules
{
    private sealed record Rule(int Mask,string Host,string Op,string Key,string Value);
    private readonly Rule[] rules;
    private readonly FrozenSet<string> disabled;
    private readonly bool excludeOwaPath;
    private ScriptletRules(Rule[] rules,FrozenSet<string> disabled,bool excludeOwaPath)
    { this.rules=rules;this.disabled=disabled;this.excludeOwaPath=excludeOwaPath; }

    // Keep this exact allowlist synchronized with import-scriptlet-baseline.ps1.
    private static readonly FrozenSet<string> Constants=new[]{
        "canRunAds=true","adblockcheck=false","isAdBlockerEnabled=false","isAdBlockActive=false",
        "adbEnableForPage=false","shouldOpenPopUp=false","vastEnabled=false","adBlockDetected=false","adBlockEnabled=false"
    }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> Reads=new[]{
        "adsBlocked","ExoLoader","aclib","adcash","AaDetector","BetterJsPop","adBlockDetected",
        "mdp_deblocker","mdpDeBlocker","mdpDeBlockerDestroyer","isAdBlockActive","PopUnder","runAdblock","showADBOverlay"
    }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> Writes=new[]{
        "_pop","openPopUnder","checkAdsStatus","adquestoConfig","AdblockRegixFinder","adBlockEnabled","ai_front"
    }.ToFrozenSet(StringComparer.Ordinal);
    // Complete key/selector pair allowlist: arbitrary CSS, event, consent,
    // paywall, security or navigation attributes cannot become actions.
    private static readonly FrozenSet<string> DomClasses=new[]{
        "async-hide=html","post-ads=.post-content.post-ads","xepo_ads=body","adstrick=.adstrick","track-click=a"
    }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> DomAttrs=new[]{
        "data-block-adblock=.player-wrap","data-block-adblock=.player-wrap[data-block-adblock]","data-ad=a[data-ad]",
        "data-ppcnt_ads=main","data-ads=.player-wrap","data-dotrack=a[data-dotrack]","data-ads_url=[data-ads_url]"
    }.ToFrozenSet(StringComparer.Ordinal);
    [GeneratedRegex(@"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?\z",RegexOptions.NonBacktracking)]
    private static partial Regex HostName();

    internal static ScriptletRules ReadBundled()
    {
        using var stream=typeof(ScriptletRules).Assembly.GetManifestResourceStream("Lino.Core.Privacy.ScriptletRules")
            ?? throw new InvalidDataException("Scriptlet baseline missing.");
        using var reader=new StreamReader(stream);
        return Read(reader);
    }
    internal static ScriptletRules Read(TextReader source)
    {
        var list=new List<Rule>();
        var exceptions=new HashSet<string>(StringComparer.Ordinal);
        int count=0;
        bool excludeOwaPath=false;
        while(source.ReadLine() is {} line)
        {
            if (++count>8192 || line.Length>400) throw new InvalidDataException("Scriptlet baseline limit exceeded.");
            var cells=line.Split('\t');
            if(cells is ["15","/owa/service.svc","P"]){excludeOwaPath=true;continue;}
            if(cells.Length<3 || !int.TryParse(cells[0],NumberStyles.None,CultureInfo.InvariantCulture,out int mask) ||
                mask is <1 or >15 || cells[1].Length>253 || !HostName().IsMatch(cells[1]))
                throw new InvalidDataException("Invalid scriptlet baseline row.");
            if(cells is [_,var host,"D"] && mask==15){exceptions.Add(host);continue;}
            if(PublicSuffixSites.IsPublicSuffix(cells[1]))throw new InvalidDataException("Scriptlet action targets a public suffix.");
            if(cells is [_,var ch,"C",var ck,var cv] && Constants.Contains(ck+"="+cv))
                list.Add(new(mask,ch,"C",ck,cv));
            else if(cells is [_,var rh,"R",var rk] && Reads.Contains(rk))
                list.Add(new(mask,rh,"R",rk,""));
            else if(cells is [_,var wh,"W",var wk] && Writes.Contains(wk))
                list.Add(new(mask,wh,"W",wk,""));
            else if(cells is [_,var lh,"L",var lk,var lv] && DomClasses.Contains(lk+"="+lv))
                list.Add(new(mask,lh,"L",lk,lv));
            else if(cells is [_,var ah,"A",var ak,var av] && DomAttrs.Contains(ak+"="+av))
                list.Add(new(mask,ah,"A",ak,av));
            else throw new InvalidDataException("Unrecognized scriptlet operation or arguments.");
        }
        return new(list.ToArray(),exceptions.ToFrozenSet(StringComparer.Ordinal),excludeOwaPath);
    }

    private static bool Descendant(string host,string suffix) =>
        host.Equals(suffix,StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase);

    internal string? Payload(int mask,IEnumerable<string> allowed)
    {
        if(mask==0)return null;
        // Do not expose unrelated allowed-site names in injected data.
        var permitted=allowed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // A very large local exception list opts out, not a silently truncated exception set.
        if(permitted.Length>4096 || permitted.Any(h=>h.Length>253))return null;
        var active=rules.Where(rule=>(rule.Mask&mask)!=0 &&
            !disabled.Any(host=>Descendant(rule.Host,host)) &&
            !permitted.Any(host=>Descendant(rule.Host,host)))
            .GroupBy(rule=>rule.Host,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.Select(r=>new[]{r.Op,r.Key,r.Value}).DistinctBy(r=>string.Join('\t',r)).ToArray(),
                StringComparer.Ordinal);
        if(active.Count==0)return null;
        // Subdomain exemptions of a retained parent must survive the generated plan.
        var exempt=disabled.Concat(permitted)
            .Where(host=>active.Keys.Any(parent=>Descendant(host,parent)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        return JsonSerializer.Serialize(new { hosts=active,exempt,owa=excludeOwaPath });
    }
}
