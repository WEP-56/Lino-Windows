using System.Text.Json.Nodes;
using Lino.Windows.Agent;
using Lino.Agent;

var tabs = new[] { new AgentTab("d1", "Example\x1b[1m", "https://user:pass@sub.example:8443/x?code=abc#secret", true),
    new AgentTab("d2","file:///private_path.txt", "file:///private_path.txt",false,Loading:true) };
var spaces = new[] { new AgentSpace("s1","Work","W",true,tabs), new AgentSpace("s2","Private","P",false,[]),
    new AgentSpace("s3","Private","P",false,[]) };
int count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
long clock=0;
var grants=new LocalAgentGrants(()=>clock);
var claimA=Guid.NewGuid(); var claimB=Guid.NewGuid();
var scopeA=Guid.NewGuid(); var scopeB=Guid.NewGuid();
Check(grants.Find(claimA) is null && grants.List().Count==0,"connection is denied until explicitly approved");
Check(grants.Approve(claimA,scopeA) && grants.Approve(claimB,scopeB) && grants.Find(claimA)?.SpaceId==scopeA &&
    grants.Find(claimB)?.SpaceId==scopeB && !grants.Approve(claimA,scopeB),"connections retain their separate original Space");
Check(grants.Revoke(grants.Find(claimA)!.Id) && grants.Find(claimA) is null && grants.Find(claimB) is not null,
    "revoking one connection does not revoke another");
clock=60*60*1000;
Check(grants.Find(claimB) is null && grants.List().Count==0,"grant expires without persisting");
Check(grants.Approve(claimA,scopeA),"the fixture can issue a new grant");
grants.RevokeAll();
Check(grants.Find(claimA) is null,"host shutdown invalidates its grants");
JsonObject Run(string json) => AgentContract.Query(JsonNode.Parse(json)!.AsObject(), spaces);
var setupDir=Directory.CreateTempSubdirectory("lino MCP 中文 ");
try
{
    Check(LocalAgentSetup.ReadPackagedMcpConfig(setupDir.FullName) is null,
        "copy-only setup does not advertise a missing packaged helper");
    var helper=Path.Combine(setupDir.FullName,"lino-agent.exe");
    File.WriteAllText(helper,"synthetic file; must not execute");
    var setup=JsonNode.Parse(LocalAgentSetup.ReadPackagedMcpConfig(setupDir.FullName)!)!
        ["mcpServers"]!["lino"]!.AsObject();
    Check(setup.Count==2 && (string?)setup["command"]==helper &&
        setup["args"]!.AsArray().Count==1 && (string?)setup["args"]![0]=="mcp",
        "copy-only config preserves the actual path and contains only the executable and stdio arguments");
    Check(Directory.GetFiles(setupDir.FullName).SequenceEqual(new[]{helper}),"building MCP JSON writes no client configuration");
}
finally { setupDir.Delete(recursive:true); }
var currentScope=Guid.NewGuid();
var fixedScope=Guid.NewGuid();
var missingScope=Guid.NewGuid();
Guid[] availableScopes=[currentScope,fixedScope];
Check(LocalAgentWorkspace.Resolve(null,currentScope,availableScopes,false)==currentScope,
    "default scope exposes only the selected normal Space");
Check(LocalAgentWorkspace.Resolve(fixedScope,currentScope,availableScopes,false)==fixedScope,
    "explicit workspace does not follow foreground changes");
Check(LocalAgentWorkspace.Resolve(missingScope,currentScope,availableScopes,false) is null &&
    LocalAgentWorkspace.Resolve(fixedScope,currentScope,[currentScope],false) is null,
    "deleted or missing pinned workspace fails closed without following the current Space");
Check(LocalAgentWorkspace.Resolve(fixedScope,currentScope,availableScopes,true) is null &&
    LocalAgentWorkspace.Resolve(null,currentScope,availableScopes,true) is null,
    "private sessions never establish a readable workspace");
Check(LocalAgentWorkspace.Resolve(Guid.Empty,currentScope,availableScopes,false) is null &&
    LocalAgentWorkspace.Resolve(null,missingScope,availableScopes,false) is null,
    "invalid explicit or current workspace is never replaced with another Space");
var list = Run("""{"method":"tab.list"}""");
Check((bool?)list["ok"] == true && list["tabs"]!.AsArray().Count == 2, "selected Space");
Check((string?)list["tabs"]![0]!["url"] == "https://sub.example:8443" && !list.ToJsonString().Contains("pass"),"only origins");
Check(!list.ToJsonString().Contains("private_path") && !(string.IsNullOrEmpty(list["text"]?.ToString())), "no local file names");
Check(!(list["text"]?.ToString() ?? "").Contains('\x1b'), "terminal escapes removed");
Check(AgentContract.Origin("https://名.example:8443/path?private=1") == "https://xn--eqr.example:8443",
    "approval uses ASCII site origin");
Check(AgentContract.Origin("https://[::1]:8443/x") == "https://[::1]:8443", "origin preserves IPv6 bracket syntax");
Check(AgentContract.ApprovalTitle("Tabs\u202e\nToday", "https://example.com/") == "TabsToday" &&
    AgentContract.ApprovalTitle(new string('x',95) + "😀ending","https://example.com/") == new string('x',95) + "…",
    "approval title strips format controls and clips before a surrogate pair");
Check(Run("""{"method":"tab.list","space":"s2"}""")["tabs"]!.AsArray().Count == 0, "explicit scope");
Check((string?)Run("""{"method":"tab.list","space":"Private"}""")["code"] == "INVALID_PARAMS","ambiguous name");
Check((string?)Run("""{"method":"tab.list","space":"missing"}""")["code"] == "SPACE_NOT_FOUND","missing scope");
Check((int?)Run("""{"method":"browser.status"}""")["tabs"] == 2,"status");
Check((string?)Run("""{"method":"health"}""")["status"] == "ready", "health alias");
Check((string?)list["tabs"]![0]!["short_id"] == "t_d1" &&
    (string?)list["tabs"]![0]!["space_id"] == "s1" && (bool?)list["tabs"]![1]!["loading"] == true,
    "upstream tab list metadata");
Check(Run("""{"method":"space.list"}""")["spaces"]!.AsArray().Count == 3,"list spaces");
Check((bool?)Run("""{"method":"eval"}""")["ok"] == false && (bool?)Run("""{"method":"tab.list","extra":1}""")["ok"] == false,"unknown method/field");
int calls = 0;
Task<JsonObject> Call(JsonObject req) { calls++; return Task.FromResult(AgentContract.Query(req, spaces)); }
Task<JsonObject?> Rpc(string json) => Mcp.Handle(JsonNode.Parse(json), Call);
Check(await Rpc("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") == null, "notification");
Check((await Rpc("""{"jsonrpc":"2.0","id":"abc","method":"tools/list"}"""))!["result"]!["tools"]!.AsArray().Count == 17, "advertised tools including explicit connect and disconnect");
Check((await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"lino_tab","arguments":{"action":"list","space":"s1"}}}"""))!["result"]!["content"]![0]!["text"]?.ToString().Contains("sub.example") == true, "MCP reads actual scope");
Check((await Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"lino_tab","arguments":{"action":"open"}}}"""))!["error"] != null && calls == 1,"read-only method boundary");
var focusArgs = new JsonObject {
    ["space"] = "1d806800-9f48-4007-a256-fd7d2388a18f",
    ["tab"] = "88b17a32-c205-436a-9542-8311c3ef3942"
};
var requestFocus = new JsonObject { ["method"] = "tab.request_focus",
    ["space"] = focusArgs["space"]!.DeepClone(), ["tab"] = focusArgs["tab"]!.DeepClone() };
Check(AgentContract.IsFocusRequest(requestFocus), "separate tab confirmation route");
Check(AgentContract.PrepareFocus(requestFocus, null, out var absent)["code"]?.ToString() == "FOCUS_UNAVAILABLE" &&
    absent == null, "legacy host without opt-in denies focus");
int requested = 0;
bool? notified = null;
Action<bool>? Prepare(AgentFocusRequest candidate)
{
    requested++;
    Check(candidate == new AgentFocusRequest(Guid.Parse(focusArgs["space"]!.ToString()),
        Guid.Parse(focusArgs["tab"]!.ToString())), "strict exact Space and tab IDs reach host");
    return delivered => notified = delivered;
}
var prepared = AgentContract.PrepareFocus(requestFocus, Prepare, out var complete);
Check((string?)prepared["status"] == "confirmation_requested" && notified == null, "only confirmation is acknowledged");
complete!(false);
Check(notified == false, "host can cancel prompt on failed delivery");
var extra = (JsonObject)requestFocus.DeepClone();
extra["url"] = "https://forbidden.example/";
Check(AgentContract.PrepareFocus(extra, Prepare, out _)["code"]?.ToString() == "INVALID_PARAMS", "no navigation parameter");
extra = (JsonObject)requestFocus.DeepClone(); extra["tab"] = "t_short";
Check(AgentContract.PrepareFocus(extra, Prepare, out _)["code"]?.ToString() == "INVALID_PARAMS" && requested == 1,
    "short IDs are rejected without invoking host");
JsonObject? forwarded = null;
async Task<JsonObject?> FocusRpc(JsonObject args,string tool = "lino_request_tab_focus")
{
    return await Mcp.Handle(new JsonObject { ["jsonrpc"]="2.0", ["id"]=48, ["method"]="tools/call",
        ["params"]=new JsonObject { ["name"]=tool, ["arguments"]=args.DeepClone() } },
        req => { forwarded = req; return Task.FromResult(AgentContract.PrepareFocus(req, null, out _)); });
}
var blocked = await FocusRpc(focusArgs);
Check(JsonNode.DeepEquals(requestFocus, forwarded) && (bool?)blocked!["result"]!["isError"] == true,
    "MCP forwards a scoped proposal, preserving browser-side denial");
forwarded = null;
var badFocusArgs = (JsonObject)focusArgs.DeepClone(); badFocusArgs["action"] = "click";
Check((await FocusRpc(badFocusArgs))!["error"] != null && forwarded == null, "MCP cannot submit unrecognized operations");
var findArgs = (JsonObject)focusArgs.DeepClone(); findArgs["query"] = "标记 🐈";
forwarded = null;
var findDenied = await FocusRpc(findArgs,"lino_request_find_in_page");
Check((string?)forwarded?["method"] == "tab.request_find" && (bool?)findDenied!["result"]!["isError"] == true,
    "find proposal is routed independently and denied without a permission handler");
bool executed = false;
var findResponse = AgentContract.PrepareFocus(forwarded!, r => {
    Check(r is { FindQuery: "标记 🐈" } && r.SpaceId == Guid.Parse(focusArgs["space"]!.ToString()) &&
        r.TabId == Guid.Parse(focusArgs["tab"]!.ToString()), "find reaches the browser as a scoped literal string");
    return ok => executed = ok;
}, out var finishFind);
Check((string?)findResponse["status"] == "confirmation_requested" &&
    !findResponse.ToJsonString().Contains("标记") && !executed, "successful IPC reply has no query, document text, or execution status");
finishFind!(false);
Check(!executed, "failed acknowledgements cannot prompt a find");
foreach (var bad in new[]{ "", " text", "A\nB", "A\u202eB", "A\u00A0B", "\u0300", "A\uD800", new string('x',81) })
{
    findArgs["query"] = bad; forwarded = null;
    Check((await FocusRpc(findArgs,"lino_request_find_in_page"))!["error"] != null && forwarded == null,
        "invalid or misleading find query is locally rejected");
}
Check(!AgentContract.ReadFindQuery(JsonNode.Parse(""" "\uD800" """), out _), "broken JSON surrogate is not a valid query");
findArgs["query"] = "valid"; findArgs["url"] = "https://not-used.test/";
Check((await FocusRpc(findArgs,"lino_request_find_in_page"))!["error"] != null, "find cannot also set navigation");
var tools = (await Rpc("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))!["result"]!["tools"]!.AsArray();
Check((bool?)tools[2]!["annotations"]!["readOnlyHint"] == false && (bool?)tools[2]!["annotations"]!["openWorldHint"] == false,
    "MCP advertises proposal as local and non-read-only");
var closeArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["tab"]=focusArgs["tab"]!.DeepClone() };
await FocusRpc(closeArgs,"lino_request_tab_close");
Check((string?)forwarded?["method"]=="tab.request_close" && tools.Any(tool=>(string?)tool?["name"]=="lino_request_tab_close" &&
    (bool?)tool?["annotations"]?["destructiveHint"]==true),"close MCP proposal is discoverable, destructive, and forwarded as close");
closeArgs["query"]="unsupported";
Check((await FocusRpc(closeArgs,"lino_request_tab_close"))!["error"]!=null,"close rejects additional action arguments");
var blankArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone() };
await FocusRpc(blankArgs,"lino_request_blank_tab");
Check((string?)forwarded?["method"]=="tab.request_blank" && forwarded?.Count==2 &&
    tools.Any(tool=>(string?)tool?["name"]=="lino_request_blank_tab"),"blank MCP request accepts only a Space ID");
blankArgs["url"]="https://not-used.test/";
forwarded=null;
Check((await FocusRpc(blankArgs,"lino_request_blank_tab"))!["error"]!=null && forwarded is null,
    "blank MCP request rejects URLs without reaching the browser");
string[] validDrafts=["https://example.invalid/","https://example.invalid/test?q=one#section","https://xn--bcher-kva.example/"];
foreach(var address in validDrafts)
    Check(AgentContract.ReadAddressDraft(JsonValue.Create(address),out var canonical) && canonical==address,"canonical HTTPS draft preserves the whole address");
string[] invalidDrafts=["http://example.invalid/","https://127.0.0.1/","https://192.168.0.1/","https://[::1]/",
    "https://localhost/","https://host.local/","https://host.home.arpa/","https://localhost.example/",
    "https://account:secret@example.invalid/","https://@example.invalid/","https://example.invalid:444/",
    "https://example.invalid/../test","https://example.invalid/a\\b","javascript:void(0)","https://exam ple.invalid/"];
foreach(var address in invalidDrafts)
    Check(!AgentContract.ReadAddressDraft(JsonValue.Create(address),out _),"draft denies an invalid, privileged, or local address");
var addressArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["url"]=validDrafts[0] };
await FocusRpc(addressArgs,"lino_request_address_draft");
Check((string?)forwarded?["method"]=="tab.request_address_draft" && (string?)forwarded?["url"]==validDrafts[0],
    "MCP forwards the draft proposal, not a navigation action");
forwarded=null; addressArgs["url"]=invalidDrafts[1];
Check((await FocusRpc(addressArgs,"lino_request_address_draft"))!["error"]!=null && forwarded is null,
    "MCP rejects a local URL before reaching the browser");
var pageArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["tab"]=focusArgs["tab"]!.DeepClone() };
await FocusRpc(pageArgs,"lino_request_page_read");
Check((string?)forwarded?["method"]=="page.request_read" && AgentContract.ReadPageRequest(forwarded!,out var read) &&
    read is { Target:null, Value:null },"strict page read proposal");
pageArgs["target"]=Guid.NewGuid().ToString();
await FocusRpc(pageArgs,"lino_request_page_click");
Check((string?)forwarded?["method"]=="page.request_click" && AgentContract.ReadPageRequest(forwarded!,out var click) &&
    click!.Target!=null,"strict page click proposal");
pageArgs["value"]="ordinary text";
await FocusRpc(pageArgs,"lino_request_page_fill");
Check((string?)forwarded?["method"]=="page.request_fill" && AgentContract.ReadPageRequest(forwarded!,out var fill) &&
    fill!.Value=="ordinary text","strict page fill proposal");
foreach(var invalid in new[]{"hello\nworld","hello\u202eworld",new string('x',AgentContract.MaxPageValue+1)})
{
    pageArgs["value"]=invalid;forwarded=null;
    Check((await FocusRpc(pageArgs,"lino_request_page_fill"))!["error"]!=null && forwarded==null,"invalid page field value rejected");
}
pageArgs["value"]="safe";pageArgs["selector"]="#secret";forwarded=null;
Check((await FocusRpc(pageArgs,"lino_request_page_fill"))!["error"]!=null && forwarded==null,"arbitrary page selectors rejected");
Check(AgentContract.PageLabel("hello\u001b\u202eworld\nagain",32,true)=="helloworld\nagain","page text strips controls and bidi formatting");
var scrollArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["tab"]=focusArgs["tab"]!.DeepClone(),["direction"]="down" };
await FocusRpc(scrollArgs,"lino_request_page_scroll");
Check((string?)forwarded?["method"]=="page.request_scroll"&&AgentContract.ReadPageRequest(forwarded!,out var scroll)&&
    scroll is {Direction:"down",Target:null,Value:null},"strict fixed-step scroll proposal");
foreach(var bad in new[]{"left","DOWN","down 2000","", "1"})
{
    scrollArgs["direction"]=bad;forwarded=null;
    Check((await FocusRpc(scrollArgs,"lino_request_page_scroll"))!["error"]!=null&&forwarded==null,"unrecognized scroll direction denied");
}
scrollArgs["direction"]="up";scrollArgs["delta"]=10000;forwarded=null;
Check((await FocusRpc(scrollArgs,"lino_request_page_scroll"))!["error"]!=null&&forwarded==null,"client-selected scroll delta denied");
var choiceArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["tab"]=focusArgs["tab"]!.DeepClone(),
    ["target"]=Guid.NewGuid().ToString(),["choice"]=Guid.NewGuid().ToString() };
await FocusRpc(choiceArgs,"lino_request_page_select");
Check((string?)forwarded?["method"]=="page.request_select"&&AgentContract.ReadPageRequest(forwarded!,out var choice)&&
    choice is {Choice:not null,Checked:null,Value:null},"strict select choice proposal");
choiceArgs["choice"]="hidden value";forwarded=null;
Check((await FocusRpc(choiceArgs,"lino_request_page_select"))!["error"]!=null&&forwarded is null,"raw select option value denied");
choiceArgs.Remove("choice");choiceArgs["checked"]=true;
await FocusRpc(choiceArgs,"lino_request_page_check");
Check((string?)forwarded?["method"]=="page.request_check"&&AgentContract.ReadPageRequest(forwarded!,out var check)&&
    check is {Checked:true,Choice:null,Value:null},"strict checkbox state proposal");
choiceArgs["checked"]="true";forwarded=null;
Check((await FocusRpc(choiceArgs,"lino_request_page_check"))!["error"]!=null&&forwarded is null,"string state rejected");
choiceArgs["checked"]=false;choiceArgs["selector"]="#private";forwarded=null;
Check((await FocusRpc(choiceArgs,"lino_request_page_check"))!["error"]!=null&&forwarded is null,"arbitrary checkbox selector rejected");
var gotoArgs=new JsonObject { ["space"]=focusArgs["space"]!.DeepClone(),["tab"]=focusArgs["tab"]!.DeepClone(),["url"]="https://example.com/docs/start" };
await FocusRpc(gotoArgs,"lino_request_page_goto");
Check((string?)forwarded?["method"]=="page.request_goto"&&AgentContract.ReadPageRequest(forwarded!,out var go)&&
    go is {Address:"https://example.com/docs/start",Target:null,Value:null},"strict navigation proposal");
foreach(string forbidden in new[]{"file:///C:/tmp.txt","data:text/plain,a","javascript:alert(1)","http://192.168.1.1/",
    "https://alice:pass@example.com/","https://example.com/?token=hidden","https://example.com/#secret",
    "https://example.com/%2e%2e/","https://example.com/private-key/","https://EXAMPLE.COM/","https://example.com:443/",
    "https://localhost/","http://printer.local/","http://example.com:8080/","https://[::1]/"})
{
    gotoArgs["url"]=forbidden;forwarded=null;
    Check((await FocusRpc(gotoArgs,"lino_request_page_goto"))!["error"]!=null&&forwarded is null,"unsafe or ambiguous navigation URL rejected");
}
Check(AgentContract.ReadPageAddress(JsonValue.Create("http://example.com/public"),out _) &&
    AgentContract.PageAddressAllowedFrom("http://127.0.0.1:54321/current","http://127.0.0.1:54321/next") &&
    !AgentContract.PageAddressAllowedFrom("https://example.com/","http://127.0.0.1:54321/next") &&
    !AgentContract.PageAddressAllowedFrom("http://127.0.0.1:54321/current","http://127.0.0.1:54322/next"),
    "only existing exact loopback origin admitted; no local port pivot");
gotoArgs["url"]="https://example.com/docs/start";gotoArgs["observe"]="read";forwarded=null;
Check((await FocusRpc(gotoArgs,"lino_request_page_goto"))!["error"]!=null&&forwarded is null,"goto cannot request automatic read");
using var ms = new MemoryStream();
await AgentContract.WriteAsync(ms,list,AgentContract.ReplyLimit,default); ms.Position=0;
Check(JsonNode.DeepEquals(list,await AgentContract.ReadAsync(ms,AgentContract.ReplyLimit,default)),"frame round trip");
ms.Position=0;
try { await AgentContract.ReadAsync(ms,4,default); throw new Exception("accepted oversized frame"); }
catch (InvalidDataException) { count++; }
string Initialize(string v) => $$$"""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"{{{v}}}"}}""";
Check((string?)(await Rpc(Initialize("2025-03-26")))!["result"]!["protocolVersion"] == "2025-03-26", "legacy MCP negotiation");
Check((string?)(await Rpc(Initialize("2025-11-25")))!["result"]!["protocolVersion"] == "2025-11-25", "modern MCP negotiation");
Check((string?)(await Rpc(Initialize("unrecognized")))!["result"]!["protocolVersion"] == "2025-11-25", "MCP version fallback");
var duplicate = """{"jsonrpc":"2.0","id":1,"method":"tools/list","method":"ping"}""";
var ping = """{"jsonrpc":"2.0","id":2,"method":"ping"}""";
var boundary = ping.PadRight(Mcp.MaxLineChars);
var input = string.Join("\n", duplicate, new string('X', Mcp.MaxLineChars * 3), boundary, " ", ping);
using var console = new StringWriter();
await Mcp.Run(new StringReader(input), console, Call);
var frames = console.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToArray();
Check(frames.Length == 4, "bounded stdio, whitespace keeps stdout clean");
Check((int?)frames[0]["error"]!["code"] == -32700,"duplicate key rejected");
Check((int?)frames[1]["error"]!["code"] == -32600,"oversize line consumed exactly once");
Check(frames[2]["result"] != null && frames[3]["result"] != null,"at-size request and following no-LF final line processed");
using var badFrame = new MemoryStream();
var duplicateBytes = System.Text.Encoding.UTF8.GetBytes("""{"method":"health","method":"tab.list"}""");
await badFrame.WriteAsync(BitConverter.GetBytes(duplicateBytes.Length));
await badFrame.WriteAsync(duplicateBytes); badFrame.Position = 0;
try { await AgentContract.ReadAsync(badFrame, AgentContract.RequestLimit, default); throw new Exception("IPC accepted duplicate key"); }
catch (System.Text.Json.JsonException) { count++; }
Console.WriteLine($"{count} local Agent contract checks passed.");
