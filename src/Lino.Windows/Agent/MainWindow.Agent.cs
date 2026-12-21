using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Lino.Core;
using Lino.Windows.Agent;
using Lino.Windows.Engine;

namespace Lino.Windows;

public partial class MainWindow
{
    // One pipe per browser process, not per window. Every access here runs on the UI dispatcher.
    private static BrowserAgentHost? agentHost;
    private static readonly LocalAgentGrants agentGrants=new();
    private bool agentCloseHook;
    private static bool agentFocusPending;
    private static long? agentFocusFinishedAt;
    private static long? agentConnectionFinishedAt;
    private static Guid? agentPendingClaim;

    // A live listener does not imply that any client has been approved.
    internal bool IsLocalAgentListening => !ExcludesPublicIntegrations && settings.AgentEnabled &&
        agentHost is { IsListening:true };

    private void RefreshAgentHost()
    {
        if (!ready || ExcludesPublicIntegrations) return;
        if (!settings.AgentEnabled) { StopAgentHost(); return; }
        if (!agentCloseHook) {
            agentCloseHook = true;
            Closed += (_, _) => {
                if (!PublicAgentWindows().Any(w => w != this)) StopAgentHost();
            };
        }
        if (agentHost != null) return;
        try {
            agentHost = new BrowserAgentHost(Dispatcher, DispatchLocalAgentRequest);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            MessageBox.Show(this, L("Local Agent could not start. Check that no other Lino instance has enabled it.",
                "本地 Agent 未能启动。请确认其他 Lino 实例没有启用它。"), "Lino", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static IEnumerable<MainWindow> PublicAgentWindows() => Application.Current.Windows
        .OfType<MainWindow>().Where(w => w.ready && !w.ExcludesPublicIntegrations);

    private static IReadOnlyList<AgentSpace> ReadAgentSpaces()
    {
        var windows = PublicAgentWindows().ToArray();
        if (windows.Length == 0 || Application.Current.Windows.OfType<MainWindow>()
            .Any(w => w.IsActive && w.ExcludesPublicIntegrations)) return [];
        var focused = windows.FirstOrDefault(w => w.IsActive)
            ?? windows.FirstOrDefault(w => w.profile.LastFocused == w) ?? windows[0];
        if (!focused.settings.AgentEnabled || focused.ResolveAgentWorkspace() is not { } allowed ||
            focused.session.Spaces.FirstOrDefault(s => s.Id == allowed) is not { } scope) return [];
        return [new AgentSpace(
            scope.Id.ToString(), scope.Name, scope.Icon, true,
            focused.VisibleTabs(scope).Select(t => {
                var id = t.Id.ToString();
                var info = focused.LocalDetails(t);
                return new AgentTab(id, info.Title, info.Url, t.Id == focused.cursor.SelectedTab(scope.Id),
                    focused.pages.GetValueOrDefault(id)?.IsLoading == true);
            }).ToArray())];
    }

    internal IReadOnlyList<LocalAgentGrants.Connection> AgentConnections =>
        IsLocalAgentListening ? agentGrants.List() : [];
    internal bool RevokeAgentConnection(int id)
    {
        if(!IsLocalAgentListening||!agentGrants.Revoke(id))return false;
        if(agentPageSelection is { } selection&&agentGrants.Find(selection.Claim) is null)ForgetAgentPage(selection.Claim);
        if(agentPageWork is { } work&&agentGrants.Find(work.Claim) is null)ForgetAgentPage(work.Claim);
        return true;
    }

    private static (JsonObject Reply,Action<bool>? Complete) DispatchLocalAgentRequest(JsonObject request)
    {
        static JsonObject Denied()=>AgentContract.Error("SESSION_REQUIRED",
            "No approved local connection. Ask the person to connect Lino explicitly.");
        if (!AgentContract.ReadId(request["session"],out var claim) ||
            request["method"] is not JsonValue value || !value.TryGetValue<string>(out var method))
            return (Denied(),null);
        request.Remove("session");
        var grant=agentGrants.Find(claim);
        if (method=="session.revoke")
        {
            if(request.Count!=1)return (Denied(),null);
            if(agentPendingClaim==claim)agentPendingClaim=null;
            else if(grant is null)return (Denied(),null);
            if(grant is not null)agentGrants.Revoke(grant.Id); ForgetAgentPage(claim);
            return (new JsonObject { ["ok"]=true,["text"]="Local connection revoked." },null);
        }
        if (method=="session.request")
        {
            if(request.Count!=1)return (Denied(),null);
            if(grant is not null)
                return (new JsonObject { ["ok"]=true,["text"]="This connection is already approved." },null);
            if(!agentGrants.HasCapacity)
                return (AgentContract.Error("CONNECTION_UNAVAILABLE","Revoke an existing connection in Lino before connecting another."),null);
            if(agentHost is not { } listener || agentFocusPending ||
                agentConnectionFinishedAt is { } last && Environment.TickCount64-last<30_000)
                return (AgentContract.Error("CONNECTION_UNAVAILABLE","Wait for the current approval, then ask again."),null);
            var owner=PublicAgentWindows().FirstOrDefault(w=>w.IsActive && w.IsEnabled);
            if(owner is null || !owner.settings.AgentEnabled || owner.fullscreen ||
                owner.ResolveAgentWorkspace() is not { } space ||
                owner.session.Spaces.FirstOrDefault(item=>item.Id==space) is not { } selected)
                return (AgentContract.Error("CONNECTION_UNAVAILABLE","Keep an ordinary Lino window in the foreground."),null);
            var configured=owner.settings.AgentWorkspaceId;
            bool Current() => agentPendingClaim==claim && ReferenceEquals(agentHost,listener) && owner.ready && owner.IsActive &&
                owner.settings.AgentEnabled && owner.settings.AgentWorkspaceId==configured &&
                owner.ResolveAgentWorkspace()==space;
            agentFocusPending=true;
            agentPendingClaim=claim;
            return (new JsonObject { ["ok"]=true,["text"]="Approval requested in Lino. Nothing was granted yet." }, delivered =>
            {
                try
                {
                    if (!delivered || !Current()) return;
                    var question=L($"A local process running under your Windows account is requesting access. Lino does not verify the client’s identity. Allow it to list tab titles and website origins in {selected.Name}?\n\nExpires in one hour. You can revoke it in Settings → Agent.",
                        $"同一 Windows 账户下的本机进程正在申请访问。Lino 不验证客户端身份。允许其读取空间「{selected.Name}」中的标签页标题和网站来源吗？\n\n一小时后过期，也可在设置中撤销。");
                    if (MessageBox.Show(owner,question,L("Lino · Approve local connection","Lino · 批准本机连接"),
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes && Current())
                        agentGrants.Approve(claim,space);
                }
                finally
                {
                    if(agentPendingClaim==claim)agentPendingClaim=null;
                    agentFocusPending=false;
                    if(delivered)agentConnectionFinishedAt=Environment.TickCount64;
                }
            });
        }
        if (grant is null)return (Denied(),null);
        bool HasGrant()=>ReferenceEquals(agentGrants.Find(claim),grant);
        if(AgentContract.IsPageRequest(method))
            return DispatchAgentPage(request,method,claim,grant.SpaceId,HasGrant);
        if(method=="tab.request_address_draft")
        {
            if(request.Count!=3 || !AgentContract.ReadId(request["space"],out var space) ||
                !AgentContract.ReadAddressDraft(request["url"],out var address))
                return (AgentContract.Error("INVALID_PARAMS","Provide only a full Space ID and a canonical HTTPS address."),null);
            var complete=space==grant.SpaceId ? PrepareAgentAddressDraft(space,address,HasGrant) : null;
            return complete is null
                ? (AgentContract.Error("ADDRESS_DRAFT_UNAVAILABLE","Address draft unavailable in this window or Space."),null)
                : (new JsonObject { ["ok"]=true,["status"]="confirmation_requested",
                    ["text"]="Approval requested to show an address draft. No address was opened." },complete);
        }
        if (method=="tab.request_blank")
        {
            if(request.Count!=2 || !AgentContract.ReadId(request["space"],out var space))
                return (AgentContract.Error("INVALID_PARAMS","Provide only a full Space ID."),null);
            var complete=space==grant.SpaceId ? PrepareAgentBlankTab(space,HasGrant) : null;
            return complete is null
                ? (AgentContract.Error("BLANK_TAB_UNAVAILABLE","Blank tab request unavailable in this window or Space."),null)
                : (new JsonObject { ["ok"]=true,["status"]="confirmation_requested",
                    ["text"]="Confirmation requested in Lino. No tab was opened by this command." },complete);
        }
        if (AgentContract.IsFocusRequest(request))
        {
            var reply=AgentContract.PrepareFocus(request,
                proposal=>proposal.SpaceId==grant.SpaceId ? PrepareAgentTabFocus(proposal,HasGrant) : null,
                out var complete);
            return (reply,complete);
        }
        var allowed=ReadAgentSpaces().Where(space=>space.Id==grant.SpaceId.ToString()).ToArray();
        return (AgentContract.Query(request,allowed),null);
    }

    private static Action<bool>? PrepareAgentAddressDraft(Guid space,string address,Func<bool> hasGrant)
    {
        if(agentHost is not { } host || agentFocusPending ||
            agentFocusFinishedAt is { } last && Environment.TickCount64-last<30_000)
            return null;
        var w=PublicAgentWindows().FirstOrDefault(window=>window.IsActive);
        if(w is null || w.cursor.SpaceId!=space || w.ResolveAgentWorkspace()!=space) return null;
        var workspace=w.settings.AgentWorkspaceId;
        var selected=w.Space;
        var active=w.Active;
        var document=active is null ? null : w.ReadAgentTabDocument(active.Id);
        bool Current()=>hasGrant() && ReferenceEquals(agentHost,host) && w.ready && w.IsActive && w.IsEnabled &&
            !w.ExcludesPublicIntegrations && !w.fullscreen && !w.videoFullscreen && w.addressEditingTarget is null &&
            w.settings.AgentEnabled && w.settings.AgentAddressDraftEnabled && w.settings.AgentWorkspaceId==workspace &&
            w.cursor.SpaceId==space && w.ResolveAgentWorkspace()==space && ReferenceEquals(w.Space,selected) &&
            ReferenceEquals(w.Active,active) && (active is null ? selected.Tabs.Count==0 :
                document is not null && ReferenceEquals(w.ReadAgentTabDocument(active.Id),document));
        bool BeforeDraft()=>w.launcher?.IsOpen!=true && Current();
        if(!BeforeDraft())return null;

        agentFocusPending=true;
        return delivered=>{
            try
            {
                if(!delivered || !BeforeDraft())return;
                var question=L($"Show this proposed HTTPS address in Lino? Nothing will open unless you press Enter in the draft.\n\n{address}",
                    $"在 Lino 中显示此 HTTPS 网址？只有你在草稿中按 Enter 后才会打开。\n\n{address}");
                if(MessageBox.Show(w,question,L("Lino · Confirm address draft","Lino · 确认网址草稿"),
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || !BeforeDraft())
                    return;
                long shown=Environment.TickCount64;
                w.OpenLauncher(edit:false,addressDraft:address,draftCurrent:()=>Environment.TickCount64-shown<60_000 && Current());
            }
            finally
            {
                agentFocusPending=false;
                if(delivered)agentFocusFinishedAt=Environment.TickCount64;
            }
        };
    }

    private static Action<bool>? PrepareAgentBlankTab(Guid space,Func<bool> hasGrant)
    {
        if(agentHost is not { } host || agentFocusPending ||
            agentFocusFinishedAt is { } last && Environment.TickCount64-last<30_000)
            return null;
        var w=PublicAgentWindows().FirstOrDefault(window=>window.IsActive);
        if(w is null || w.cursor.SpaceId!=space || w.ResolveAgentWorkspace()!=space) return null;
        var workspace=w.settings.AgentWorkspaceId;
        var active=w.Active;
        var selected=w.Space;
        var document=active is null ? null : w.ReadAgentTabDocument(active.Id);
        bool Current() => hasGrant() && ReferenceEquals(agentHost,host) && w.ready && w.IsActive && w.IsEnabled &&
            !w.ExcludesPublicIntegrations && !w.fullscreen && !w.videoFullscreen &&
            w.launcher?.IsOpen!=true && w.addressEditingTarget is null &&
            w.settings.AgentEnabled && w.settings.AgentBlankTabEnabled && w.settings.AgentWorkspaceId==workspace &&
            w.cursor.SpaceId==space && w.ResolveAgentWorkspace()==space && ReferenceEquals(w.Space,selected) &&
            ReferenceEquals(w.Active,active) && (active is null ? selected.Tabs.Count==0 :
                document is not null && ReferenceEquals(w.ReadAgentTabDocument(active.Id),document));
        if(!Current()) return null;

        agentFocusPending=true;
        return delivered=>{
            try
            {
                if(!delivered || !Current())return;
                var question=L("A local tool requests opening one blank tab in this Space. No website will be opened. Open the tab?",
                    "一个本机工具请求在当前空间中打开一个空白标签页，不会打开任何网站。打开此标签页？");
                if(MessageBox.Show(w,question,L("Lino · Confirm blank tab","Lino · 确认打开空白标签页"),
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes && Current())
                    w.OpenUrl("about:blank");
            }
            finally
            {
                agentFocusPending=false;
                if(delivered)agentFocusFinishedAt=Environment.TickCount64;
            }
        };
    }

    private static Action<bool>? PrepareAgentTabFocus(AgentFocusRequest request,Func<bool> hasGrant)
    {
        if (agentHost is not { } host || agentFocusPending ||
            agentFocusFinishedAt is { } last && Environment.TickCount64 - last < 30_000)
            return null;
        var w = PublicAgentWindows().FirstOrDefault(w => w.IsActive);
        bool find = request.FindQuery != null, close = request.Close;
        if (w == null || !w.AgentTabRequestAvailable(request.SpaceId,find,close) ||
            w.Active is not { } active || (active.Id == request.TabId) != (find || close) ||
            w.VisibleTabs(w.Space).FirstOrDefault(t => t.Id == request.TabId) is not { } target || close && target.Kind != TabKind.Normal ||
            w.ReadAgentTabDocument(active.Id) is not { } currentDocument ||
            w.ReadAgentTabDocument(target.Id) is not { } targetDocument) return null;

        var workspacePreference=w.settings.AgentWorkspaceId;
        bool StillCurrent() => hasGrant() && ReferenceEquals(agentHost, host) && w.settings.AgentWorkspaceId==workspacePreference &&
            w.AgentTabRequestAvailable(request.SpaceId,find,close) &&
            w.Active == active && w.VisibleTabs(w.Space).Contains(target) && (!close || target.Kind == TabKind.Normal) &&
            ReferenceEquals(w.ReadAgentTabDocument(active.Id), currentDocument) &&
            ReferenceEquals(w.ReadAgentTabDocument(target.Id), targetDocument);

        agentFocusPending = true;
        return delivered => {
            try {
                // No dialog before a successful pipe reply. A request is not a standing grant.
                if (!delivered || !StillCurrent()) return;
                var site = AgentContract.Origin(targetDocument.Url);
                var title = AgentContract.ApprovalTitle(targetDocument.Title,targetDocument.Url);
                var prompt = close
                    ? L($"A local tool requests closing this tab:\n\n{title}\n{site}\n\nUnsaved work in this tab may be lost. Close it?",
                        $"一个本机工具请求关闭此标签页：\n\n{title}\n{site}\n\n未保存的内容可能丢失。关闭此页？")
                    : find
                    ? L($"A local tool requests finding this text in the current tab:\n\n“{request.FindQuery}”\n\n{title}\n{site}\n\nSearch this page?",
                        $"一个本机工具请求在当前标签页查找：\n\n“{request.FindQuery}”\n\n{title}\n{site}\n\n查找此页？")
                    : L($"A local tool requests switching to this open tab:\n\n{title}\n{site}\n\nSwitch now?",
                        $"一个本机工具请求切换到这个已打开的标签页：\n\n{title}\n{site}\n\n现在切换吗？");
                var caption = close ? L("Lino · Confirm tab close", "Lino · 确认关闭标签页")
                    : find ? L("Lino · Confirm find in page", "Lino · 确认页内查找")
                                   : L("Lino · Confirm tab switch", "Lino · 确认切换标签页");
                if (MessageBox.Show(w,prompt,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)
                    != MessageBoxResult.Yes || !StillCurrent()) return;
                if (request.FindQuery is { } query) w.OpenAgentFind(targetDocument,query);
                else if(close) w.CloseTab(target);
                else w.SelectTab(target);
            } finally {
                agentFocusPending = false;
                if (delivered) agentFocusFinishedAt = Environment.TickCount64;
            }
        };
    }

    private Guid? ResolveAgentWorkspace() => LocalAgentWorkspace.Resolve(settings.AgentWorkspaceId,cursor.SpaceId,
        session.Spaces.Where(s=>!profile.IsManagedSpaceReserved(s.Id)).Select(s=>s.Id),ExcludesPublicIntegrations);

    private bool AgentTabRequestAvailable(Guid space,bool find,bool close) => ready && IsActive && IsEnabled && !ExcludesPublicIntegrations &&
        !fullscreen && !videoFullscreen && settings.AgentEnabled &&
        (find ? settings.AgentFindEnabled : close ? settings.AgentTabCloseEnabled : settings.AgentTabFocusEnabled) && cursor.SpaceId == space &&
        ResolveAgentWorkspace()==space;

    private TabPageState? ReadAgentTabDocument(Guid id)
    {
        if (rendererSpaces.GetValueOrDefault(id) != cursor.SpaceId ||
            pages.GetValueOrDefault(id.ToString()) is not { IsLoading: false, Error: null } state ||
            !Uri.TryCreate(state.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            !Surface.HasReadyDocument(cursor.SpaceId.ToString(),id.ToString(),state.Url)) return null;
        return state;
    }

    private static void StopAgentHost() { agentPendingClaim=null; ForgetAgentPage(); agentGrants.RevokeAll(); agentHost?.Dispose(); agentHost = null; }
}
