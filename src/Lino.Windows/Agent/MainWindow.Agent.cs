using System.IO;
using System.Windows;
using Lino.Windows.Agent;
using Lino.Windows.Engine;

namespace Lino.Windows;

public partial class MainWindow
{
    // One pipe per browser process, not per window. Every access here runs on the UI dispatcher.
    private static BrowserAgentHost? agentHost;
    private bool agentCloseHook;
    private static bool agentFocusPending;
    private static long? agentFocusFinishedAt;

    // Listener health is not client discovery: the request pipe has no pairing sessions.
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
            agentHost = new BrowserAgentHost(Dispatcher, ReadAgentSpaces, PrepareAgentTabFocus);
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
            scope.Tabs.Select(t => {
                var id = t.Id.ToString();
                var info = focused.LocalDetails(t);
                return new AgentTab(id, info.Title, info.Url, t.Id == focused.cursor.SelectedTab(scope.Id),
                    focused.pages.GetValueOrDefault(id)?.IsLoading == true);
            }).ToArray())];
    }

    private static Action<bool>? PrepareAgentTabFocus(AgentFocusRequest request)
    {
        if (agentHost is not { } host || agentFocusPending ||
            agentFocusFinishedAt is { } last && Environment.TickCount64 - last < 30_000)
            return null;
        var w = PublicAgentWindows().FirstOrDefault(w => w.IsActive);
        bool find = request.FindQuery != null;
        if (w == null || !w.AgentTabRequestAvailable(request.SpaceId,find) ||
            w.Active is not { } active || (active.Id == request.TabId) != find ||
            w.Space.Tabs.FirstOrDefault(t => t.Id == request.TabId) is not { } target ||
            w.ReadAgentTabDocument(active.Id) is not { } currentDocument ||
            w.ReadAgentTabDocument(target.Id) is not { } targetDocument) return null;

        var workspacePreference=w.settings.AgentWorkspaceId;
        bool StillCurrent() => ReferenceEquals(agentHost, host) && w.settings.AgentWorkspaceId==workspacePreference &&
            w.AgentTabRequestAvailable(request.SpaceId,find) &&
            w.Active == active && w.Space.Tabs.Contains(target) &&
            ReferenceEquals(w.ReadAgentTabDocument(active.Id), currentDocument) &&
            ReferenceEquals(w.ReadAgentTabDocument(target.Id), targetDocument);

        agentFocusPending = true;
        return delivered => {
            try {
                // No dialog before a successful pipe reply. A request is not a standing grant.
                if (!delivered || !StillCurrent()) return;
                var site = AgentContract.Origin(targetDocument.Url);
                var title = AgentContract.ApprovalTitle(targetDocument.Title,targetDocument.Url);
                var prompt = find
                    ? L($"A local tool requests finding this text in the current tab:\n\n“{request.FindQuery}”\n\n{title}\n{site}\n\nSearch this page?",
                        $"一个本机工具请求在当前标签页查找：\n\n“{request.FindQuery}”\n\n{title}\n{site}\n\n查找此页？")
                    : L($"A local tool requests switching to this open tab:\n\n{title}\n{site}\n\nSwitch now?",
                        $"一个本机工具请求切换到这个已打开的标签页：\n\n{title}\n{site}\n\n现在切换吗？");
                var caption = find ? L("Lino · Confirm find in page", "Lino · 确认页内查找")
                                   : L("Lino · Confirm tab switch", "Lino · 确认切换标签页");
                if (MessageBox.Show(w,prompt,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)
                    != MessageBoxResult.Yes || !StillCurrent()) return;
                if (request.FindQuery is { } query) w.OpenAgentFind(targetDocument,query);
                else w.SelectTab(target);
            } finally {
                agentFocusPending = false;
                if (delivered) agentFocusFinishedAt = Environment.TickCount64;
            }
        };
    }

    private Guid? ResolveAgentWorkspace() => LocalAgentWorkspace.Resolve(settings.AgentWorkspaceId,cursor.SpaceId,
        session.Spaces.Where(s=>!profile.IsManagedSpaceReserved(s.Id)).Select(s=>s.Id),ExcludesPublicIntegrations);

    private bool AgentTabRequestAvailable(Guid space,bool find) => ready && IsActive && IsEnabled && !ExcludesPublicIntegrations &&
        !fullscreen && !videoFullscreen && settings.AgentEnabled &&
        (find ? settings.AgentFindEnabled : settings.AgentTabFocusEnabled) && cursor.SpaceId == space &&
        ResolveAgentWorkspace()==space;

    private TabPageState? ReadAgentTabDocument(Guid id)
    {
        if (rendererSpaces.GetValueOrDefault(id) != cursor.SpaceId ||
            pages.GetValueOrDefault(id.ToString()) is not { IsLoading: false, Error: null } state ||
            !Uri.TryCreate(state.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            !Surface.HasReadyDocument(cursor.SpaceId.ToString(),id.ToString(),state.Url)) return null;
        return state;
    }

    private static void StopAgentHost() { agentHost?.Dispose(); agentHost = null; }
}
