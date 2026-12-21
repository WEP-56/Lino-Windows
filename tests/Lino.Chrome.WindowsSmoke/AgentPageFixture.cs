using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Interop;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    static async Task RunAgentPage(MainWindow window,string? mcpExecutable)
    {
        using var server=new ContentFullscreenFixture();
        var surface=Find<TabSurface>(window,"Surface");
        var settings=(BrowserSettings)typeof(MainWindow).GetField("settings",FixtureInstance)!.GetValue(window)!;
        var cooldown=typeof(MainWindow).GetField("agentPageFinishedAt",FixtureStatic)!;
        // Inject only the page action clock, never grant or document state.
        // This process's disposable profile makes expiry tests deterministic.
        long pageTime=1000;
        typeof(MainWindow).GetField("agentPageNow",FixtureStatic)!.SetValue(null,(Func<long>)(()=>pageTime));
        nint owner=new WindowInteropHelper(window).Handle;
        TabPageState? state=null;
        surface.PageChanged+=p=>{ if(p.Url.StartsWith(server.Origin+"/",StringComparison.Ordinal))state=p; };
        var open=typeof(MainWindow).GetMethod("OpenExternalAddress",FixtureInstance)!;
        window.Activate();
        open.Invoke(window,[server.Origin+"/agent-page"]);
        await Until(()=>state is { IsLoading:false,Error:null,Title:"Agent fixture ready" } && window.IsActive,"owned page loaded",attempts:450);
        string space=state!.SpaceId,tab=state.TabId;
        Guid claim=Guid.NewGuid();
        JsonObject Request(string method,Guid? target=null,string? value=null)
        {
            var req=new JsonObject { ["method"]=method,["space"]=space,["tab"]=tab };
            if(target is { } id)req["target"]=id.ToString();
            if(value is not null)req["value"]=value;
            return req;
        }
        Check((string?)(await RequestFixtureAgent(Request("page.request_read"),claim))["code"]=="SESSION_REQUIRED","unapproved page read is denied");
        var pairing=await RequestFixtureAgent(new JsonObject { ["method"]="session.request" },claim);
        Check((bool?)pairing["ok"]==true,"connection request received");
        await Answer(true);
        Check(!settings.AgentPageActionsEnabled &&
            (string?)(await RequestFixtureAgent(Request("page.request_read"),claim))["code"]=="PAGE_UNAVAILABLE","page actions default off");
        settings.AgentPageActionsEnabled=true;
        var cross=Request("page.request_read");cross["space"]=Guid.NewGuid().ToString();
        Check((string?)(await RequestFixtureAgent(cross,claim))["code"]=="PAGE_UNAVAILABLE","cross-space read is denied");
        var declined=await Propose(Request("page.request_read"),false);
        Check((string?)declined["code"]=="PAGE_DECLINED" && !declined.ToJsonString().Contains("AGENT-VISIBLE"),"decline returns no document data");
        var read=await Propose(Request("page.request_read"),true);
        var result=Observation(read);
        Check(result["visible_text"]!.ToString().Contains("AGENT-VISIBLE-MARKER") &&
            !read.ToJsonString().Contains("HIDDEN-FIXTURE-MARKER") &&
            !read.ToJsonString().Contains("PASSWORD-FIXTURE-MARKER") &&
            !read.ToJsonString().Contains("EXISTING-FIELD-VALUE") &&
            !read.ToJsonString().Contains("TOKEN-FIXTURE-MARKER") &&
            !read.ToJsonString().Contains("OCCLUDED-FIXTURE-MARKER") &&
            !read.ToJsonString().Contains("OFFSCREEN-FIXTURE-MARKER"),"approved read returns visible text but no hidden or input values");
        Guid click=Target(result,"Click marker");
        // Old target expires while a newer approval receipt is still valid.
        // Yes must not dispatch the click even though the document has not changed.
        pageTime+=110_000;
        var expiredTarget=await Propose(Request("page.request_click",click),true,()=>{pageTime+=10_001;return Task.CompletedTask;});
        Check((string?)expiredTarget["code"]=="PAGE_UNAVAILABLE" && state.Title=="Agent fixture ready","expired control denied after approval");
        read=await Propose(Request("page.request_read"),true);
        click=Target(Observation(read),"Click marker");
        var expiredReceipt=await Propose(Request("page.request_click",click),true,()=>{pageTime+=120_001;return Task.CompletedTask;});
        Check((string?)expiredReceipt["code"]=="PAGE_UNAVAILABLE" && state.Title=="Agent fixture ready","expired approval receipt cannot click");
        read=await Propose(Request("page.request_read"),true);
        result=Observation(read);
        click=Target(result,"Click marker");
        Guid fill=Target(result,"Enter ordinary text");
        Check(result["controls"]!.AsArray().Count==2,"only eligible controls, not password/secret/submit/hidden");
        Check((string?)(await RequestFixtureAgent(Request("page.request_click",Guid.NewGuid()),claim))["code"]=="PAGE_UNAVAILABLE","unknown control denied");
        var rejected=await Propose(Request("page.request_click",click),false);
        Check((string?)rejected["code"]=="PAGE_DECLINED" && state.Title=="Agent fixture ready","declined click makes no page change");
        Check((string?)(await RequestFixtureAgent(Request("page.request_fill",fill,"hello"),claim))["code"]=="PAGE_UNAVAILABLE","declined action spends refs");
        read=await Propose(Request("page.request_read"),true);
        click=Target(Observation(read),"Click marker");
        var clicked=await Propose(Request("page.request_click",click),true);
        Check((string?)clicked["status"]=="completed","approved native isolated-page click command returns completed");
        await Until(()=>state.Title=="Agent fixture clicked","actual DOM click handler ran");
        read=await Propose(Request("page.request_read"),true);
        fill=Target(Observation(read),"Enter ordinary text");
        var filled=await Propose(Request("page.request_fill",fill,"hello Lino"),true);
        Check((string?)filled["status"]=="completed","approved native isolated-page fill command returns completed");
        await Until(()=>state.Title=="Agent fixture filled","actual DOM input handler observed submitted value");
        read=await Propose(Request("page.request_read"),true);
        fill=Target(Observation(read),"Enter ordinary text");
        surface.Reload();
        await Until(()=>state is { IsLoading:false, Error:null,Title:"Agent fixture ready" },"document replaced at the same URL");
        cooldown.SetValue(null,null);
        Check((string?)(await RequestFixtureAgent(Request("page.request_fill",fill,"hello Lino"),claim))["code"]=="PAGE_UNAVAILABLE","same-URL reload invalidates prior document handles");
        read=await Propose(Request("page.request_read"),true);
        click=Target(Observation(read),"Click marker");
        cooldown.SetValue(null,null);
        var revokeProposal=await RequestFixtureAgent(Request("page.request_click",click),claim);
        Check((string?)revokeProposal["status"]=="confirmation_requested","revocation click fixture opened");
        await Answer(true,async()=>{
            var revoked=await RequestFixtureAgent(new JsonObject { ["method"]="session.revoke" },claim);
            Check((bool?)revoked["ok"]==true,"revoked while approval prompt pending");
        });
        Check(state.Title=="Agent fixture ready","Yes after revocation cannot click");
        Check((string?)(await RequestFixtureAgent(Request("page.request_read"),claim))["code"]=="SESSION_REQUIRED","revocation denies page requests");
        Console.WriteLine("PASS native page actions: explicit default-No approval, visible text, eligible refs, actual click/fill, stale reload, target/receipt expiry, scope and revocation during confirmation.");

        if(mcpExecutable is not null)
        {
            // Use the real shipping CLI client, the same production browser pipe,
            // and another real connection approval. Never inject a connection grant.
            typeof(MainWindow).GetField("agentConnectionFinishedAt",FixtureStatic)!.SetValue(null,null);
            using var client=Process.Start(new ProcessStartInfo(Path.GetFullPath(mcpExecutable),"mcp")
            {
                UseShellExecute=false, RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true
            }) ?? throw new InvalidOperationException("Could not start the shipping Agent helper.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(145));
            var token=timeout.Token;
            int rpcId=0;
            try
            {
                var init=await Exchange("initialize",new JsonObject { ["protocolVersion"]="2025-06-18" });
                Check(init["result"]?["protocolVersion"] is not null,"real shipping MCP initialized over stdio");
                var advertised=(await Exchange("tools/list",new JsonObject()))["result"]?["tools"] as JsonArray;
                Check(advertised is not null && new[]{"lino_request_page_read","lino_request_page_click","lino_request_page_fill","lino_request_page_scroll","lino_request_page_select","lino_request_page_check","lino_request_page_goto","lino_page_result"}.All(
                    name=>advertised.Any(tool=>(string?)tool?["name"]==name)),"shipping MCP advertises page tools");
                await ExpectTool("lino_request_page_read",Args(),true,"[SESSION_REQUIRED]");
                await ExpectTool("lino_connect",new JsonObject(),false,"Nothing was granted yet.");
                await Answer(true);
                var listed=await ExpectTool("lino_tab",new JsonObject(),false,tab);
                Check(listed.Contains(server.Origin,StringComparison.Ordinal),"shipping MCP lists actual owned active tab");
                var wrong=Args();wrong["space"]=Guid.NewGuid().ToString();
                await ExpectTool("lino_request_page_read",wrong,true,"[PAGE_UNAVAILABLE]");
                await McpProposal("lino_request_page_read",Args(),false,true,"[PAGE_DECLINED]");

                var observed=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-VISIBLE-MARKER"));
                Check(observed["controls"]!.AsArray().Count==2 &&
                    !observed.ToJsonString().Contains("PASSWORD-FIXTURE-MARKER") &&
                    !observed.ToJsonString().Contains("EXISTING-FIELD-VALUE"),"shipping read preserves bounded preview and secret exclusions");
                var target=Target(observed,"Click marker");
                await McpProposal("lino_request_page_click",Args(target),false,true,"[PAGE_DECLINED]");
                Check(state.Title=="Agent fixture ready","MCP default-No decline does not click");
                observed=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-VISIBLE-MARKER"));
                await McpProposal("lino_request_page_click",Args(Target(observed,"Click marker")),true,false,"approved page command was dispatched");
                await Until(()=>state.Title=="Agent fixture clicked","shipping MCP click changed real DOM title");
                observed=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-VISIBLE-MARKER"));
                await McpProposal("lino_request_page_fill",Args(Target(observed,"Enter ordinary text"),"hello Lino"),true,false,"approved page command was dispatched");
                await Until(()=>state.Title=="Agent fixture filled","shipping MCP fill triggered real input listener");

                // Same tab, new owned local document. Test a genuine bounded
                // same-origin link action from the real MCP, not direct URL navigation.
                surface.Navigate(server.Origin+"/agent-navigation");
                await Until(()=>state is { IsLoading:false,Error:null,Title:"Agent navigation source" }&&state.TabId==tab,
                    "same tab reached the owned navigation fixture");
                observed=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-NAVIGATION-SOURCE"));
                Check(observed["controls"]!.AsArray().Count==1,"only current same-origin link offered");
                int before=server.DocumentRequests;
                await McpProposal("lino_request_page_click",Args(Target(observed,"Open owned page")),true,false,"approved page command was dispatched");
                await Until(()=>state is { IsLoading:false,Error:null,Title:"Agent navigation destination" }&&
                    state.TabId==tab&&state.Url==server.Origin+"/agent-navigation-destination",
                    "the approved same-origin link opens the exact owned destination in the same tab");
                Check(server.DocumentRequests>before,"approved MCP link caused the owned document request");
                // A separate bounded viewport operation: synthetic page extends
                // below the visible viewport and records exact native scrollY.
                surface.Navigate(server.Origin+"/agent-scroll");
                await Until(()=>state is { IsLoading:false,Error:null,Title:"Agent scroll ready" }&&state.TabId==tab,
                    "owned scroll fixture loaded in the same normal tab");
                var top=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-SCROLL-TOP"));
                Check(!top.ToJsonString().Contains("AGENT-SCROLL-BELOW"),"below-viewport text not exported before scrolling");
                var priorTarget=Target(top,"Top action");
                await McpProposal("lino_request_page_scroll",ScrollArgs("down"),false,true,"[PAGE_DECLINED]");
                Check(state.Title=="Agent scroll ready","declined scroll leaves actual viewport unchanged");
                cooldown.SetValue(null,null);
                await ExpectTool("lino_request_page_click",Args(priorTarget),true,"[PAGE_UNAVAILABLE]");
                top=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-SCROLL-TOP"));
                priorTarget=Target(top,"Top action");
                await McpProposal("lino_request_page_scroll",ScrollArgs("down"),true,false,"Observed delta: 400 CSS pixels");
                await Until(()=>state.Title=="Agent scroll 400","actual native page scrollY reached 400 CSS pixels");
                cooldown.SetValue(null,null);
                await ExpectTool("lino_request_page_click",Args(priorTarget),true,"[PAGE_UNAVAILABLE]");
                var lower=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-SCROLL-BELOW"));
                Check(!lower.ToJsonString().Contains("AGENT-SCROLL-TOP"),"new read observes only the changed viewport");
                await McpProposal("lino_request_page_scroll",ScrollArgs("up"),true,false,"Observed delta: -400 CSS pixels");
                await Until(()=>state.Title=="Agent scroll 0","actual native page scrollY returned to zero");
                await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-SCROLL-TOP");
                surface.Navigate(server.Origin+"/agent-choice");
                await Until(()=>state is {IsLoading:false,Error:null,Title:"Agent choice ready"} && state.TabId==tab,
                    "owned native select and checkbox fixture loaded");
                var options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                Check(options["controls"]!.AsArray().Count==2 && !options.ToJsonString().Contains("opaque-") &&
                    !options.ToJsonString().Contains("HIDDEN-OPTION-MARKER") && !options.ToJsonString().Contains("DISABLED-OPTION-MARKER") &&
                    !options.ToJsonString().Contains("PRIVATE-SELECT-MARKER") &&
                    (bool?)options["controls"]!.AsArray().Single(c=>(string?)c?["label"]=="Show grid")!["checked"]==false,
                    "select exposes only bounded usable labels and checkbox state, never raw option values or secret controls");
                var selection=SelectArgs(options,"Detailed");
                await McpProposal("lino_request_page_select",selection,false,true,"[PAGE_DECLINED]");
                Check(state.Title=="Agent choice ready","denied select applied no mutation");
                options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                await McpProposal("lino_request_page_select",SelectArgs(options,"Detailed"),true,false,"approved page command was dispatched");
                await Until(()=>state.Title=="Agent selected opaque-B","actual select change handler observed requested choice");
                options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                var checkbox=Args(Target(options,"Show grid"));checkbox["checked"]=true;
                await McpProposal("lino_request_page_check",checkbox,false,true,"[PAGE_DECLINED]");
                Check(state.Title=="Agent selected opaque-B","denied checkbox left DOM unchanged");
                options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                checkbox=Args(Target(options,"Show grid"));checkbox["checked"]=true;
                await McpProposal("lino_request_page_check",checkbox,true,false,"approved page command was dispatched");
                await Until(()=>state.Title=="Agent checked true","actual checkbox change handler observed checked state");
                options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                Check((bool?)options["controls"]!.AsArray().Single(c=>(string?)c?["label"]=="Show grid")!["checked"]==true,"fresh read confirms changed checkbox");
                checkbox=Args(Target(options,"Show grid"));checkbox["checked"]=false;
                await McpProposal("lino_request_page_check",checkbox,true,false,"approved page command was dispatched");
                await Until(()=>state.Title=="Agent checked false","actual checkbox returns to unchecked");
                options=ReadObservation(await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-CHOICE-READY"));
                selection=SelectArgs(options,"Compact");
                await McpProposal("lino_request_page_select",selection,true,true,"[PAGE_STALE]",async()=>{
                    // Test-only mutation of the exact owned synthetic document during its consent dialog.
                    var view=((System.Windows.Controls.Grid)surface.Content).Children
                        .OfType<Microsoft.Web.WebView2.Wpf.WebView2>().Single(v=>v.CoreWebView2?.Source==server.Origin+"/agent-choice");
                    await view.CoreWebView2.ExecuteScriptAsync("document.getElementById('format').options[0].value='changed'");
                });
                Check(state.Title=="Agent checked false","stale changed option did not dispatch");
                var dest=server.Origin+"/agent-goto-destination";
                string publicDestination="https://example.com/approved-goto";
                // A public syntactically valid URL is confirmed verbatim, but must
                // never be contacted in this fixture: the person declines it.
                await McpProposal("lino_request_page_goto",GotoArgs(publicDestination),false,true,"[PAGE_DECLINED]",()=>{
                    Check(PromptContainsExact(publicDestination),"public exact URL is present in the owned confirmation");
                    return Task.CompletedTask;
                });
                Check(state.Title=="Agent checked false","public navigation declined without changing the tab");
                cooldown.SetValue(null,null);
                var badPort=new UriBuilder(server.Origin){Port=new Uri(server.Origin).Port==65535?65534:65535};
                await ExpectTool("lino_request_page_goto",GotoArgs(badPort.Uri.AbsoluteUri),true,"[PAGE_UNAVAILABLE]");
                Check(OwnPrompt(owner)==0,"different local port denied before prompting");
                int requestsBefore=server.RequestsFor("/agent-goto-destination");
                await McpProposal("lino_request_page_goto",GotoArgs(dest),false,true,"[PAGE_DECLINED]",()=>{
                    Check(PromptContainsExact(dest)&&server.RequestsFor("/agent-goto-destination")==requestsBefore,
                        "exact owned URL shown and no request before approval");
                    return Task.CompletedTask;
                });
                Check(server.RequestsFor("/agent-goto-destination")==requestsBefore&&state.Title=="Agent checked false","declined goto no native request");
                await McpProposal("lino_request_page_goto",GotoArgs(dest),true,true,"[PAGE_UNAVAILABLE]",async()=>{
                    Check(PromptContainsExact(dest),"stale proposal still displays original exact URL");
                    surface.Navigate(server.Origin+"/agent-goto-stale");
                    await Until(()=>state is {IsLoading:false,Error:null,Title:"Agent goto stale document"},"owned tab document changed while consent pending");
                });
                Check(server.RequestsFor("/agent-goto-destination")==requestsBefore&&state.Title=="Agent goto stale document","approved stale goto did not navigate");
                string navigationReceipt=await McpProposal("lino_request_page_goto",GotoArgs(dest),true,false,"approved navigation was dispatched",()=>{
                    Check(PromptContainsExact(dest)&&server.RequestsFor("/agent-goto-destination")==requestsBefore,
                        "no destination request until explicit consent");
                    return Task.CompletedTask;
                });
                await Until(()=>state is {IsLoading:false,Error:null,Title:"Agent goto destination"}&&state.TabId==tab && state.Url==dest,
                    "approved native GET navigation reached exact owned URL");
                Check(server.RequestsFor("/agent-goto-destination")==requestsBefore+1&&server.MethodFor("/agent-goto-destination")=="GET"&&
                    !navigationReceipt.Contains("AGENT-GOTO-CONTENT-NOT-IN-RECEIPT"),"one real destination request, no automatic content read");
                await McpProposal("lino_request_page_read",Args(),true,false,"AGENT-GOTO-CONTENT-NOT-IN-RECEIPT");
                await ExpectTool("lino_disconnect",new JsonObject(),false,"Local connection revoked.");
                await ExpectTool("lino_request_page_read",Args(),true,"[SESSION_REQUIRED]");
                client.StandardInput.Close();
                await client.WaitForExitAsync(token);
                Check(client.ExitCode==0,"shipping MCP shutdown completes");
                Console.WriteLine("PASS shipping lino-agent stdio: real native connection, page read/click/fill, one-time result receipts, scoped same-origin navigation, exact viewport scroll, single-select/checkbox, stale choice rejection, consented direct goto and stale denial, fresh refs and revoke.");
            }
            finally
            {
                if(!client.HasExited)client.Kill();
            }

            JsonObject SelectArgs(JsonObject observed,string label)
            {
                var control=observed["controls"]!.AsArray().Single(c=>(string?)c?["label"]=="Display format")!;
                var args=Args(Guid.Parse((string)control["target"]!));
                args["choice"]=control["choices"]!.AsArray().Single(c=>(string?)c?["label"]==label)!["choice"]!.DeepClone();
                return args;
            }
            JsonObject GotoArgs(string destination)
            {
                var args=Args();args["url"]=destination;return args;
            }
            bool PromptContainsExact(string address)
            {
                nint dialog=OwnPrompt(owner);
                if(dialog==0)return false;
                for(nint child=FixtureGetWindow(dialog,5);child!=0;child=FixtureGetWindow(child,2))
                {
                    var text=new System.Text.StringBuilder(2048);
                    FixtureGetWindowText(child,text,text.Capacity);
                    if(text.ToString().Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries).Contains(address,StringComparer.Ordinal))
                        return true;
                }
                return false;
            }
            JsonObject ScrollArgs(string direction)
            {
                var args=Args(); args["direction"]=direction;return args;
            }
            JsonObject Args(Guid? target=null,string? value=null)
            {
                var args=new JsonObject { ["space"]=space,["tab"]=tab };
                if(target is { } id)args["target"]=id.ToString();
                if(value is not null)args["value"]=value;
                return args;
            }
            async Task<JsonObject> Exchange(string method,JsonObject parameters)
            {
                var rpc=new JsonObject { ["jsonrpc"]="2.0",["id"]=++rpcId,["method"]=method,["params"]=parameters };
                await client.StandardInput.WriteLineAsync(rpc.ToJsonString().AsMemory(),token);
                await client.StandardInput.FlushAsync(token);
                string? line=await client.StandardOutput.ReadLineAsync(token);
                var reply=line is null?null:JsonNode.Parse(line) as JsonObject;
                if((int?)reply?["id"]!=rpcId||reply is null||reply["error"] is not null)
                    throw new InvalidOperationException("Unexpected shipping MCP reply for "+method);
                return reply;
            }
            async Task<(bool Error,string Text)> Tool(string name,JsonObject args)
            {
                var reply=await Exchange("tools/call",new JsonObject { ["name"]=name,["arguments"]=args.DeepClone() });
                var result=reply["result"];
                if((bool?)result?["isError"] is not bool error||(string?)result?["content"]?[0]?["text"] is not string text)
                    throw new InvalidOperationException("Missing actual shipping MCP tool result: "+name);
                return (error,text);
            }
            async Task<string> ExpectTool(string name,JsonObject args,bool error,string marker)
            {
                var outcome=await Tool(name,args);
                Check(outcome.Error==error&&outcome.Text.Contains(marker,StringComparison.Ordinal),"shipping MCP "+name+" reports "+marker);
                return outcome.Text;
            }
            async Task<string> McpProposal(string name,JsonObject args,bool accept,bool error,string marker,Func<Task>? whilePrompt=null)
            {
                cooldown.SetValue(null,null);
                string proposal=await ExpectTool(name,args,false,"No page action has run.");
                Check(!proposal.Contains("AGENT-VISIBLE-MARKER",StringComparison.Ordinal),"shipping MCP proposal has no page disclosure");
                // The public tool describes the receipt in its textual result.
                int index=proposal.IndexOf("with receipt ",StringComparison.Ordinal);
                Check(index>=0&&Guid.TryParseExact(proposal.AsSpan(index+13,36),"D",out _),"shipping MCP returns complete receipt ID");
                string receipt=proposal.Substring(index+13,36);
                await Answer(accept,whilePrompt);
                JsonObject Query()=>new() { ["receipt"]=receipt };
                (bool Error,string Text) outcome=(false,"");
                for(int i=0;i<100;i++)
                {
                    outcome=await Tool("lino_page_result",Query());
                    if(!outcome.Text.StartsWith("Pending person approval",StringComparison.Ordinal))break;
                    await Task.Delay(100,token);
                }
                Check(outcome.Error==error&&outcome.Text.Contains(marker,StringComparison.Ordinal),
                    "shipping MCP result reports "+marker);
                await ExpectTool("lino_page_result",Query(),true,"[PAGE_UNAVAILABLE]");
                return outcome.Text;
            }
            static JsonObject ReadObservation(string text)
            {
                int separator=text.IndexOf('\n');
                if(separator<0)throw new InvalidOperationException("Missing approved observation body.");
                return JsonNode.Parse(text[(separator+1)..])!.AsObject();
            }
        }

        async Task<JsonObject> Propose(JsonObject request,bool accept,Func<Task>? whilePrompt=null)
        {
            cooldown.SetValue(null,null);
            var proposal=await RequestFixtureAgent(request,claim);
            Check((string?)proposal["status"]=="confirmation_requested" && proposal["receipt"] is not null &&
                !proposal.ToJsonString().Contains("AGENT-VISIBLE"),"no DOM contents in immediate confirmation receipt");
            string receipt=(string)proposal["receipt"]!;
            await Answer(accept,whilePrompt);
            var query=new JsonObject { ["method"]="page.result",["receipt"]=receipt };
            JsonObject? answer=null;
            for(int i=0;i<100;i++)
            {
                answer=await RequestFixtureAgent((JsonObject)query.DeepClone(),claim);
                if((string?)answer["status"]!="pending")break;
                await Task.Delay(100);
            }
            Check(answer is not null && (string?)answer["status"]!="pending","one-time result resolved");
            Check((string?)(await RequestFixtureAgent((JsonObject)query.DeepClone(),claim))["code"]=="PAGE_UNAVAILABLE","receipt cannot be read twice");
            return answer!;
        }
        async Task Answer(bool accept,Func<Task>? whilePrompt=null)
        {
            nint dialog=0;
            try
            {
                await Until(()=>(dialog=OwnPrompt(owner))!=0,"native page prompt is owned");
                Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"default No");
                if(whilePrompt is not null)await whilePrompt();
                if(!FixturePostMessage(dialog,0x111,accept?6:7,0))throw new InvalidOperationException("Cannot answer owned fixture prompt.");
                await Until(()=>OwnPrompt(owner)==0&&window.IsActive,"confirmation closed");
            }
            catch
            {
                if(OwnPrompt(owner) is var pending && pending!=0)FixturePostMessage(pending,0x111,7,0);
                throw;
            }
        }
        static JsonObject Observation(JsonObject reply)
        {
            Check((string?)reply["status"]=="completed","approved read completed: "+reply["code"]);
            var text=(string?)reply["text"]??"";
            return JsonNode.Parse(text[(text.IndexOf('\n')+1)..])!.AsObject();
        }
        static Guid Target(JsonObject observation,string label) => Guid.Parse(
            (string)observation["controls"]!.AsArray().Single(c=>(string?)c?["label"]==label)!["target"]!);
    }
}
