using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Interop;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    static async Task RunAgentPage(MainWindow window)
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
