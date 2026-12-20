namespace Lino.Core;

public static partial class AddressBar
{
    public const string SpaceAIEnginePreference="search.ai";
    private static readonly HashSet<string> AIEngines = new(StringComparer.OrdinalIgnoreCase) {
        "ChatGPT","Claude","Grok","Perplexity","T3Chat","Gemini","Copilot","GitHub Copilot","Meta AI"
    };
    private static readonly (string Name,string Terms)[] BuiltInAliases = [
        ("YouTube","youtube|you|youtu|yo|yt"),("ChatGPT","chat|chatgpt|gpt|cgpt|openai|cha"),("Claude","claude|cl|cla|anthropic"),
        ("Google","google|goo|g|search"),("DuckDuckGo","duckduckgo|ddg|duck"),("Kagi","kagi|kg"),("Bing","bing|b|microsoft"),
        ("Grok","grok|gr|gro"),("Perplexity","perplexity|perplex|pplx|ppl|per"),("Reddit","reddit|r|rd|rdit|red"),
        ("T3Chat","t3chat|t3|t3c|tchat"),("X","x|x.com|twitter|tw|twtr|twit|twitt|twitte"),
        ("Gemini","gemini|gem|bard|google ai|gai"),("Copilot","copilot|microsoft copilot|bing chat|bing|ms copilot"),
        ("GitHub Copilot","github copilot|gh copilot|github ai|ghc"),("Meta AI","meta ai|meta|llama|facebook ai|mai")
    ];
    private static readonly Dictionary<string,string> BuiltInLookup=BuiltInAliases.SelectMany(e=>e.Terms.Split('|').Select(a=>(a,e.Name)))
        .GroupBy(e=>e.a,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Name,StringComparer.OrdinalIgnoreCase);

    private static CustomSearchEngine? Custom(BrowserSettings settings,string name)=>
        settings.CustomSearchEngines.FirstOrDefault(e=>e.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
    private static bool HasEngine(BrowserSettings settings,string? name)=>
        !string.IsNullOrWhiteSpace(name) && (Templates.ContainsKey(name)||Custom(settings,name) is {} custom && TryValidateCustomEngine(custom.Name,custom.Template,out _));
    private static string? CustomTemplate(BrowserSettings settings,string engine)
        =>Custom(settings,engine) is {} custom && TryValidateCustomEngine(custom.Name,custom.Template,out _)?custom.Template:null;

    public static bool IsAIEngine(BrowserSettings settings,string engine)=>AIEngines.Contains(engine)||Custom(settings,engine)?.IsAI==true;
    public static IEnumerable<string> AvailableSearchEngines(BrowserSettings settings,bool isAI)=>
        AvailableSearchEngines(settings).Where(name=>HasEngine(settings,name)&&IsAIEngine(settings,name)==isAI);
    public static string DefaultSearch(BrowserSettings settings,SpaceState? space=null)
    {
        var local=space?.Preferences.GetValueOrDefault(SpaceSearchEnginePreference);
        // Older profiles allowed AI engines in this slot. Preserve intentional selections.
        return HasEngine(settings,local)?local!:HasEngine(settings,settings.SearchEngine)?settings.SearchEngine:"Google";
    }
    public static string DefaultAI(BrowserSettings settings,SpaceState? space=null)
    {
        var local=space?.Preferences.GetValueOrDefault(SpaceAIEnginePreference);
        if(HasEngine(settings,local)&&IsAIEngine(settings,local!))return local!;
        return HasEngine(settings,settings.AIEngine)&&IsAIEngine(settings,settings.AIEngine)?settings.AIEngine:"ChatGPT";
    }
    public static string[] EngineAliases(BrowserSettings settings,string name)
    {
        foreach(var (engine,terms) in BuiltInAliases)if(engine.Equals(name,StringComparison.OrdinalIgnoreCase))
            return terms.Split('|').Where(a=>BuiltInLookup[a]==engine).ToArray();
        return Custom(settings,name)?.Aliases??[];
    }
    public static string? FindEngineAlias(BrowserSettings settings,string input)
    {
        var text=input.Trim();
        if(text.Length==0)return null;
        if(BuiltInLookup.TryGetValue(text,out var builtin))return builtin;
        return AvailableSearchEngines(settings).FirstOrDefault(e=>e.Equals(text,StringComparison.OrdinalIgnoreCase)&&HasEngine(settings,e))
            ?? settings.CustomSearchEngines.FirstOrDefault(e=>HasEngine(settings,e.Name)&&
                e.Aliases?.Contains(text,StringComparer.OrdinalIgnoreCase)==true)?.Name;
    }
    public static bool TryCreateCustomEngine(BrowserSettings settings,string name,string template,string aliases,bool isAI,
        string? replacingName,out CustomSearchEngine? result,out string? error)
    {
        result=null;name=name.Trim();template=template.Trim();
        if(name.Length==0||name.Length>64||name.Any(char.IsControl)||BuiltInLookup.ContainsKey(name)||
            settings.CustomSearchEngines.Any(e=>!e.Name.Equals(replacingName,StringComparison.OrdinalIgnoreCase)&&
                (e.Name.Equals(name,StringComparison.OrdinalIgnoreCase)||e.Aliases?.Contains(name,StringComparer.OrdinalIgnoreCase)==true)))
        { error="Choose a name not already used by another engine or alias.";return false; }
        if(template.Length>2048||!TryValidateCustomEngine(name,template,out _))
        { error="Use an HTTP(S) address containing exactly one {query} after the host.";return false; }
        var keys=aliases.Split([',','，'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(keys.Length>16||keys.Any(k=>k.Length>48||!k.All(c=>char.IsLetterOrDigit(c)||c is '_' or '.' or '-' or ' ')))
        { error="Use up to 16 simple aliases separated by commas.";return false; }
        if(keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=keys.Length || keys.Any(k=>BuiltInLookup.ContainsKey(k)||Templates.ContainsKey(k)||
            settings.CustomSearchEngines.Any(e=>!e.Name.Equals(replacingName,StringComparison.OrdinalIgnoreCase)&&
                (e.Name.Equals(k,StringComparison.OrdinalIgnoreCase)||e.Aliases?.Contains(k,StringComparer.OrdinalIgnoreCase)==true))))
        { error="An alias is repeated or already in use.";return false; }
        error=null; result=new(name,template,keys,isAI);return true;
    }

    public static void ReplaceEngineReferences(BrowserSettings settings,IEnumerable<SpaceState> spaces,CustomSearchEngine before,CustomSearchEngine? after)
    {
        bool Matches(string? value)=>before.Name.Equals(value,StringComparison.OrdinalIgnoreCase);
        if(Matches(settings.SearchEngine)) settings.SearchEngine=after?.Name??"Google";
        if(Matches(settings.AIEngine))settings.AIEngine=after?.IsAI==true?after.Name:"ChatGPT";
        foreach(var space in spaces) {
            if(Matches(space.Preferences.GetValueOrDefault(SpaceSearchEnginePreference))) {
                if(after==null)space.Preferences.Remove(SpaceSearchEnginePreference);else space.Preferences[SpaceSearchEnginePreference]=after.Name;
            }
            if(Matches(space.Preferences.GetValueOrDefault(SpaceAIEnginePreference))) {
                if(after?.IsAI!=true)space.Preferences.Remove(SpaceAIEnginePreference);else space.Preferences[SpaceAIEnginePreference]=after.Name;
            }
        }
    }
    public static bool IsPlainSearchQuery(string text) => Classify(text,out var query)==null && query!=null;
    public static IEnumerable<(string Engine,Uri Url)> AISuggestions(string text,BrowserSettings settings,SpaceState? space=null)
    {
        if(Classify(text,out var query)!=null||query==null||!IsConversational(query))yield break;
        foreach(var name in new[]{DefaultAI(settings,space),"Grok","ChatGPT","Claude","Gemini"}.Distinct(StringComparer.OrdinalIgnoreCase))
            if(QueryUrl(query,name,CustomTemplate(settings,name)) is {} uri)yield return (name,uri);
    }
    private static bool IsConversational(string query)
    {
        if(query.EndsWith('？') && query.Length>=5)return true;
        var words=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words.Length<2)return false;
        return words.Length>=4 || query.EndsWith('?') ||
            new[]{"who","what","where","when","how","why","which","is","are","can","does","do","should","would","could","will",
                "was","were","has","have","write","help","create","give","list","make","tell","show","find","build",
                "summarize","rewrite","explain","generate","translate","compare","suggest","analyze","convert","calculate","define","describe","review","draft"}
            .Contains(words[0],StringComparer.OrdinalIgnoreCase);
    }
}
