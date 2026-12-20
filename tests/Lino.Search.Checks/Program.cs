using Lino.Core;
using System.Text.Json;
int checks=0;
void Check(bool ok,string title){if(!ok)throw new InvalidOperationException(title);checks++;Console.WriteLine("PASS "+title);}
var old=JsonSerializer.Deserialize<BrowserSettings>("""{"SearchEngine":"Claude","CustomSearchEngines":[{"Name":"Archive","Template":"https://archive.example/search?q={query}"}]}""")!;
Check(AddressBar.DefaultAI(old)=="ChatGPT"&&AddressBar.DefaultSearch(old)=="Claude","old settings keep explicit normal engine and default AI separately");
Check(old.CustomSearchEngines.Single().Aliases==null&&!old.CustomSearchEngines.Single().IsAI,"old custom data remains a search engine");
var settings=new BrowserSettings();
Check(AddressBar.DefaultAI(settings)=="ChatGPT"&&AddressBar.DefaultSearch(settings)=="Google","clean defaults");
Check(AddressBar.FindEngineAlias(settings," G ")=="Google"&&AddressBar.FindEngineAlias(settings," google ai ")=="Gemini","upstream aliases case and spacing");
Check(AddressBar.FindEngineAlias(settings,"bing")=="Bing"&&AddressBar.FindEngineAlias(settings,"bing chat")=="Copilot","upstream alias precedence remains deterministic");
Check(!AddressBar.TryCreateCustomEngine(settings,"Mine","https://mine.example/q={query}","g",false,null,out _,out _),"cannot shadow built-in aliases");
Check(!AddressBar.TryCreateCustomEngine(settings,"ddg","https://mine.example/q={query}","mine",false,null,out _,out _),"engine name cannot shadow an alias");
Check(!AddressBar.TryCreateCustomEngine(settings,"Mine","https://{query}.mine.example/","mine",false,null,out _,out _),"query cannot control target host");
Check(!AddressBar.TryCreateCustomEngine(settings,"Mine","javascript:search({query})","mine",false,null,out _,out _),"query cannot become a custom command");
Check(AddressBar.TryCreateCustomEngine(settings,"Mine","https://mine.example/search?q={query}","mine, helper",true,null,out var custom,out _),"custom AI with aliases");
settings.CustomSearchEngines.Add(custom!);
settings.AIEngine="Mine";
var a=new SpaceState();var b=new SpaceState();
a.Preferences[AddressBar.SpaceSearchEnginePreference]="DuckDuckGo";
a.Preferences[AddressBar.SpaceAIEnginePreference]="Claude";
b.Preferences[AddressBar.SpaceAIEnginePreference]="Mine";
Check(AddressBar.DefaultAI(settings,a)=="Claude"&&AddressBar.DefaultAI(settings,b)=="Mine"&&AddressBar.DefaultSearch(settings,a)=="DuckDuckGo","independent global and Space defaults");
Check(AddressBar.FindEngineAlias(settings,"HELPER")=="Mine","custom alias resolves by Tab selection");
Check(AddressBar.Resolve("a & b",settings,b,AddressBar.FindEngineAlias(settings,"helper"))?.Query=="?q=a%20%26%20b","explicit alias route safely encodes query");
var suggestions=AddressBar.AISuggestions("How was the moon formed?",settings,b).ToArray();
Check(suggestions[0].Engine=="Mine"&&suggestions[0].Url.Host=="mine.example"&&suggestions.Select(x=>x.Engine).Distinct().Count()==suggestions.Length,"custom AI first in deliberate suggestions, no duplicates");
Check(!AddressBar.AISuggestions("https://example.com/?secret=1",settings,b).Any()&&!AddressBar.AISuggestions(@"C:\Secret\One",settings,b).Any()&&!AddressBar.AISuggestions("single",settings,b).Any(),"URLs, local files and single tokens not treated as AI prompts");
Check(AddressBar.AISuggestions("月亮是怎么形成的？",settings,b).First().Engine=="Mine","localized direct question");
Check(AddressBar.Resolve("ordinary words",settings,b)?.Host=="www.google.com","ordinary submit does not send to AI");
Check(AddressBar.TryCreateCustomEngine(settings,"Renamed","https://renamed.example/?q={query}","helper",true,"Mine",out var edited,out _),"existing engine can retain own aliases on edit");
settings.CustomSearchEngines[0]=edited!;
AddressBar.ReplaceEngineReferences(settings,[a,b],custom!,edited);
Check(settings.AIEngine=="Renamed"&&AddressBar.DefaultAI(settings,b)=="Renamed"&&AddressBar.DefaultAI(settings,a)=="Claude","rename preserves selectors in all spaces");
settings.CustomSearchEngines.Clear();
AddressBar.ReplaceEngineReferences(settings,[a,b],edited!,null);
Check(settings.AIEngine=="ChatGPT"&&!b.Preferences.ContainsKey(AddressBar.SpaceAIEnginePreference)&&!AddressBar.AvailableSearchEngines(settings,true).Contains("Renamed"),"deleted engine references reset without changing other spaces");
var temp=Path.Combine(Path.GetTempPath(),"lino-search-"+Guid.NewGuid().ToString("N")+".db");
try {
    settings.CustomSearchEngines.Add(custom!);settings.AIEngine="Mine";
    using(var db=new BrowserStore(temp))db.SaveSettings(settings);
    using(var db=new BrowserStore(temp)) {
        var reloaded=db.LoadSettings();
        Check(reloaded.AIEngine=="Mine"&&AddressBar.FindEngineAlias(reloaded,"helper")=="Mine"&&AddressBar.DefaultSearch(reloaded)=="Google","new fields round-trip through the actual SQLite store");
    }
} finally {
    foreach(var suffix in new[]{"","-wal","-shm"}) if(File.Exists(temp+suffix))File.Delete(temp+suffix);
}
Console.WriteLine($"{checks} search engine checks passed.");
