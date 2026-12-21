using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    const BindingFlags FixtureInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    const BindingFlags FixtureStatic = BindingFlags.NonPublic | BindingFlags.Static;
    const string FixtureQuery = "FIND-LINO";

    static (MainWindow Window,IDisposable Profile,string Directory) CreateAgentFixtureWindow()
    {
        // Never use a normal profile or an already-running browser's bridge.
        if (FixturePipeExists()) throw new InvalidOperationException("Close Lino before running --agent-find.");
        var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",throwOnError:true)!;
        var settings=new BrowserSettings { OnboardingComplete=true, AgentEnabled=true, AgentFindEnabled=true, Theme="Light" };
        var profile=(IDisposable)Activator.CreateInstance(profileType,FixtureInstance,null,[":memory:",settings],null)!;
        string directory=Path.Combine(Path.GetTempPath(),"Lino-agent-find-fixture-"+Guid.NewGuid().ToString("N"));
        try {
            var window=(MainWindow)Activator.CreateInstance(typeof(MainWindow),FixtureInstance,null,[profile],null)!;
            Find<TabSurface>(window,"Surface").ConfigureProfileRoot(directory);
            return (window,profile,directory);
        } catch {
            profile.Dispose();
            throw;
        }
    }

    static async Task RunAgentFind(MainWindow window,string? mcpExecutable)
    {
        using var server=new ContentFullscreenFixture();
        var surface=Find<TabSurface>(window,"Surface");
        var bar=Find<Border>(window,"FindBar");
        var input=Find<TextBox>(window,"FindText");
        var status=Find<StackPanel>(window,"FindActions").Children.OfType<TextBlock>().Single();
        nint owner=new WindowInteropHelper(window).Handle;
        var hostField=typeof(MainWindow).GetField("agentHost",FixtureStatic)!;
        var lastRequest=typeof(MainWindow).GetField("agentFocusFinishedAt",FixtureStatic)!;
        TabPageState? loaded=null;
        surface.PageChanged+=p=>
        {
            if (p.Url.StartsWith(server.Origin+"/",StringComparison.Ordinal)) loaded=p;
        };
        Check(hostField.GetValue(null) is not null,"a synthetic browser owns the local pipe");
        window.Activate();
        var open=typeof(MainWindow).GetMethod("OpenExternalAddress",FixtureInstance)!;
        open.Invoke(window,[server.Origin+"/find-in-page"]);
        try
        {
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Find fixture ready" },
                "synthetic page loaded", attempts:450);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                $"Synthetic page did not load. Title={loaded?.Title}; Loading={loaded?.IsLoading}; Error={loaded?.Error}", ex);
        }
        window.Activate();
        await Until(()=>window.IsActive,"synthetic browser owns foreground");
        string space=loaded!.SpaceId, tab=loaded.TabId;
        Console.WriteLine("Leave the fixture in the foreground; it only addresses its own native confirmation dialog.");

        var settings=(BrowserSettings)typeof(MainWindow).GetField("settings",FixtureInstance)!.GetValue(window)!;
        var session=(BrowserSession)typeof(MainWindow).GetField("session",FixtureInstance)!.GetValue(window)!;
        var mutedSpace=new SpaceState { Name="Unselected fixture Space" };
        session.Spaces.Add(mutedSpace);
        var unapproved=await RequestFixtureAgent(new JsonObject { ["method"]="space.list" });
        Check((string?)unapproved["code"]=="SESSION_REQUIRED","the enabled listener denies an unapproved client");
        Guid claim=Guid.NewGuid();
        await Connect(claim,accept:false);
        Check((string?)(await RequestFixtureAgent(new JsonObject { ["method"]="space.list" },claim))["code"]=="SESSION_REQUIRED",
            "declining the native prompt grants nothing");
        await Connect(claim,accept:true);
        async Task<JsonObject> ListSpaces() => await RequestFixtureAgent(new JsonObject { ["method"]="space.list" },claim);
        var defaultList=await ListSpaces();
        Check(defaultList["spaces"]!.AsArray().Count==1 && (string?)defaultList["bound_space_id"]==space,
            "production pipe lists only the current workspace by default");
        if(mcpExecutable is not null)
        {
            await CheckProductionMcp(mcpExecutable, mutedSpace.Id.ToString(), server.Origin, async ()=>{
                nint dialog=0;
                try
                {
                    await Until(()=>(dialog=OwnPrompt(owner))!=0,"packaged MCP requested approval in the fixture window");
                    Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"MCP approval defaults to No");
                    Answer(dialog,6);
                }
                catch
                {
                    if(OwnPrompt(owner) is var pending && pending!=0) Answer(pending,7);
                    throw;
                }
                await Until(()=>OwnPrompt(owner)==0&&window.IsActive,"packaged MCP approval closes");
            }, ()=>{
                typeof(MainWindow).GetField("agentConnectionFinishedAt",FixtureStatic)!.SetValue(null,null);
            });
            Check((string?)(await ListSpaces())["bound_space_id"]==space,
                "MCP disconnect preserved an independently approved connection");
        }
        var connections=typeof(MainWindow).GetProperty("AgentConnections",FixtureInstance)!;
        var firstConnection=((System.Collections.IEnumerable)connections.GetValue(window)!).Cast<object>().Single();
        int firstId=(int)firstConnection.GetType().GetProperty("Id")!.GetValue(firstConnection)!;
        Guid otherClaim=Guid.NewGuid();
        await Connect(otherClaim,accept:true);
        var wrongSpace=await RequestFixtureAgent(new JsonObject { ["method"]="tab.list", ["space"]=mutedSpace.Id.ToString() },claim);
        Check((string?)wrongSpace["code"]=="SPACE_NOT_FOUND","explicit filter cannot read the other workspace");
        settings.AgentWorkspaceId=mutedSpace.Id;
        var pinned=await ListSpaces();
        Check(pinned["spaces"]!.AsArray().Count==0,
            "a granted connection cannot follow a workspace change");
        var forbidden=await RequestFixtureFind(space,tab,claim);
        Check((string?)forbidden["code"]=="FIND_UNAVAILABLE" && !bar.IsVisible,
            "app cannot request actions in a foreground Space outside the permitted workspace");
        session.Spaces.Remove(mutedSpace);
        Check((await ListSpaces())["spaces"]!.AsArray().Count==0,
            "a missing selected workspace publishes no Spaces instead of auto-granting fallback");
        session.Spaces.Add(mutedSpace);
        settings.AgentWorkspaceId=null;

        var wrong=await RequestFixtureFind(space,Guid.NewGuid().ToString(),claim);
        Check((string?)wrong["code"]=="FIND_UNAVAILABLE" && !bar.IsVisible,
            "a different tab cannot prompt or open Find");
        await Prompt(async dialog=>{
            nint defaultButton=SendMessage(dialog,0x400,0,0); // DM_GETDEFID
            Check((defaultButton.ToInt64() & 0xffff)==7,"native confirmation defaults to No");
            await Task.CompletedTask;
            Answer(dialog,7);
        });
        Check(!bar.IsVisible && input.Text=="","No leaves the native Find UI unchanged");

        lastRequest.SetValue(null,null); // only skip real 30s waits in this isolated test.
        await Prompt(dialog=>{
            settings.AgentWorkspaceId=mutedSpace.Id;
            Answer(dialog,6);
            return Task.CompletedTask;
        });
        Check(!bar.IsVisible && input.Text=="","Yes cannot apply a request after changing the workspace permission");
        settings.AgentWorkspaceId=null;
        lastRequest.SetValue(null,null);
        await Prompt(async dialog=>{
            surface.Navigate(server.Origin+"/next");
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" },
                "fixture changed documents before the affirmative answer");
            Answer(dialog,6);
        });
        Check(!bar.IsVisible && input.Text=="","Yes cannot apply an old query to a changed document");

        lastRequest.SetValue(null,null);
        surface.Navigate(server.Origin+"/find-in-page");
        await Until(()=>window.IsActive && loaded is { IsLoading:false, Error:null, Title:"Find fixture ready" },
            "return to searchable fixture document");
        await Prompt(dialog=>{ Answer(dialog,6);return Task.CompletedTask; });
        await Until(()=>bar.IsVisible && input.Text==FixtureQuery && status.Text=="1 / 2",
            "Yes opens the native Find bar and only the local browser shows matches");
        surface.Navigate(server.Origin+"/next");
        await Until(()=>!bar.IsVisible && input.Text=="","leaving the approved document removes its query");

        await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" },
            "the next document is ready for the revocation check");
        await CheckClose();
        await CheckBlank();
        await CheckAddressDraft();
        lastRequest.SetValue(null,null);
        await Prompt(dialog=>{
            Check((bool)typeof(MainWindow).GetMethod("RevokeAgentConnection",FixtureInstance)!.Invoke(window,[firstId])!,
                "the production Settings revocation entrypoint removes the connection during confirmation");
            Answer(dialog,6);
            return Task.CompletedTask;
        });
        Check(!bar.IsVisible && input.Text=="","Yes cannot apply a request after its connection was revoked");
        Check((string?)(await ListSpaces())["code"]=="SESSION_REQUIRED" &&
            (string?)(await RequestFixtureAgent(new JsonObject { ["method"]="space.list" },otherClaim))["bound_space_id"]==space,
            "revocation blocks the old connection and leaves the other approved connection active");
        claim=otherClaim;
        lastRequest.SetValue(null,null);
        await Prompt(dialog=>{
            settings.AgentEnabled=false;
            typeof(MainWindow).GetMethod("SaveLibraryPreferences",FixtureInstance)!.Invoke(window,[true]);
            Check(hostField.GetValue(null) is null,"disabling local access stops the production host immediately");
            Answer(dialog,6);
            return Task.CompletedTask;
        });
        Check(!bar.IsVisible && input.Text=="","Yes cannot apply a previously requested action after switching local access off");

        async Task CheckAddressDraft()
        {
            const string proposed="https://example.invalid/review?fixture=1";
            var normalSpace=session.Spaces.Single(s=>s.Id.ToString()==space);
            var original=normalSpace.Tabs.ToArray();
            var popup=typeof(MainWindow).GetField("launcher",FixtureInstance)!;
            bool IsDraftShown()=>popup.GetValue(window) is Popup { IsOpen:true };
            bool Unchanged()=>normalSpace.Tabs.SequenceEqual(original);
            Task<JsonObject> Draft(Guid? credential=null,string? workspace=null,string url=proposed) =>
                RequestFixtureAgent(new JsonObject { ["method"]="tab.request_address_draft",["space"]=workspace ?? space,["url"]=url },credential ?? claim);

            void Denied(JsonObject result,string code,string reason) =>
                Check((string?)result["code"]==code && Unchanged() && !IsDraftShown() && OwnPrompt(owner)==0,reason);
            Denied(await Draft(),"ADDRESS_DRAFT_UNAVAILABLE","address drafts are off independently by default");
            settings.AgentAddressDraftEnabled=true;
            Denied(await Draft(workspace:mutedSpace.Id.ToString()),"ADDRESS_DRAFT_UNAVAILABLE","cannot draft an address in another Space");
            Denied(await Draft(url:server.Origin+"/never-open"),"INVALID_PARAMS","production drafts reject HTTP even for the owned server");

            async Task DraftPrompt(Func<nint,Task> answer,Guid? credential=null)
            {
                lastRequest.SetValue(null,null);
                await Prompt(answer,async ()=>{
                    var result=await Draft(credential);
                    Check(!result.ToJsonString().Contains(proposed,StringComparison.Ordinal),"draft address is not echoed to Agent");
                    return result;
                });
            }
            await DraftPrompt(dialog=>{
                Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"draft approval defaults to No");
                Answer(dialog,7);
                return Task.CompletedTask;
            });
            Check(Unchanged() && !IsDraftShown(),"No does not create an address draft");
            await DraftPrompt(async dialog=>{
                surface.Navigate(server.Origin+"/next");
                await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" } && loaded.TabId==tab,
                    "address draft proposal became stale after navigation");
                Answer(dialog,6);
            });
            Check(Unchanged() && !IsDraftShown(),"affirming a stale draft proposal does not show an address");

            var singleUse=Guid.NewGuid();
            await Connect(singleUse,accept:true);
            int requests=server.DocumentRequests;
            await DraftPrompt(dialog=>{Answer(dialog,6);return Task.CompletedTask;},singleUse);
            await Until(IsDraftShown,"Yes places the address in the native launcher");
            var panel=typeof(MainWindow).GetField("modalLauncher",FixtureInstance)!.GetValue(window)!;
            var editor=(TextBox)panel.GetType().GetProperty("Editor")!.GetValue(panel)!;
            var suggestions=(ScrollViewer)panel.GetType().GetProperty("ResultScroll")!.GetValue(panel)!;
            Check(editor.Text==proposed && editor.IsReadOnly && !suggestions.IsVisible,
                "the full canonical address is a read-only draft without suggestions");
            await Task.Delay(200);
            Check(Unchanged() && server.DocumentRequests==requests &&
                loaded?.Title=="Fullscreen fixture next tab","Yes did not navigate, add tabs, or request the fixture");
            var revoke=await RequestFixtureAgent(new JsonObject { ["method"]="session.revoke" },singleUse);
            Check((bool?)revoke["ok"]==true,"client revoked its visible draft");
            await Until(()=>!IsDraftShown() && editor.Text.Length==0,"revocation clears the pending address");
            Denied(await Draft(singleUse),"SESSION_REQUIRED","revoked client cannot propose another address");

            await DraftPrompt(dialog=>{Answer(dialog,6);return Task.CompletedTask;});
            await Until(IsDraftShown,"a fresh approved address draft is visible");
            panel=typeof(MainWindow).GetField("modalLauncher",FixtureInstance)!.GetValue(window)!;
            editor=(TextBox)panel.GetType().GetProperty("Editor")!.GetValue(panel)!;
            var source=PresentationSource.FromVisual(editor) ?? throw new InvalidOperationException("Draft has no native input source.");
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Escape) { RoutedEvent=Keyboard.PreviewKeyDownEvent });
            await Until(()=>!IsDraftShown() && editor.Text.Length==0,"Esc clears the draft without opening it");
            Check(Unchanged() && server.DocumentRequests==requests,"draft dismissal did not change navigation or send requests");
        }

        async Task CheckBlank()
        {
            var normalSpace=session.Spaces.Single(s=>s.Id.ToString()==space);
            var startTabs=normalSpace.Tabs.ToArray();
            bool Unchanged()=>normalSpace.Tabs.SequenceEqual(startTabs);
            Task<JsonObject> Blank(Guid? credential=null,string? workspace=null,string? extraUrl=null)
            {
                var request=new JsonObject { ["method"]="tab.request_blank",["space"]=workspace ?? space };
                if(extraUrl is not null)request["url"]=extraUrl;
                return RequestFixtureAgent(request,credential ?? claim);
            }
            void CheckDenied(JsonObject result,string code,string reason)
            {
                Check((string?)result["code"]==code && Unchanged() && OwnPrompt(owner)==0,reason);
            }
            CheckDenied(await Blank(),"BLANK_TAB_UNAVAILABLE","blank tabs are independently disabled by default");
            settings.AgentBlankTabEnabled=true;
            CheckDenied(await Blank(workspace:mutedSpace.Id.ToString()),"BLANK_TAB_UNAVAILABLE","blank tabs cannot be requested across Spaces");
            CheckDenied(await Blank(extraUrl:server.Origin+"/unexpected"),"INVALID_PARAMS","blank tab cannot accept a URL");

            async Task BlankPrompt(Func<nint,Task> answer,Guid? credential=null)
            {
                lastRequest.SetValue(null,null);
                await Prompt(answer,()=>Blank(credential));
            }
            await BlankPrompt(dialog=>{
                Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"blank tab confirmation defaults to No");
                Answer(dialog,7);
                return Task.CompletedTask;
            });
            Check(Unchanged(),"No did not insert a tab");

            await BlankPrompt(async dialog=>{
                surface.Navigate(server.Origin+"/find-in-page");
                await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Find fixture ready" } && loaded.TabId==tab,
                    "original document changed while the blank-tab proposal was pending");
                Answer(dialog,6);
            });
            Check(Unchanged(),"an affirmative answer on a stale blank-tab proposal did not insert a tab");

            var singleUse=Guid.NewGuid();
            await Connect(singleUse,accept:true);
            await BlankPrompt(async dialog=>{
                var result=await RequestFixtureAgent(new JsonObject { ["method"]="session.revoke" },singleUse);
                Check((bool?)result["ok"]==true,"client revoked its own pending blank-tab request");
                Answer(dialog,6);
            },singleUse);
            CheckDenied(await Blank(singleUse),"SESSION_REQUIRED","revocation stopped the pending blank-tab request");

            TabPageState? blank=null;
            void ObserveBlank(TabPageState state)
            {
                if(state.Url=="about:blank" && state is { IsLoading:false, Error:null }) blank=state;
            }
            surface.PageChanged+=ObserveBlank;
            int requests=server.DocumentRequests;
            try
            {
                await BlankPrompt(dialog=>{Answer(dialog,6);return Task.CompletedTask;});
                await Until(()=>blank is not null && normalSpace.Tabs.Count==startTabs.Length+1,
                    "a successful approval opened exactly one blank native tab",attempts:450);
                var selected=(TabState?)typeof(MainWindow).GetProperty("Active",FixtureInstance)!.GetValue(window);
                Check(selected is not null && !startTabs.Contains(selected) && selected.Id.ToString()==blank!.TabId &&
                    selected.Url=="about:blank" && startTabs.All(normalSpace.Tabs.Contains),
                    "only a fixed about:blank tab was added and it is the selected tab");
                await Task.Delay(200);
                Check(server.DocumentRequests==requests,"creating the blank tab sent no HTTP document requests to the fixture");
            }
            finally {surface.PageChanged-=ObserveBlank;}
            loaded=null;
            typeof(MainWindow).GetMethod("SelectTab",FixtureInstance)!.Invoke(window,[startTabs.Single(t=>t.Id.ToString()==tab)]);
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Find fixture ready" } && loaded.TabId==tab,
                "return to the original tab after the blank-tab proof");
        }

        async Task CheckClose()
        {
            var normalSpace=session.Spaces.Single(s=>s.Id.ToString()==space);
            int originalCount=normalSpace.Tabs.Count;
            open.Invoke(window,[server.Origin+"/find-in-page"]);
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Find fixture ready" } && loaded.TabId!=tab,
                "foreground close test loaded a second synthetic tab",attempts:450);
            string target=loaded!.TabId;
            var candidate=normalSpace.Tabs.Single(t=>t.Id.ToString()==target);
            bool HasTarget()=>normalSpace.Tabs.Contains(candidate);
            Task<JsonObject> Close(string targetId,Guid? credential=null,string? workspace=null) =>
                RequestFixtureAgent(new JsonObject { ["method"]="tab.request_close",["space"]=workspace ?? space,["tab"]=targetId },credential ?? claim);
            async Task Denied(Task<JsonObject> request,string code,string reason)
            {
                Check((string?)(await request)["code"]==code && HasTarget() && OwnPrompt(owner)==0,reason);
            }
            await Denied(Close(target),"CLOSE_UNAVAILABLE","close is independently disabled by default");
            settings.AgentTabCloseEnabled=true;
            await Denied(Close(target,workspace:mutedSpace.Id.ToString()),"CLOSE_UNAVAILABLE","another Space cannot request a close");
            await Denied(Close(tab),"CLOSE_UNAVAILABLE","a background tab cannot be closed");
            foreach(var kind in new[]{TabKind.Pinned,TabKind.Favorite})
            {
                candidate.Kind=kind;
                await Denied(Close(target),"CLOSE_UNAVAILABLE","a pinned or favorite tab cannot be closed");
            }
            candidate.Kind=TabKind.Normal;

            async Task ClosePrompt(Func<nint,Task> answer,Guid? credential=null)
            {
                lastRequest.SetValue(null,null);
                await Prompt(answer,()=>Close(target,credential));
            }
            await ClosePrompt(dialog=>{
                Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"native close confirmation defaults to No");
                Answer(dialog,7);
                return Task.CompletedTask;
            });
            Check(HasTarget(),"No leaves the close target intact");
            await ClosePrompt(async dialog=>{
                surface.Navigate(server.Origin+"/next");
                await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" } && loaded.TabId==target,
                    "the close target changed documents while approval was pending");
                Answer(dialog,6);
            });
            Check(HasTarget(),"a Yes for the old document cannot close the navigated tab");

            var singleUse=Guid.NewGuid();
            var prior=((System.Collections.IEnumerable)connections.GetValue(window)!).Cast<object>().ToArray();
            await Connect(singleUse,accept:true);
            var added=((System.Collections.IEnumerable)connections.GetValue(window)!).Cast<object>().Except(prior).Single();
            int singleUseId=(int)added.GetType().GetProperty("Id")!.GetValue(added)!;
            await ClosePrompt(dialog=>{
                Check((bool)typeof(MainWindow).GetMethod("RevokeAgentConnection",FixtureInstance)!.Invoke(window,[singleUseId])!,
                    "close grant revoked while approval was pending");
                Answer(dialog,6);
                return Task.CompletedTask;
            },singleUse);
            await Denied(Close(target,singleUse),"SESSION_REQUIRED","a revoked pending close did not execute and cannot be retried");

            await ClosePrompt(dialog=>{Answer(dialog,6);return Task.CompletedTask;});
            Check(!HasTarget() && normalSpace.Tabs.Count==originalCount && normalSpace.Tabs.Any(t=>t.Id.ToString()==tab),
                "approved close removes only the active named tab");
            loaded=null;
            typeof(MainWindow).GetMethod("Reopen",FixtureInstance)!.Invoke(window,null);
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" } && loaded.TabId==target && HasTarget(),
                "normal reopen restores the closed tab",attempts:450);
            typeof(MainWindow).GetMethod("SelectTab",FixtureInstance)!.Invoke(window,[normalSpace.Tabs.Single(t=>t.Id.ToString()==tab)]);
            await Until(()=>loaded is { IsLoading:false, Error:null, Title:"Fullscreen fixture next tab" } && loaded.TabId==tab,
                "return to the original Find tab",attempts:450);
        }

        async Task Prompt(Func<nint,Task> exercise,Func<Task<JsonObject>>? request=null)
        {
            var response=request is null ? await RequestFixtureFind(space,tab,claim) : await request();
            Check((string?)response["status"]=="confirmation_requested" &&
                !response.ToJsonString().Contains(FixtureQuery,StringComparison.Ordinal),
                "pipe acknowledges the proposal without exposing query or matches");
            nint dialog=0;
            try {
                await Until(()=>(dialog=OwnPrompt(owner))!=0,"native Agent confirm dialog is owned by the test window");
                await exercise(dialog);
            } catch {
                if(OwnPrompt(owner) is var pending && pending!=0) Answer(pending,7);
                throw;
            }
            await Until(()=>OwnPrompt(owner)==0&&window.IsActive,"confirmation finishes without stealing foreground");
        }

        async Task Connect(Guid credential,bool accept)
        {
            typeof(MainWindow).GetField("agentConnectionFinishedAt",FixtureStatic)!.SetValue(null,null);
            var proposal=await RequestFixtureAgent(new JsonObject { ["method"]="session.request" },credential);
            Check((bool?)proposal["ok"]==true && !proposal.ToJsonString().Contains(credential.ToString(),StringComparison.Ordinal),
                "native connection proposal does not expose its credential");
            nint dialog=0;
            try
            {
                await Until(()=>(dialog=OwnPrompt(owner))!=0,"native local connection prompt is owned by the fixture window");
                Check((SendMessage(dialog,0x400,0,0).ToInt64() & 0xffff)==7,"connection prompt defaults to No");
                Answer(dialog,accept?6:7);
            }
            catch
            {
                if(OwnPrompt(owner) is var pending && pending!=0) Answer(pending,7);
                throw;
            }
            await Until(()=>OwnPrompt(owner)==0&&window.IsActive,"connection prompt closes");
        }

        void Answer(nint dialog, int choice)
        {
            if (OwnPrompt(owner)!=dialog || FixtureGetDlgItem(dialog,choice)==0 ||
                !FixturePostMessage(dialog,0x111,choice,0)) // WM_COMMAND in this exact dialog only
                throw new InvalidOperationException("Synthetic confirmation dialog changed or could not receive its button command.");
        }
    }

    static async Task CheckProductionMcp(string executable,string otherSpace,string origin,
        Func<Task> approve,Action readyForPairing)
    {
        using var client=Process.Start(new ProcessStartInfo(Path.GetFullPath(executable),"mcp")
        {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true
        }) ?? throw new InvalidOperationException("Could not launch the built Lino MCP client.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=timeout.Token;
        int id=0;
        try
        {
            var init=await Exchange("initialize",new JsonObject { ["protocolVersion"]="2025-06-18" });
            Check(init["protocolVersion"] is not null,"packaged MCP initializes over stdio");
            await Expect("lino_space",true,"[SESSION_REQUIRED]");
            readyForPairing(); // Skip this fixture's prior connection cooldown only.
            await Expect("lino_connect",false,"Nothing was granted yet.");
            await approve();
            await Expect("lino_tab",false,origin);
            await Expect("lino_tab",true,"[SPACE_NOT_FOUND]",new JsonObject { ["action"]="list",["space"]=otherSpace });
            await Expect("lino_disconnect",false,"Local connection revoked.");
            await Expect("lino_space",true,"[SESSION_REQUIRED]");
            client.StandardInput.Close();
            await client.WaitForExitAsync(token);
            Check(client.ExitCode==0,"packaged MCP shuts down cleanly");
        }
        finally
        {
            if(!client.HasExited) client.Kill();
        }

        async Task<JsonNode> Exchange(string method,JsonObject parameters)
        {
            var request=new JsonObject { ["jsonrpc"]="2.0",["id"]=++id,["method"]=method,["params"]=parameters };
            await client.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(),token);
            await client.StandardInput.FlushAsync(token);
            var line=await client.StandardOutput.ReadLineAsync(token);
            var reply=line is null ? null : JsonNode.Parse(line);
            if((int?)reply?["id"]!=id || reply?["result"] is not { } result)
                throw new InvalidOperationException($"Packaged MCP returned no matching result for {method}.");
            return result;
        }

        async Task Expect(string tool,bool isError,string marker,JsonObject? args=null)
        {
            var result=await Exchange("tools/call",new JsonObject { ["name"]=tool,["arguments"]=args ?? new JsonObject() });
            Check((bool?)result["isError"]==isError &&
                ((string?)result["content"]?[0]?["text"])?.Contains(marker,StringComparison.Ordinal)==true,
                $"packaged MCP {tool} reports {marker}");
        }
    }
    static Task<JsonObject> RequestFixtureFind(string space,string tab,Guid claim) =>
        RequestFixtureAgent(new JsonObject { ["method"]="tab.request_find", ["space"]=space, ["tab"]=tab, ["query"]=FixtureQuery },claim);

    static async Task<JsonObject> RequestFixtureAgent(JsonObject request,Guid? claim=null)
    {
        if(claim is { } credential)request["session"]=credential.ToString();
        using var identity=WindowsIdentity.GetCurrent();
        var user=identity.User ?? throw new InvalidOperationException("No Windows user SID.");
        using var pipe=new NamedPipeClientStream(".",FixturePipeName(),PipeDirection.InOut,
            PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.ConnectAsync(timeout.Token);
        if (!user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("Unexpected synthetic Agent pipe owner.");
        byte[] body=Encoding.UTF8.GetBytes(request.ToJsonString());
        await pipe.WriteAsync(BitConverter.GetBytes(body.Length),timeout.Token);
        await pipe.WriteAsync(body,timeout.Token);
        await pipe.FlushAsync(timeout.Token);
        byte[] header=new byte[4];
        await pipe.ReadExactlyAsync(header,timeout.Token);
        int length=BitConverter.ToInt32(header);
        if(length<=0||length>4096)throw new InvalidDataException("Unexpected response length from the synthetic Agent pipe.");
        byte[] reply=new byte[length];
        await pipe.ReadExactlyAsync(reply,timeout.Token);
        return JsonNode.Parse(reply)!.AsObject();
    }

    static string FixturePipeName()
    {
        using var identity=WindowsIdentity.GetCurrent();
        var type=typeof(MainWindow).Assembly.GetType("Lino.Windows.Agent.AgentContract",throwOnError:true)!;
        return (string)type.GetMethod("PipeName",FixtureStatic)!.Invoke(null,[identity.User])!;
    }

    static bool FixturePipeExists() =>
        FixtureWaitNamedPipe(@"\\.\pipe\"+FixturePipeName(),1) || Marshal.GetLastWin32Error()!=2; // only ERROR_FILE_NOT_FOUND is safe

    static nint OwnPrompt(nint owner)
    {
        nint dialog=FixtureGetWindow(owner,6); // GW_ENABLEDPOPUP
        if(dialog==0||dialog==owner||FixtureGetWindow(dialog,4)!=owner) return 0; // GW_OWNER
        FixtureGetWindowThreadProcessId(dialog,out uint pid);
        if(pid!=Environment.ProcessId) return 0;
        var title=new StringBuilder(100);
        FixtureGetWindowText(dialog,title,title.Capacity);
        return title.ToString() is "Lino • Confirm page action" or "Lino • 确认网页操作" or "Lino · Confirm find in page" or "Lino · 确认页内查找" or
                        "Lino · Approve local connection" or "Lino · 批准本机连接" or
                        "Lino · Confirm tab close" or "Lino · 确认关闭标签页" or
                        "Lino · Confirm blank tab" or "Lino · 确认打开空白标签页" or
            "Lino · Confirm address draft" or "Lino · 确认网址草稿" ? dialog : 0;
    }

    [DllImport("kernel32.dll",EntryPoint="WaitNamedPipeW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool FixtureWaitNamedPipe(string name,uint timeout);
    [DllImport("user32.dll",EntryPoint="GetWindow")] static extern nint FixtureGetWindow(nint window,uint op);
    [DllImport("user32.dll",EntryPoint="GetWindowTextW",CharSet=CharSet.Unicode)] static extern int FixtureGetWindowText(nint window,StringBuilder text,int size);
    [DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")] static extern uint FixtureGetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetDlgItem")] static extern nint FixtureGetDlgItem(nint dialog,int id);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] static extern bool FixturePostMessage(nint window,uint message,nint w,nint l);
}
