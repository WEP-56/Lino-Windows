using System.Runtime.InteropServices;
using System.Windows;
using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

namespace Lino.Windows;

public partial class MainWindow
{
    private string? ResolveSpaceProxy(string raw)
    {
        if (!Guid.TryParse(raw, out var id) || session.Spaces.FirstOrDefault(s => s.Id == id) is not { } space)
            throw new FormatException("The Space no longer has a browser route.");
        // TabSurface invokes this before choosing the WebView2 environment
        // options, including for a pending popup or retry after failure.
        if (!privateMode) profile.MarkSpaceEnvironmentRequested(id);
        return SavedProxyProfiles.Resolve(space.Preferences, settings.SavedProxies);
    }

    internal bool RequiresSpaceProxyRestart(Guid spaceId) =>
        privateMode || !session.Spaces.Any(space => space.Id == spaceId) || profile.HasRequestedSpaceEnvironment(spaceId);

    // On success the caller owns the lease until it finishes the next operation.
    // No route, preferences, or catalog entries are modified here.
    internal async Task<IDisposable?> TryRetireCurrentSpaceRendererAsync(Guid spaceId,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (!ready || privateMode || Space.Id!=spaceId || Active is not { } tab ||
            rendererSpaces.GetValueOrDefault(tab.Id)!=spaceId || fullscreen || videoFullscreen || cancellationToken.IsCancellationRequested ||
            profile.TryBlockSpaceRenderers(spaceId) is not { } lease) return null;

        bool transfer=false;
        try
        {
            var key=spaceId.ToString();
            var windows=Application.Current.Windows.OfType<MainWindow>()
                .Where(window=>window.profile==profile&&!window.privateMode).ToArray();
            if (!windows.Contains(this) || profile.HasPendingNativeSpaceWork(spaceId) ||
                windows.Any(window=>window.Surface.HasLiveDownload ||
                    (window!=this && window.Surface.PreventsPeerRetirement(key)))) return null;

            var owned=rendererSpaces.Where(pair=>pair.Value==spaceId).Select(pair=>pair.Key).ToHashSet();
            var targets=Space.Tabs.Where(candidate=>owned.Contains(candidate.Id)).OrderBy(candidate=>candidate==tab).ToArray();
            if (targets.Length!=owned.Count) return null;
            var urls=targets.ToDictionary(target=>target.Id.ToString(),target=>target.Url,StringComparer.Ordinal);
            using (var watch=Surface.WatchSpaceRendererRetirement(key,tab.Id.ToString(),urls))
            {
                if (watch==null) return null;
                foreach (var target in targets) ReleaseRenderer(target.Id);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await watch.WaitForNormalExitAsync(timeout.Token);
            }
            if (!ready || Space.Id!=spaceId || Active!=tab) return null;
            transfer=true;
            return lease;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or COMException)
        {
            // The old settings are authoritative; do not unlock a new route.
            return null;
        }
        finally { if (!transfer) lease.Dispose(); }
    }

    internal async Task<bool> TryApplyFixedSpaceRouteAsync(Guid spaceId,
        IReadOnlyDictionary<string,string> expected,IReadOnlyDictionary<string,string> proposed,
        IReadOnlyList<SavedProxyProfile> catalog,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (privateMode || !ready || Space.Id!=spaceId || Active is not { } tab ||
            cancellationToken.IsCancellationRequested) return false;
        var space=Space;
        var old=new Dictionary<string,string>(expected,StringComparer.Ordinal);
        var draft=new Dictionary<string,string>(proposed,StringComparer.Ordinal);
        var oldCatalog=catalog.ToArray();
        bool StillCurrent()=>ready && ReferenceEquals(Space,space) && Active==tab;
        bool InputsUnchanged()=>settings.SavedProxies.SequenceEqual(oldCatalog) && space.Preferences.Count==old.Count &&
            old.All(pair=>space.Preferences.TryGetValue(pair.Key,out var value)&&value==pair.Value);
        bool CanContinue()=>StillCurrent() && InputsUnchanged() && !cancellationToken.IsCancellationRequested &&
            Application.Current.Windows.OfType<MainWindow>().Count(window=>window.profile==profile&&!window.privateMode)==1;
        if (!CanContinue() || !SavedProxyProfiles.IsFixedBindingChange(old,draft,oldCatalog)) return false;

        bool committed=false;
        try
        {
            using var lease=await TryRetireCurrentSpaceRendererAsync(spaceId,cancellationToken);
            if (lease==null || !CanContinue()) return false;
            store.SaveFixedSpaceRoute(session,settings,spaceId,draft);
            committed=true;
            return true;
        }
        catch (Exception ex) when (ex is BrowserStateConflictException or SqliteException)
        {
            return false;
        }
        finally
        {
            // Reopen only after exact retirement and successful commit. Other
            // tabs keep their catalog entries and reopen normally when selected.
            if (committed && !rendererSpaces.ContainsKey(tab.Id) && StillCurrent())
                _=ShowActive();
        }
    }

    private void OpenSpaceProxy()
    {
        if (privateMode) return;
        if (Privacy.SpacePrivacyDialog.Edit(this,Space,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,RequiresSpaceProxyRestart,
            focusProxy:true,applyFixedRoute:TryApplyFixedSpaceRouteAsync)) ProfileChanged();
    }

    // Do not expose restart reservation or recovery until the normal managed
    // engine can safely resume the existing Space after restart.
    private static readonly bool ManagedNormalSpaceMenuEnabled=false;
    private bool managedIntentConfirmationOpen;

    private bool CanChangeManagedSpaceIntent(SpaceState space) =>
        ManagedNormalSpaceMenuEnabled && ready && !privateMode &&
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture==Architecture.X64 &&
        ReferenceEquals(Space,space) && Application.Current.Windows.OfType<MainWindow>().Count()==1 &&
        !fullscreen && !videoFullscreen && !Surface.HasLiveDownload &&
        !profile.HasPendingNativeSpaceWork(space.Id) && !Surface.HasPendingNativeWork(space.Id.ToString());

    private SavedProxyProfile? CurrentReservableManagedRoute(SpaceState space)
    {
        if (ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences) ||
            space.Preferences.ContainsKey(ProxyEndpoint.Preference) ||
            !space.Preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding) ||
            !Guid.TryParse(binding,out var id)) return null;
        var route=ManagedRecoveryRoutes().SingleOrDefault(candidate=>candidate.Id==id);
        return route?.Endpoint.StartsWith("http://",StringComparison.Ordinal)==true ? route : null;
    }

    private SavedProxyProfile[] ManagedRecoveryRoutes() => settings.SavedProxies
        .GroupBy(route=>route.Id).Where(group=>group.Count()==1).Select(group=>group.Single())
        .Where(route=>
        {
            try {return SavedProxyProfiles.Create(route.Name,route.Endpoint,[],route.Id)==route;}
            catch (Exception ex) when (ex is ArgumentException or FormatException) {return false;}
        }).ToArray();

    private void BindManagedSpaceRecovery()
    {
        ManagedSpaceRecoveryLabel.Text=L("Choose an existing saved proxy for ordinary browsing after restart.",
            "请选择一个已保存的代理。重启后将用它进行普通浏览。");
        System.Windows.Automation.AutomationProperties.SetName(ManagedSpaceRecoveryRoute,ManagedSpaceRecoveryLabel.Text);
        DisableManagedSpaceButton.Content=L("Disable managed proxy and quit…","停用托管代理并退出…");
        ManagedSpaceRecoveryRoute.SelectionChanged+=(_,_)=>DisableManagedSpaceButton.IsEnabled=
            ManagedSpaceRecoveryRoute.SelectedItem is ManagedRouteChoice;
        DisableManagedSpaceButton.Click+=(_,_)=>DisableCurrentManagedSpace();
    }

    private sealed record ManagedRouteChoice(SavedProxyProfile Route)
    {
        public string Label => $"{Route.Name} · {Route.Endpoint}";
    }

    private void ShowManagedSpaceRecovery()
    {
        RetryButton.Visibility=Visibility.Collapsed;
        ManagedSpaceRecovery.Visibility=Visibility.Visible;
        ErrorTitle.Text=L("Managed proxy is paused","托管代理已暂停");
        var routes=ManagedRecoveryRoutes().Select(route=>new ManagedRouteChoice(route)).ToArray();
        ManagedSpaceRecoveryRoute.DisplayMemberPath=nameof(ManagedRouteChoice.Label);
        ManagedSpaceRecoveryRoute.ItemsSource=routes;
        ManagedSpaceRecoveryRoute.SelectedIndex=-1;
        if (routes.Length==0) ErrorText.Text=L("Ordinary browsing is blocked. Add a fixed saved proxy in Settings to recover this Space.",
            "普通浏览已停用。请先在设置中添加固定代理，再恢复此空间。");
    }

    private void ReserveCurrentManagedSpace()
    {
        var space=Space;
        if (!CanChangeManagedSpaceIntent(space) || CurrentReservableManagedRoute(space) is not { } route) return;
        ConfirmManagedIntentAndQuit(space,route,disable:false,capturedIntent:null);
    }

    private void DisableCurrentManagedSpace()
    {
        var space=Space;
        if (!CanChangeManagedSpaceIntent(space) ||
            !space.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var capturedIntent) ||
            ManagedSpaceRecoveryRoute.SelectedItem is not ManagedRouteChoice choice) return;
        ConfirmManagedIntentAndQuit(space,choice.Route,disable:true,capturedIntent:capturedIntent);
    }

    private void ConfirmManagedIntentAndQuit(SpaceState space,SavedProxyProfile route,bool disable,string? capturedIntent)
    {
        if (managedIntentConfirmationOpen) return;
        bool InputsAreCurrent()=>CanChangeManagedSpaceIntent(space) && (disable
            ? space.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var intent) && intent==capturedIntent &&
              ManagedRecoveryRoutes().Contains(route)
            : CurrentReservableManagedRoute(space)==route);
        if (!InputsAreCurrent()) return;
        managedIntentConfirmationOpen=true;
        try
        {
            var caption=disable ? L("Disable managed proxy and quit","停用托管代理并退出") : L("Reserve managed proxy and quit","预留托管代理并退出");
            var detail=disable
                ? L($"After restarting, {space.Name} will use {route.Name} ({route.Endpoint}) for ordinary browsing. Disable the managed reservation and quit?",
                    $"重启后，{space.Name} 将通过 {route.Name}（{route.Endpoint}）进行普通浏览。要停用托管预留并退出吗？")
                : L($"After restarting, {space.Name} will stay blocked until its managed proxy is started. Reserve {route.Name} ({route.Endpoint}) and quit?",
                    $"重启后，{space.Name} 在启动托管代理前将无法浏览。要预留 {route.Name}（{route.Endpoint}）并退出吗？");
            if (MessageBox.Show(this,detail,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return;
            if (!InputsAreCurrent() || !profile.SaveManagedIntentForRestart(space.Id,route,disable,capturedIntent))
            {
                ShowFailure();
                return;
            }
        }
        catch (BrowserStateConflictException)
        {
            profile.ReportConflict();
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or SqliteException)
        {
            ShowFailure();
            return;
        }
        finally {managedIntentConfirmationOpen=false;}
        Application.Current.Shutdown();

        void ShowFailure()
        {
            if (!ready) return;
            MessageBox.Show(this,L("The route or Space could not be verified. The current managed reservation is unchanged.",
                "无法验证代理或空间。当前托管预留保持不变。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    internal bool SaveNamedProxies(IReadOnlyList<SavedProxyProfile> proxies)
    {
        var old = settings.SavedProxies;
        settings.SavedProxies = [..proxies];
        if (profile.SaveSettings()) return true;
        settings.SavedProxies = old;
        return false;
    }
}
