using Lino.Core;
using Lino.Core.Privacy;

if(args is ["--hosted-remote-subscription"])
{
    await RemoteSubscriptionChecks.RunHostedAsync();
    return;
}

int checks = 0;
void Check(bool expected, bool actual, string message) {
    if (expected != actual) throw new Exception(message);
    checks++;
}
using (var alreadyCancelled = new CancellationTokenSource()) {
    alreadyCancelled.Cancel();
    var cancelled = await ProxyReachability.CheckAsync("socks5://127.0.0.1:1",alreadyCancelled.Token);
    Check(true,cancelled.Status==ProxyReachabilityStatus.Cancelled,"Cancelled reachability never dials");
}
try {
    await ProxyReachability.CheckAsync("https://user:secret@127.0.0.1:1",CancellationToken.None);
    throw new Exception("Reachability accepted an invalid endpoint");
} catch (FormatException) {
    Check(true,true,"Reachability rejects credentials before dialing");
}

Check(true, SiteCookieScope.NormalizeHost("  Account.Example.test. ")=="account.example.test","Host clear canonicalizes casing and a DNS root dot");
Check(true, SiteCookieScope.NormalizeHost("bücher.example")=="xn--bcher-kva.example","Host clear canonicalizes to an IDNA hostname");
Check(true, SiteCookieScope.IsExactDomain("account.example.test",".ACCOUNT.EXAMPLE.TEST"),"Host clear includes a cookie's leading domain dot");
Check(false, SiteCookieScope.IsExactDomain("account.example.test",".example.test"),"Host clear preserves parent-domain cookies");
Check(false, SiteCookieScope.IsExactDomain("account.example.test","sub.account.example.test"),"Host clear preserves subdomain cookies");
Check(false, SiteCookieScope.IsExactDomain("account.example.test","other.example.test"),"Host clear preserves sibling-domain cookies");
foreach(var invalid in new[]{"https://example.test","example.test:443","example.test/path","*.example.test",".example.test","a b.example.test","a@example.test"})
    Check(true, SiteCookieScope.NormalizeHost(invalid)==null,"Host clear refuses non-host input: "+invalid);

var defaults = BrowserPrivacy.Default;
const string site = "https://publisher.example/path";
Check(true, defaults.ShouldBlock(site,"https://sub.0019x.com/image"),"Plain ad domain and child");
Check(false, defaults.ShouldBlock(site,"https://fake0019x.com/image"),"Label boundary");
Check(false, defaults.ShouldBlock(site,"https://cdn.example/0019x.com"),"No substring URL matching");
Check(false, defaults.ShouldBlock(site,"data:text/plain,https://0019x.com"),"Do not filter data");
Check(true, defaults.ShouldBlock(site,"https://003store.com"),"Regional default enabled");
Check(false, new BrowserPrivacy(blockRegional:false).ShouldBlock(site,"https://003store.com"),"Regional switch");
Check(false, defaults.ShouldBlock(site,"https://api.consentjs.datagrail.io"),"Annoyances default off");
Check(true, new BrowserPrivacy(blockAnnoyances:true).ShouldBlock(site,"https://api.consentjs.datagrail.io"),"Annoyances opt-in");
Check(true, defaults.ShouldBlock(site,"https://0.avmarket.rs."),"Trailing dot");
Check(false, new BrowserPrivacy(blockTrackers:false).ShouldBlock(site,"https://0.avmarket.rs"),"Trackers switch");
Check(false, new BrowserPrivacy(blockAds:false).ShouldBlock(site,"https://0019x.com"),"Master switch");
var prefs = new Dictionary<string,string> { [BrowserPrivacy.AllowedSites] = "First.Example,出版.example" };
var exceptions = BrowserPrivacy.FromPreferences(prefs);
Check(false,exceptions.ShouldBlock("https://a.first.example","https://0019x.com"),"First party exception");
Check(false,exceptions.ShouldBlock("https://出版.example","https://0019x.com"),"Unicode exception");
Check(true, exceptions.ShouldBlock("https://notfirst.example","https://0019x.com"),"Exception boundary");
Check(true, defaults.ShouldBlock("https://first.example","https://0019x.com"),"Space isolation");
Check(false,defaults.ShouldBlock(site,"http://127.0.0.1"),"Local literal address");
// All URL strings below are derived from the pinned baseline; no traffic leaves this process.
Check(true,defaults.ShouldBlock(site,"https://api.bilibili.com/x/frontend/finger/fpfmc?test=1",ResourceKind.Fetch),"Literal URL and query prefix");
Check(false,defaults.ShouldBlock(site,"https://api.bilibili.com/x/player/anything?track=1",ResourceKind.Fetch),"Block only matching paths on same host");
Check(true,defaults.ShouldBlock("https://dstillery.com","https://action.dstillery.com/orbserv?a=1"),"ABP separator matches a query boundary");
Check(false,defaults.ShouldBlock("https://dstillery.com","https://action.dstillery.com/orbserve"),"ABP separator does not match suffix character");
Check(true,defaults.ShouldBlock(site,"https://168.it168.com/asset",ResourceKind.Script),"Resource-scoped script block");
Check(false,defaults.ShouldBlock(site,"https://168.it168.com/asset",ResourceKind.Image),"Resource scopes do not block images as scripts");
Check(false,defaults.ShouldBlock(site,"https://168.it168.com/asset"),"Unknown resources do not match typed block rules");
Check(true,defaults.ShouldBlock(site,"https://2o7.net/test"),"Scoped exception doesn't erase whole-host rule globally");
Check(false,defaults.ShouldBlock("https://cars.audiusa.com","https://sub.2o7.net/test"),"Allow rule matches subdomains of both sites");
Check(true,defaults.ShouldBlock("https://not-audiusa.com","https://sub.2o7.net/test"),"Anchor escapes require complete site labels");
Check(false,defaults.ShouldBlock("https://checkout.extrarebates.com","https://ad.linksynergy.com/pixel",ResourceKind.Image),"Scoped image exception wins");
Check(true,defaults.ShouldBlock("https://checkout.extrarebates.com","https://ad.linksynergy.com/pixel",ResourceKind.Fetch),"Scoped image exception does not override fetch rule");
Check(false,defaults.ShouldBlock("https://apps.azure.net","https://applicationinsights.azure.com/collect"),"Negated site qualifier");
Check(true,defaults.ShouldBlock(site,"https://applicationinsights.azure.com/collect"),"Negated site qualifier doesn't fail entire rule");
Check(false,defaults.ShouldBlock(null,"https://applicationinsights.azure.com/collect"),"No site attribution, no scoped block");
Check(true,defaults.ShouldBlock(site,"https://cdn.02ip.ru/test"),"PSL-scoped third-party rule");
Check(false,defaults.ShouldBlock("https://www.02ip.ru","https://cdn.02ip.ru/test"),"Subdomains share one PSL site");
Check(true,PublicSuffixSites.Site("g.user.co.uk") == "user.co.uk","PSL compound public suffix");
Check(true,PublicSuffixSites.Site("assets.one.github.io") == "one.github.io","PSL private suffix keeps tenants separate");
Check(true,PublicSuffixSites.Site("cdn.sample.set.ck") == "sample.set.ck","PSL wildcard");
Check(true,PublicSuffixSites.Site("foo.www.ck") == "www.ck","PSL wildcard exception");
Check(true,PublicSuffixSites.Site("tracked.example") == "tracked.example","PSL prevailing implicit wildcard");
Check(false,exceptions.ShouldBlock("https://first.example","https://api.bilibili.com/x/frontend/finger/fpfmc?test=1"),"Space allowlist skips URL filter as well");

// Compare the bounded literal matcher to an independent reference for small inputs.
var patterns = new[] { "/foo", "/foo|", "/foo^", "/foo**", "/*/a*b|", "/*ab^", "/a*b*^", "/*x/aa*aa^", "/a*b*a*b", "/b*bb^" };
string[] tails = ["", "a", "b", "/", ".", "_", "%", "foo", "?x=", "x/aa", "ab", "aa"];
var samples = (from a in tails from b in tails from c in tails select "/"+a+b+c).ToArray();
foreach (string pattern in patterns) {
    var literal = pattern.TrimEnd('|','^');
    var suffix = pattern.EndsWith('|') ? "$" : pattern.EndsWith('^') ? "(?:[^a-z0-9_.%-]|$)" : "";
    var oracle = new System.Text.RegularExpressions.Regex("^"+System.Text.RegularExpressions.Regex.Escape(literal).Replace("\\*",".*")+suffix,
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    var candidate = new UrlPathPattern(pattern);
    Check(true,samples.All(path => candidate.Matches(path)==oracle.IsMatch(path)),$"Wildcard pattern {pattern} matches reference over {samples.Length} URLs");
}
Check(true,defaults.ShouldBlock(site,"https://1password.com/gtag-production.abcdef.js"),"Pinned wildcard rule applies");
Check(false,defaults.ShouldBlock(site,"https://1password.com/help/gtag-production.abcdef.js"),"Wildcard matching is anchored at the beginning of the URL path");
Check(false,defaults.ShouldBlock(site,"https://1password.com:8443/gtag-production.abcdef.js"),"A slash-anchored path doesn't implicitly match an explicit port");
Check(false,defaults.ShouldBlock(site,"https://2o7.net/" + new string('a',16_384)),"Overlong URL skips all rules including domain blocks");
var wildcardPolicy = NetworkRules.Read(new StringReader(
    "1\ttrack.test\t0\t/a*pixel^\t0\t\t0\n"
    +"1\ttrack.test\t1\t/a*safe*pixel^\t0\tpublisher.test\t0\n"));
Check(true,wildcardPolicy.ShouldBlock(1,"other.test","track.test",new Uri("https://track.test/a/safe/pixel?q=1"),ResourceKind.Unknown),"Wildcard block matches a separated path");
Check(false,wildcardPolicy.ShouldBlock(1,"publisher.test","track.test",new Uri("https://track.test/a/safe/pixel?q=1"),ResourceKind.Unknown),"Scoped wildcard exception wins over a block");
Check(false,new UrlPathPattern("/a*aaaaaaaaab^").Matches("/a"+new string('a',16_380)),"Long repetitive URL does not backtrack");

// Scoped cosmetic styles are compiled as immutable CSS data. No JS filters are interpreted.
var css = defaults.CosmeticStyle("https://news.163.com/example");
Check(true,css?.Contains(".idx_top_ad",StringComparison.Ordinal)==true,"Scoped selector comes from the pinned upstream rules");
Check(true,css?.Contains("a[href*=\".admaster.\"]",StringComparison.Ordinal)==true,"Bundled site-scoped ordinary attribute rule is active");
Check(false,css?.Contains(".newsapp-qrcode",StringComparison.Ordinal)==true,"Annoyance styles are not enabled by default");
Check(true,new BrowserPrivacy(blockAnnoyances:true).CosmeticStyle("https://news.163.com")?.Contains(".newsapp-qrcode",StringComparison.Ordinal)==true,"Annoyance styles are opt-in");
Check(false,new BrowserPrivacy(blockRegional:false).CosmeticStyle("https://news.163.com")?.Contains(".idx_top_ad",StringComparison.Ordinal)==true,"Regional cosmetic scope controlled by the same switch");
Check(true,new BrowserPrivacy(allowedSites:["163.com"]).CosmeticStyle("https://news.163.com") is null,"Space allowlist skips cosmetic filtering");
Check(true,defaults.CosmeticStyle("https://not163.com/location") is null,"No unrelated/global cosmetic filters applied");
Check(true,defaults.CosmeticStyle("file:///163.com/") is null,"No styles injected on non-web URLs");
var localStyles = CosmeticRules.Read(new StringReader(
    "1\texample.com\t0\tdiv.ad#banner\n"
    +"1\tpaid.example.com\t1\tdiv.ad#banner\n"
    +"2\texample.com\t0\t#tracker\n"
    +"1\tdisabled.example.com\t2\t\n"
    +"1\texample.com\t0\t#evil{background:url(https://example.com)}\n"
    +"1\texample.com\t0\t#ad,html\n"
    +"1\texample.com\t0\tdiv:has(a)\n"));
Check(true,localStyles.Style(1,"news.example.com") == "div.ad#banner{display:none!important}","Only the enumerated display property and ordinary selectors emitted");
Check(true,localStyles.Style(1,"paid.example.com") is null,"Selector exception on a child site wins over broader parent hide");
Check(true,localStyles.Style(3,"paid.example.com") == "#tracker{display:none!important}","Selector exception applies only to matching selectors");
Check(true,localStyles.Style(3,"disabled.example.com") is null,"Site-wide cosmetic exception wins over parent styles");

var extendedStyles = CosmeticRules.Read(new StringReader(
    "1\texample.com\t0\tmain>.feed iframe[src^=\"https://ads.example.com/\"]\n"
    + "1\tpaid.example.com\t1\tmain>.feed iframe[src^=\"https://ads.example.com/\"]\n"
    + "1\texample.com\t0\t[data-slot=\"Ad Banner\"]\n"
    + "1\texample.com\t0\t[href=\"x\"]{color:red}\n"
    + "1\texample.com\t0\t[href=\"x\\22 \"].ad\n"
    + "1\texample.com\t0\t.ad>body\n"
    + "1\texample.com\t0\t.ad:has(iframe)\n"
    + "1\texample.com\t0\t.ad +js(set, name, value)\n"));
Check(true,extendedStyles.Style(1,"www.example.com") ==
    "[data-slot=\"Ad Banner\"],main>.feed iframe[src^=\"https://ads.example.com/\"]{display:none!important}",
    "Bounded attribute and ancestor selectors remain static CSS; complex inputs are discarded");
Check(true,extendedStyles.Style(1,"paid.example.com") == "[data-slot=\"Ad Banner\"]{display:none!important}",
    "Compound selector exception wins without removing other hides");
Check(true,extendedStyles.Style(1,"unrelated.example.net") is null,"Expanded rules remain scoped to the site");

foreach (var (input, expected) in new[]{
    ("HTTP://Examples.Local","http://examples.local:80"),
    ("https://[::1]:9443","https://[::1]:9443"),
    ("socks5://127.0.0.1","socks5://127.0.0.1:1080"),
    ("https://bücher.example:443","https://xn--bcher-kva.example:443"),
    ("http://localhost:1","http://localhost:1"),
    ("http://127.0.0.1:65535","http://127.0.0.1:65535")
}) Check(true,expected==ProxyEndpoint.Normalize(input),$"Proxy normalization: {input}");
foreach (var bad in new[]{ "", "http://", "127.0.0.1:1234", "file://demo", "http://u:p@domain.test:80", "http://x:0", "http://x:65536", "http://x:",
    "http://x/a", "http://x?b", "http://x#b", "http://x;DIRECT", "http://x\n--foo", "http://x --flag", "http://%32%65", "http://x\\a",
    "http://-x", "http://x.", "http://[]", "http://[fe80::1%eth0]", "http://1.2.3", "http://0177.0.0.1", "http://０１７７。０。０。１", "http://x:080/foo", "socks5://[::1]:1,socks5://x"})
{
    try { ProxyEndpoint.Normalize(bad); throw new Exception("Accepted malformed proxy: "+bad); }
    catch (FormatException) { checks++; }
}
// Saved route links are stable across rename/reload, and missing links cannot quietly use a legacy endpoint.
var legacy = new Dictionary<string,string> { [ProxyEndpoint.Preference]="http://legacy.test" };
var alpha = SavedProxyProfiles.Create(" Alpha ","https://ALPHA.test:8443",[]);
var beta = SavedProxyProfiles.Create("Beta","socks5://HOST-B.test",[alpha]);
var linkedA = new Dictionary<string,string>(legacy) { [SavedProxyProfiles.Preference]=alpha.Id.ToString() };
var linkedB = new Dictionary<string,string> { [SavedProxyProfiles.Preference]=beta.Id.ToString() };
Check(true,SavedProxyProfiles.Resolve(new Dictionary<string,string>(),[alpha]) is null,"System route unchanged");
Check(true,SavedProxyProfiles.Resolve(legacy,[alpha])=="http://legacy.test:80","Existing manual Space route remains compatible");
Check(true,SavedProxyProfiles.Resolve(linkedA,[alpha,beta])=="https://alpha.test:8443","Saved route overrides any legacy inline value");
Check(true,SavedProxyProfiles.Resolve(linkedB,[alpha,beta])=="socks5://host-b.test:1080","Only the selected profile is routed");
var renamed = SavedProxyProfiles.Create("Renamed",alpha.Endpoint,[alpha,beta],alpha.Id);
Check(true,SavedProxyProfiles.Resolve(linkedA,[renamed,beta])==alpha.Endpoint,"Rename preserves fixed route ID");
var edited = SavedProxyProfiles.Create(renamed.Name,"http://new.test:3128",[renamed,beta],renamed.Id);
Check(true,SavedProxyProfiles.Resolve(linkedA,[edited,beta])==edited.Endpoint,"Shared profile endpoint updates without rewriting its binding");
var originalRoute=SavedProxyProfiles.EffectiveRoute(linkedA,[alpha,beta]);
Check(true,SavedProxyProfiles.EffectiveRoute(linkedA,[renamed,beta])==originalRoute,"A name-only edit does not require a restart");
Check(true,SavedProxyProfiles.EffectiveRoute(linkedA,[alpha,beta with {Endpoint="http://unused.test:80"}])==originalRoute,
    "Editing an endpoint unused by this Space does not change its route");
Check(true,SavedProxyProfiles.EffectiveRoute(linkedA,[edited,beta])!=originalRoute &&
    SavedProxyProfiles.EffectiveRoute(linkedB,[edited,beta])==SavedProxyProfiles.EffectiveRoute(linkedB,[alpha,beta]),
    "A changed endpoint affects only Spaces that selected it");
Check(true,SavedProxyProfiles.EffectiveRoute(linkedA,[beta]).Broken &&
    SavedProxyProfiles.EffectiveRoute(linkedA,[beta])!=originalRoute &&
    !SavedProxyProfiles.EffectiveRoute(new Dictionary<string,string>(),[beta]).Broken,
    "Restoring a broken reference is a route change, not a system fallback");
var spaceA = new SpaceState { Preferences=linkedA };
var spaceB = new SpaceState { Preferences=linkedB };
Check(true,SavedProxyProfiles.IsReferenced(alpha.Id,[spaceA,spaceB]),"An assigned proxy cannot be removed as unreferenced");
Check(false,SavedProxyProfiles.IsReferenced(Guid.NewGuid(),[spaceA,spaceB]),"An unused proxy may be removed");
void RejectNamed(Action action,string message) {
    try { action(); throw new Exception(message); }
    catch(FormatException) { checks++; }
}
RejectNamed(()=>SavedProxyProfiles.Resolve(linkedA,[beta]),"Missing profile must not use legacy fallback");
RejectNamed(()=>SavedProxyProfiles.Resolve(linkedA,[alpha,alpha]),"Duplicated ID must not choose arbitrary endpoint");
RejectNamed(()=>SavedProxyProfiles.Resolve(new Dictionary<string,string>(legacy) { [SavedProxyProfiles.Preference]="not-an-id" },[alpha]),"Malformed refs must fail closed");
RejectNamed(()=>SavedProxyProfiles.Resolve(linkedA,[alpha with { Endpoint="direct://" }]),"Unsafe saved endpoint must fail closed");
RejectNamed(()=>SavedProxyProfiles.Create("Credentials","http://u:p@proxy.example:8080",[alpha]),"Credentials must not enter proxy catalog");
try { SavedProxyProfiles.Create("alpha","http://dup.test",[alpha]); throw new Exception("Duplicate proxy name accepted"); }
catch(ArgumentException) { checks++; }
using (var database = new BrowserStore(":memory:")) {
    var cache = database.LoadSettings();
    cache.SavedProxies=[alpha,beta];
    database.SaveSettings(cache);
    var active = database.LoadSession();
    active.Spaces[0].Preferences=linkedA; active.Spaces.Add(spaceB);
    database.SaveSession(active);
    var savedSession = database.LoadSession();
    var savedCatalog = database.LoadSettings().SavedProxies;
    Check(true,SavedProxyProfiles.Resolve(savedSession.Spaces[0].Preferences,savedCatalog)==alpha.Endpoint,"SQLite persists catalog and linked Space route");
    Check(true,SavedProxyProfiles.Resolve(savedSession.Spaces[1].Preferences,savedCatalog)==beta.Endpoint,"Separate Space retains a separate persisted link");
}

Check(true,BrowserLanguage.Resolve(new Dictionary<string,string>()) is null,"Legacy preferences follow the system language");
Check(true,BrowserLanguage.Resolve(new Dictionary<string,string> { [BrowserLanguage.Preference]=" ja, en " }) is null,"Arbitrary strings cannot become language settings");
using (var database = new BrowserStore(":memory:")) {
    var session=database.LoadSession();
    session.Spaces[0].Preferences[BrowserLanguage.Preference]=" zh-cn ";
    session.Spaces.Add(new SpaceState { Preferences=new() { [BrowserLanguage.Preference]="ja" } });
    database.SaveSession(session);
    var reloaded=database.LoadSession();
    Check(true,BrowserLanguage.Resolve(reloaded.Spaces[0].Preferences)=="zh-CN","Canonical website language survives a restart");
    Check(true,BrowserLanguage.Resolve(reloaded.Spaces[1].Preferences)=="ja","Other Space has a different preferred language");
}

var pasted = SavedProxyProfiles.ParseImport("\r\nhttps://ALPHA.test:8443\r\nsocks5://new.test\nsocks5://NEW.test:1080\r\nhttp://[::1]:8080", [alpha, beta]);
Check(true,pasted.Select(x=>x.Endpoint).SequenceEqual(["socks5://new.test:1080","http://[::1]:8080"]),"Paste import normalizes, deduplicates and retains order");
Check(true,pasted.All(x=>x.Id!=Guid.Empty)&&pasted.Select(x=>x.Id).Distinct().Count()==2,"New proxy identities are independent");
Check(true,SavedProxyProfiles.ParseImport("  \n  ",[alpha]).Count==0,"Blank import has no effect");
var collidingName=alpha with {Name="socks5://new.test:1080"};
Check(true,SavedProxyProfiles.ParseImport("socks5://new.test",[collidingName])[0].Name=="socks5://new.test:1080 (2)","Suggestions avoid existing name collisions");
const string credentialLine = "https://user:private-test-password@proxy.example.com";
try { SavedProxyProfiles.ParseImport($"http://valid.test\n\n{credentialLine}",[alpha]); throw new Exception("Partial batch was accepted"); }
catch(ProxyImportLineException ex) {
    Check(true,ex.Line==3&&!ex.ToString().Contains("private-test-password",StringComparison.Ordinal),"Malformed line identifies its position without echoing its credentials");
}
RejectNamed(()=>SavedProxyProfiles.ParseImport(new string(' ',SavedProxyProfiles.MaxImportCharacters+1),[alpha]),"Paste cannot exceed text bound");
RejectNamed(()=>SavedProxyProfiles.ParseImport(string.Join('\n',Enumerable.Repeat("http://example.test",101)),[alpha]),"Duplicate lines still count toward the paste bound");

var exportRecords = new[] {
    SavedProxyProfiles.Create("北京 #100% / 😀","https://NAMED.test",[]),
    SavedProxyProfiles.Create("IPv6","socks5://[::1]",[]),
    SavedProxyProfiles.Create("HTTP","http://work.test:8080",[])
};
var exported = SavedProxyProfiles.ExportText(exportRecords,includeNames:true);
using (var encoded = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(exported)))
{
    var reimported=SavedProxyProfiles.ParseImport(SavedProxyProfiles.ReadImportText(encoded),[]);
    Check(true,reimported.Select(p=>(p.Name,p.Endpoint)).SequenceEqual(exportRecords.Select(p=>(p.Name,p.Endpoint))) &&
        !reimported.Select(p=>p.Id).Intersect(exportRecords.Select(p=>p.Id)).Any(),
        "UTF-8 export round trips canonical endpoints and escaped names, without exporting profile IDs");
}
var catalogData=SavedProxyCatalogFile.Write(exportRecords,includeNames:true);
using(var versioned=new MemoryStream(catalogData))
{
    var import=SavedProxyCatalogFile.Read(versioned,[]);
    Check(true,import.Unsupported==0 && import.Duplicates==0 &&
        import.Profiles.Select(p=>(p.Name,p.Endpoint)).SequenceEqual(exportRecords.Select(p=>(p.Name,p.Endpoint))) &&
        !import.Profiles.Select(p=>p.Id).Intersect(exportRecords.Select(p=>p.Id)).Any(),
        "Version 1 Lino JSON round trips standard endpoints, exact Unicode labels and order without reusing IDs");
}
using(var versioned=new MemoryStream(SavedProxyCatalogFile.Write(exportRecords)))
{
    var import=SavedProxyCatalogFile.Read(versioned,[]);
    Check(true,import.Profiles.Select(p=>p.Endpoint).SequenceEqual(exportRecords.Select(p=>p.Endpoint)) &&
        import.Profiles.All(p=>p.Name==p.Endpoint),
        "Lino JSON omits labels by default without changing endpoint order");
}
var mixedCatalog="""
    {"format":"lino.saved-proxies","version":1,"proxies":[
      {"endpoint":"https://named.test","name":"Existing duplicate"},
      {"endpoint":"http://first.test","name":"IPv6"},
      {"endpoint":"socks5://second.test"},
      {"endpoint":"http://user:synthetic-secret@credentials.test"},
      {"endpoint":"vless://unsupported.test"},
      {"endpoint":"http://skipped.test","password":"synthetic-secret"},
      {"endpoint":"http://duplicate-key.test","endpoint":"http://different.test"},
      {"endpoint":"http://bad-name.test","name":"invisible\u202e"}
    ]}
    """;
using(var mixed=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(mixedCatalog)))
{
    var import=SavedProxyCatalogFile.Read(mixed,exportRecords);
    Check(true,import.Unsupported==5 && import.Duplicates==1 &&
        import.Profiles.Select(p=>p.Endpoint).SequenceEqual(["http://first.test:80","socks5://second.test:1080"]) &&
        import.Profiles[0].Name=="IPv6 (2)" && !import.Profiles.Any(p=>p.Name.Contains("synthetic-secret")),
        "Local JSON previews only supported new rows, counts safe skips and preserves compatible order");
}
RejectNamed(()=>SavedProxyCatalogFile.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
    mixedCatalog.Replace("\"version\":1","\"version\":2",StringComparison.Ordinal))),[]),
    "Unknown Lino catalog version is rejected rather than partially interpreted");
RejectNamed(()=>SavedProxyCatalogFile.Read(new MemoryStream(new byte[SavedProxyCatalogFile.MaxBytes+1]),[]),
    "Versioned catalog rejects files exceeding the byte limit");
RejectNamed(()=>SavedProxyCatalogFile.Write([alpha with {Endpoint=credentialLine}]),
    "Versioned export never serializes a saved proxy with credentials");
var pairEntry=SavedProxyProfiles.Create("Portable entry","http://entry-pair.invalid:8010",[]);
var pairExit=SavedProxyProfiles.Create("Portable exit","http://exit-pair.invalid:8020",[pairEntry]);
var pair=SavedHttpProxyChains.Create("Named portable pair",pairEntry,pairExit,[pairEntry,pairExit],[]);
var pairData=SavedProxyCatalogFile.Write([pairEntry,pairExit],includeNames:true,pairs:[pair]);
var pairJson=System.Text.Encoding.UTF8.GetString(pairData);
Check(true,pairJson.Contains("\"version\": 2",StringComparison.Ordinal) &&
    !pairJson.Contains(pair.Id.ToString(),StringComparison.OrdinalIgnoreCase) &&
    !pairJson.Contains(pairEntry.Id.ToString(),StringComparison.OrdinalIgnoreCase) &&
    !pairJson.Contains(pairExit.Id.ToString(),StringComparison.OrdinalIgnoreCase) &&
    !pairJson.Contains("\"space",StringComparison.OrdinalIgnoreCase) &&
    !pairJson.Contains("\"credentials",StringComparison.OrdinalIgnoreCase),
    "Optional v2 pairs export protocol data and label only, not local IDs, credentials or Space bindings");
var locallySavedExit=pairExit with {Id=Guid.NewGuid(),Name="Existing local exit"};
using(var portable=new MemoryStream(pairData))
{
    var import=SavedProxyCatalogFile.Read(portable,[locallySavedExit]);
    var newEntry=import.Profiles.Single();
    Check(true,import.Unsupported==0 && import.Duplicates==1 && import.SkippedPairs==0 &&
        import.Pairs.Single() is {} imported && imported.Id!=pair.Id && imported.Name==pair.Name &&
        imported.First.Id==newEntry.Id && newEntry.Id!=pairEntry.Id && imported.First.Endpoint==pairEntry.Endpoint &&
        imported.Second.Id==locallySavedExit.Id && imported.Second.Endpoint==pairExit.Endpoint,
        "Portable preset keeps its order and maps each endpoint to a newly imported or exact existing local node");
}
var localEntry=pairEntry with {Id=Guid.NewGuid()};
using(var portable=new MemoryStream(pairData))
{
    var import=SavedProxyCatalogFile.Read(portable,[localEntry,locallySavedExit]);
    Check(true,import.Profiles.Count==0 && import.Pairs.Count==1 && import.SkippedPairs==0,
        "V2 can import only a named pair when both nodes already exist locally");
}
using(var portable=new MemoryStream(pairData))
{
    var import=SavedProxyCatalogFile.Read(portable,[localEntry,locallySavedExit,locallySavedExit with {Id=Guid.NewGuid()}]);
    Check(true,import.Profiles.Count==0 && import.Pairs.Count==0 && import.SkippedPairs==1,
        "Ambiguous existing endpoint does not receive an imported pair");
}
var renameCollision=SavedHttpProxyChains.Create(pair.Name,localEntry,locallySavedExit,[localEntry,locallySavedExit],[]);
using(var portable=new MemoryStream(pairData))
{
    var import=SavedProxyCatalogFile.Read(portable,[localEntry,locallySavedExit],[renameCollision]);
    Check(true,import.Pairs.Count==0 && import.SkippedPairs==1,
        "An existing named pair is not overwritten by a portable preset");
}
var malformedPairs="""
    {"format":"lino.saved-proxies","version":2,"proxies":[
      {"endpoint":"http://entry.test:8010"},{"endpoint":"http://ENTRY.test:8010"},
      {"endpoint":"http://exit.test:8020"},{"endpoint":"socks5://socks.test:1080"},
      {"endpoint":"http://good.test:8030"}],"pairs":[
      {"name":"Duplicate source","first":"http://entry.test:8010","second":"http://exit.test:8020"},
      {"name":"Wrong protocol","first":"socks5://socks.test:1080","second":"http://exit.test:8020"},
      {"name":"Missing from source","first":"http://absent.test:8000","second":"http://exit.test:8020"},
      {"name":"Leaky extra field","first":"http://good.test:8030","second":"http://exit.test:8020","password":"fixture"},
      {"name":"Credential-bearing ref","first":"http://user:fixture@good.test:8030","second":"http://exit.test:8020"},
      {"name":"Valid","first":"http://good.test:8030","second":"http://exit.test:8020"}
    ]}
    """;
using(var portable=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(malformedPairs)))
{
    var import=SavedProxyCatalogFile.Read(portable,[new(Guid.NewGuid(),"Outside source","http://absent.test:8000")]);
    Check(true,import.Pairs.Single().Name=="Valid" && import.SkippedPairs==5 && import.Profiles.Count==4,
        "V2 skips invalid pairs without retargeting or discarding supported nodes");
}
RejectNamed(()=>SavedProxyCatalogFile.Write([pairEntry,pairExit with {Endpoint="http://changed.invalid:8020"}],pairs:[pair]),
    "Export fails instead of silently substituting an edited saved pair endpoint");

const string fixedEndpoint="http://proxy-host.invalid:8111";
var directRules=FixedProxyExceptions.Bind(fixedEndpoint,"UPPER.x.invalid, café.invalid\nupper.x.invalid");
var directPrefs=new Dictionary<string,string> { [FixedProxyExceptions.Preference]=directRules! };
Check(true,directRules==$"{fixedEndpoint}|upper.x.invalid,xn--caf-dma.invalid" &&
    FixedProxyExceptions.Display(directPrefs)=="upper.x.invalid,xn--caf-dma.invalid" &&
    FixedProxyExceptions.BrowserArguments(fixedEndpoint,directRules)==
        $"--proxy-server={fixedEndpoint} --proxy-bypass-list=upper.x.invalid;xn--caf-dma.invalid" &&
    FixedProxyExceptions.BrowserArguments(fixedEndpoint,null)==$"--proxy-server={fixedEndpoint}" &&
    FixedProxyExceptions.Bind(null,"")==null,
    "Exact fixed-proxy direct exceptions normalize IDNs; default arguments stay unchanged");
foreach(string invalidHost in new[]{"localhost","sub.localhost","intranet","127.0.0.1","127.000.0.1",
    "[::1]","10.0.0.0/8",".example.com","*.example.com","https://example.com","example.com:80",
    "example.com/path","example.com;other.invalid","x.invalid --no-proxy-server","<local>","<-loopback>","example.com."})
    RejectNamed(()=>FixedProxyExceptions.Bind(fixedEndpoint,invalidHost),"Reject non-domain direct-exception syntax: "+invalidHost);
RejectNamed(()=>FixedProxyExceptions.Bind(null,"example.com"),"System routing cannot carry an explicit direct exception");
RejectNamed(()=>FixedProxyExceptions.BrowserArguments("http://different.invalid:8111",directRules),
    "A direct exception cannot carry over to a different fixed endpoint");
RejectNamed(()=>FixedProxyExceptions.BrowserArguments(fixedEndpoint,fixedEndpoint+"|example.com;*"),
    "Stored direct-exception bindings are revalidated before browser arguments");
var mixedSubscription = """
    http://shared-entry.invalid:3128#Shared
    https://secure-node.invalid:8443#Office%20Proxy
    socks5h://[2001:db8::12]:1080#SOCKS
    socks://shared-socks.invalid:1080
    HTTP://shared-entry.invalid:3128#Duplicate
    https://website.invalid
    https://website.invalid:443/subscribe
    https://website.invalid:443?token=fixture-only
    http://user:fixture-only@discarded.invalid:3128
    custom://ignored.invalid:1234#Do%20not%20display
    {"arbitrary":"http://ignored.invalid:3128"}
    """;
var preexistingSubscriptionNode=SavedProxyProfiles.Create("Old shared SOCKS","socks5://shared-socks.invalid:1080",[]);
var localSubscription=SavedProxySubscriptionContent.Preview(mixedSubscription,[preexistingSubscriptionNode]);
Check(true,localSubscription.Profiles.Select(p=>p.Endpoint).SequenceEqual([
    "http://shared-entry.invalid:3128","https://secure-node.invalid:8443","socks5://[2001:db8::12]:1080"]) &&
    localSubscription.Profiles[1].Name=="Office Proxy" &&
    localSubscription.Duplicates==2 && localSubscription.Unsupported==6 &&
    localSubscription.Profiles.All(p=>!p.Name.Contains("fixture-only",StringComparison.Ordinal)),
    "Offline subscription preview keeps allowed link order, canonical aliases, and counts unsupported and duplicate records");
var mixedBytes=System.Text.Encoding.UTF8.GetBytes(mixedSubscription);
var mixedBase64=Convert.ToBase64String(mixedBytes);
var urlSafe=mixedBase64.TrimEnd('=').Replace('+','-').Replace('/','_');
using(var localEncoded=new MemoryStream(System.Text.Encoding.UTF8.GetBytes("\uFEFF"+urlSafe[..12]+"\r\n"+urlSafe[12..])))
{
    var wrapped=SavedProxySubscriptionContent.Preview(SavedProxySubscriptionContent.ReadText(localEncoded),[preexistingSubscriptionNode]);
    Check(true,wrapped.Duplicates==localSubscription.Duplicates && wrapped.Unsupported==localSubscription.Unsupported &&
        wrapped.Profiles.Select(p=>(p.Name,p.Endpoint)).SequenceEqual(localSubscription.Profiles.Select(p=>(p.Name,p.Endpoint))),
        "Owned local subscription supports one wrapped URL-safe Base64/UTF-8 snapshot without fetching a URL");
}
Check(true,SavedProxySubscriptionContent.Preview(mixedBase64,[]).Profiles.Count==4,
    "A padded standard Base64 bundle expands once");
RejectNamed(()=>SavedProxySubscriptionContent.Preview(
    Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(mixedBase64)),[]),"Nested Base64 is rejected");
RejectNamed(()=>SavedProxySubscriptionContent.Preview(Convert.ToBase64String(new byte[]{0xc0,0xaf,0xff}),[]),
    "Decoded invalid UTF-8 is rejected");
RejectNamed(()=>SavedProxySubscriptionContent.ReadText(new MemoryStream([0xff,0xfe,0x41,0x00])),
    "Local subscription file does not fall back to a legacy encoding");
RejectNamed(()=>SavedProxySubscriptionContent.ReadText(new MemoryStream(new byte[SavedProxySubscriptionContent.MaxInputBytes+1])),
    "Oversized local subscription file is rejected before decoding");
RejectNamed(()=>SavedProxySubscriptionContent.Preview(
    string.Join('\n',Enumerable.Repeat("http://owned.invalid:8080",101)),[]),
    "Local subscription row cap counts duplicates and rejects partial oversized import");
RejectNamed(()=>SavedProxySubscriptionContent.Preview("http://owned.invalid:8080\n\0",[]),
    "Control byte in plain subscription body is rejected");

var anonymous=SavedProxyProfiles.ExportText(exportRecords);
Check(true,!anonymous.Contains('#')&&!anonymous.Contains("北京",StringComparison.Ordinal) &&
    SavedProxyProfiles.ParseImport(anonymous,[]).Select(p=>p.Endpoint).SequenceEqual(exportRecords.Select(p=>p.Endpoint)),
    "Export omits labels by default while keeping all endpoints importable");
RejectNamed(()=>SavedProxyProfiles.ExportText([alpha,alpha with { Name="Alias" }]),
    "Duplicate routes must not silently produce a lossy list");
RejectNamed(()=>SavedProxyProfiles.ExportText([alpha with {Endpoint=credentialLine}]),
    "Credential-bearing legacy data must not enter export");
RejectNamed(()=>SavedProxyProfiles.ExportText([alpha with {Name="Unsafe\u202eName"}],includeNames:true),
    "Malformed labels must not enter labeled export");
RejectNamed(()=>SavedProxyProfiles.ExportText([alpha with {Name="\ud800"}],includeNames:true),
    "Export rejects malformed UTF-16 labels instead of altering them");
RejectNamed(()=>SavedProxyProfiles.ExportText([alpha,beta with {Name=alpha.Name}],includeNames:true),
    "Duplicate included labels must not be renamed on import silently");
RejectNamed(()=>SavedProxyProfiles.ExportText([]),"Export rejects an empty list");
RejectNamed(()=>SavedProxyProfiles.ExportText(Enumerable.Range(1,101)
    .Select(i=>new SavedProxyProfile(Guid.NewGuid(),"Name "+i,$"http://n{i}.test")).ToArray()),
    "Export honors the importer’s entry bound");
var oversized=Enumerable.Range(1,100).Select(i=>new SavedProxyProfile(Guid.NewGuid(),new string('京',58)+i.ToString("D2"),
    $"http://n{i}.test")).ToArray();
RejectNamed(()=>SavedProxyProfiles.ExportText(oversized,includeNames:true),
    "Export honors the importer’s character limit after percent encoding");

var localNamed=SavedProxyProfiles.ParseImport("socks://name.test#%E5%8C%97%E4%BA%AC\nhttps://other.test#北京\nhttp://third.test#alpha%2520value",[]);
Check(true,localNamed.Select(x=>x.Endpoint).SequenceEqual(["socks5://name.test:1080","https://other.test:443","http://third.test:80"]),"Display labels are separate from route");
Check(true,localNamed.Select(x=>x.Name).SequenceEqual(["北京","北京 (2)","alpha%20value"]),"Labels decode once and names stay distinct");
var unicodeName=new string('x',55)+"😀abc";
var unicodeCollision=SavedProxyProfiles.ParseImport("http://different.test#"+unicodeName,[alpha with {Name=unicodeName}]);
Check(true,unicodeCollision[0].Name==new string('x',55)+" (2)","Suffix stays within display bounds without splitting an emoji");
foreach (var bad in new[] {"bad%G0","bad%FF","bad%0A","bad%E2%80%AE","unsafe#line",new string('x',61)})
    RejectNamed(()=>SavedProxyProfiles.ParseImport("http://valid.test\nhttp://other.test#"+bad,[]),"Invalid import labels cannot partially apply");
using (var local = new MemoryStream([0xef,0xbb,0xbf,..System.Text.Encoding.UTF8.GetBytes("http://valid.test#北京")]))
    Check(true,SavedProxyProfiles.ParseImport(SavedProxyProfiles.ReadImportText(local),[])[0].Name=="北京","Local list reads UTF-8 BOM");
RejectNamed(()=>SavedProxyProfiles.ReadImportText(new MemoryStream([0xff,0xfe,0x00])),"Reject malformed UTF-8 local lists");
RejectNamed(()=>SavedProxyProfiles.ReadImportText(new MemoryStream(new byte[SavedProxyProfiles.MaxImportCharacters+1])),"Enforce local list character limit");

Check(true,BrowserPrivacy.PrefersStrictTracking(new Dictionary<string,string> { [BrowserPrivacy.StrictTracking]="true", [BrowserPrivacy.Ads]="false" }),
    "Browser tracking preference is independent of Lino's filter master switch");
Check(false,BrowserPrivacy.PrefersStrictTracking(new Dictionary<string,string>()),"Old saved Spaces preserve balanced tracking");
Check(false,BrowserPrivacy.PrefersStrictTracking(new Dictionary<string,string> { [BrowserPrivacy.StrictTracking]="broken" }),"Invalid tracking values preserve balanced tracking");

(IReadOnlyList<SavedProxyProfile> Profiles,int Skipped) ReadSingBox(string json,IReadOnlyList<SavedProxyProfile>? existing=null)
{
    using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
    return SingBoxListenerImport.Read(stream,existing??[]);
}
var listeners=ReadSingBox("""
    {"outbounds":[{"username":"do-not-copy","password":"fixture credential"}],"inbounds":[
     {"type":"mixed","tag":"mixed-in","listen":"127.0.0.1","listen_port":1080},
     {"type":"socks","listen":"::1","listen_port":1081,"users":[]},
     {"type":"http","listen":"127.0.0.1","listen_port":8080,"tls":{"enabled":false}},
     {"type":"http","listen":"127.0.0.1","listen_port":8081,"tls":{"enabled":true}},
     {"type":"mixed","listen":"0.0.0.0","listen_port":1080},
     {"type":"http","listen":"127.0.0.1","listen_port":1082,"users":[{"username":"a","password":"secret"}]},
     {"type":"tun","tag":"ignored"}
    ]}
    """);
Check(true,listeners.Profiles.Select(p=>p.Endpoint).SequenceEqual(["http://127.0.0.1:1080","socks5://[::1]:1081","http://127.0.0.1:8080"]),
    "Only explicit loopback plain listeners are imported");
Check(true,ReadSingBox("""{"inbounds":[{"type":"http","listen":"127.0.0.1","listen_port":8080,"version":["2"]}]}""").Skipped==1,
    "An HTTP/2-only listener is not mislabeled as a plain HTTP proxy");
Check(true,listeners.Skipped==4,"Unsupported listener types, wildcard bind, auth and TLS are visible in the skipped count");
Check(true,listeners.Profiles.All(p=>p.Name.StartsWith("sing-box ",StringComparison.Ordinal)),
    "Profile names never include configuration text or outbound credentials");
Check(true,ReadSingBox("""{"inbounds":[{"type":"mixed","listen":"127.0.0.1","listen_port":1080}]}""",listeners.Profiles).Profiles.Count==0,
    "Existing listener endpoints deduplicate without changing their profiles");
RejectNamed(()=>ReadSingBox("""{"inbounds":[{"type":"http","listen":"127.0.0.1","listen_port":1080,"listen_port":1081}]}"""),
    "Duplicate endpoint properties are rejected rather than silently choosing a route");
RejectNamed(()=>ReadSingBox("""{"inbounds":{},"username":"private","password":"private"}"""),"Non-array inbounds are rejected");
RejectNamed(()=>SingBoxListenerImport.Read(new MemoryStream(new byte[SingBoxListenerImport.MaxFileBytes+1]),[]),
    "Local sing-box JSON import has a byte ceiling");

checks += await RemoteSubscriptionChecks.RunAsync();
checks += ProxySourceCatalogChecks.Run();
checks += ManagedProxyNodeCatalogChecks.Run();
Console.WriteLine($"Privacy/proxy: {checks} offline assertions passed; no URLs fetched.");
