using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;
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

    private string? ResolveFixedProxyExceptions(string raw)
    {
        if(!Guid.TryParse(raw,out var id) || session.Spaces.FirstOrDefault(s=>s.Id==id) is not {} space)
            throw new FormatException("The Space no longer has a browser route.");
        if(!space.Preferences.TryGetValue(FixedProxyExceptions.Preference,out var binding)) return null;
        return binding ?? throw new FormatException("Invalid direct exception settings.");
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
        if (BrowserTimeDisplay.IsFollowingProxy(draft)&&!BrowserTimeDisplay.CanFollowProxy(draft,oldCatalog))return false;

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

    private bool SharedManagedSpaceLatched => Application.Current.Windows.OfType<MainWindow>()
        .Any(window=>ReferenceEquals(window.profile,profile) && window.HasManagedPersistentLatch);

    private void OpenSpaceProxy()
    {
        if (privateMode || SharedManagedSpaceLatched) return;
        if (Privacy.SpacePrivacyDialog.Edit(this,Space,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,RequiresSpaceProxyRestart,
            focusProxy:true,applyFixedRoute:TryApplyFixedSpaceRouteAsync)) ProfileChanged();
    }

    // The toolbar's quick route choice reuses the same transaction, validation
    // and explicit Apply now / Save and quit confirmation as the full editor.
    private void OpenSpaceProxySelection(SpaceState target,Guid? selected,bool system)
    {
        if(privateMode || SharedManagedSpaceLatched || !ReferenceEquals(Space,target))return;
        if(Privacy.SpacePrivacyDialog.Edit(this,target,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,RequiresSpaceProxyRestart,
            focusProxy:true,applyFixedRoute:TryApplyFixedSpaceRouteAsync,routeOnly:true,selectedRoute:selected,selectSystem:system))ProfileChanged();
    }

    // Experimental reserve and recovery require an explicit restart.
    private static readonly bool ManagedNormalSpaceMenuEnabled=true;
    private bool managedIntentConfirmationOpen;

    private bool CanChangeManagedSpaceIntent(SpaceState space) =>
        ManagedNormalSpaceMenuEnabled && ready && !privateMode && managedPersistentScope is null &&
        !managedPersistentRetirementUncertain &&
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture==Architecture.X64 &&
        ReferenceEquals(Space,space) && Application.Current.Windows.OfType<MainWindow>().Count()==1 &&
        !fullscreen && !videoFullscreen && !Surface.HasLiveDownload &&
        !profile.HasPendingNativeSpaceWork(space.Id) && !Surface.HasPendingNativeWork(space.Id.ToString());

    private bool CanReserveManagedSpace(SpaceState space)
    {
        if (!CanChangeManagedSpaceIntent(space) || !settings.RestoreSession || HasManagedPersistentLatch || Active is not { } tab ||
            rendererSpaces.GetValueOrDefault(tab.Id)!=space.Id ||
            !Surface.HasReadyDocument(space.Id.ToString(),tab.Id.ToString(),LocalDetails(tab).Url))
            return false;
        try
        {
            string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LinoBrowser","WebView2",space.Id.ToString("N"));
            return ManagedWebViewProfileTarget.HasExistingOrdinaryProfile(expected) &&
                Surface.Content is Grid grid && grid.Children.OfType<WebView2>().Any(view=>view.IsVisible &&
                    view.CoreWebView2 is { } core && ManagedWebViewProfileTarget.MatchesOrdinaryProfile(core,expected));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or ArgumentException)
        {return false;}
    }

    private static bool IsFixedLocalPath(string path) => Path.IsPathFullyQualified(path) &&
        Path.GetPathRoot(path) is {Length:3} root && root[1]==':' && new DriveInfo(root).DriveType==DriveType.Fixed;

    private SavedProxyProfile? CurrentReservableManagedRoute(SpaceState space)
    {
        if (ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences) ||
            space.Preferences.ContainsKey(ProxyEndpoint.Preference) ||
            space.Preferences.ContainsKey(FixedProxyExceptions.Preference) ||
            space.Preferences.ContainsKey(BrowserTimeDisplay.Preference) || BrowserWebRtcPolicy.IsEnabled(space.Preferences) ||
            !space.Preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding) ||
            !Guid.TryParse(binding,out var id)) return null;
        var route=ManagedRecoveryRoutes().SingleOrDefault(candidate=>candidate.Id==id);
        return route?.Endpoint.StartsWith("http://",StringComparison.Ordinal)==true ? route : null;
    }

    private sealed record ManagedChainChoice(SavedHttpProxyChain Chain,ManagedStartupRoute Route);

    private IReadOnlyList<ManagedChainChoice> ReservableManagedChains(SavedProxyProfile current)
    {
        if (!ManagedPersistentHttpChainEnabled || settings.SavedHttpChains is not { } chains) return [];
        var choices=new List<ManagedChainChoice>();
        foreach(var chain in chains)
            if(chain is not null && SavedHttpProxyChains.TryResolve(chain,settings.SavedProxies,chains,out var entry,out var exit) &&
                entry==current)
                choices.Add(new(chain,new(entry,exit)));
        return choices;
    }

    private static string ManagedChainOrder(ManagedStartupRoute route) =>
        L($"First proxy: {route.First.Name} ({route.First.Endpoint})\nExit proxy: {route.Second!.Name} ({route.Second.Endpoint})",
            $"第一跳：{route.First.Name}（{route.First.Endpoint}）\n出口：{route.Second!.Name}（{route.Second.Endpoint}）");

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
        if(managedPersistentRetirementUncertain)
        {
            ShowPersistentStopStatus(retired:false,retiring:false);
            return;
        }
        RetryButton.Visibility=Visibility.Collapsed;
        ManagedSpaceRecovery.Visibility=Visibility.Visible;
        ErrorTitle.Text=L("Managed proxy is paused (experimental)","托管代理已暂停（实验性）");
        var routes=ManagedRecoveryRoutes().Select(route=>new ManagedRouteChoice(route)).ToArray();
        ManagedSpaceRecoveryRoute.DisplayMemberPath=nameof(ManagedRouteChoice.Label);
        ManagedSpaceRecoveryRoute.ItemsSource=routes;
        ManagedSpaceRecoveryRoute.SelectedIndex=-1;
        RefreshHeldManagedStart();
        if (routes.Length==0) ErrorText.Text=L("Ordinary browsing is blocked. Add a fixed saved proxy in Settings to recover this Space.",
            "普通浏览已停用。请先在设置中添加固定代理，再恢复此空间。");
    }

    private sealed record HeldManagedArchive(Guid SpaceId,ManagedStartupRoute Route,string Path);
    private HeldManagedArchive? heldManagedArchive;
    private bool heldManagedStartBusy;

    private void BindHeldManagedStart()
    {
        PickHeldManagedArchive.Content=L("Choose runtime…","选择运行时…");
        StartHeldManagedButton.Content=L("Start managed proxy (experimental)","启动托管代理（实验性）");
        PickHeldManagedArchive.Click+=(_,_)=>ChooseHeldManagedArchive();
        StartHeldManagedButton.Click+=async (_,_)=>await StartHeldManagedFromUiAsync();
    }

    private void ClearHeldManagedArchive() => heldManagedArchive=null;

    private ManagedStartupRoute? HeldManagedStartRoute(SpaceState space)
    {
        if (!ManagedPersistentBrowserEnabled || HasManagedPersistentLatch || !CanChangeManagedSpaceIntent(space) ||
            !settings.OnboardingComplete || Active is null || !profile.IsCurrentForManagedStartup ||
            profile.HasRequestedSpaceEnvironment(space.Id)) return null;
        try {return store.ReadManagedStartupRoutePlan(session,settings,space.Id,allowChain:ManagedPersistentHttpChainEnabled,allowAdvanced:ManagedPersistentAdvancedEnabled,allowMixed:ManagedPersistentMixedEnabled);}
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or SqliteException or System.Text.Json.JsonException or IOException)
        {return null;}
    }

    private void RefreshHeldManagedStart()
    {
        bool show=ManagedNormalSpaceMenuEnabled && ManagedPersistentBrowserEnabled && !managedPersistentRetirementUncertain;
        HeldManagedStartPanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if (!show) return;
        var route=HeldManagedStartRoute(Space);
        if (heldManagedArchive is { } selected && (selected.SpaceId!=Space.Id || selected.Route!=route)) ClearHeldManagedArchive();
        PickHeldManagedArchive.IsEnabled=!heldManagedStartBusy && route is not null;
        StartHeldManagedButton.IsEnabled=PickHeldManagedArchive.IsEnabled && heldManagedArchive is not null;
        string archiveStatus=heldManagedStartBusy
            ? L("Starting the managed proxy…","正在启动托管代理…")
            : route is null
                ? L("Starting is unavailable. This Space stays blocked. You can recover below or try again after restarting.",
                    "暂时无法启动。此空间仍禁止浏览。你可以在下方恢复，或重启后重试。")
                : heldManagedArchive is null
                    ? L("Choose the official sing-box 1.14.7 Windows x64 runtime, or explicitly get it from GitHub. No automatic start.",
                        "请选择官方 sing-box 1.14.7 Windows x64 运行时，或明确从 GitHub 获取。不会自动启动。")
                    : L("Official runtime selected. Lino rechecks it before starting.","已选择官方运行时，启动时再次校验。");
        HeldManagedArchiveStatus.Text=route?.MixedChain is not null ? MixedRouteDisplay(route)+"\n\n"+archiveStatus : route?.AdvancedNode is { } node ? AdvancedNodeDisplay(node)+"\n\n"+archiveStatus : route?.Second is not null
            ? ManagedChainOrder(route)+"\n\n"+archiveStatus : archiveStatus;
    }

    private void ChooseHeldManagedArchive()
    {
        var space=Space;
        if (heldManagedStartBusy || HeldManagedStartRoute(space) is not { } route) return;
        if (Privacy.RuntimeArchiveDialog.Choose(this) is not { } path || !ready) return;
        if (ReferenceEquals(Space,space) && HeldManagedStartRoute(space)==route && IsFixedLocalPath(path))
        {
            heldManagedArchive=new(space.Id,route,path);
            RefreshHeldManagedStart();
            return;
        }
        ClearHeldManagedArchive();
        RefreshHeldManagedStart();
        HeldManagedArchiveStatus.Text=L("Choose a ZIP on a local fixed drive for the current held Space.",
            "请为当前暂停的空间选择本地固定磁盘上的 ZIP。");
    }

    private async Task StartHeldManagedFromUiAsync()
    {
        if (heldManagedStartBusy || heldManagedArchive is not { } archive || Space.Id!=archive.SpaceId ||
            HeldManagedStartRoute(Space)!=archive.Route) return;
        heldManagedStartBusy=true;
        ClearHeldManagedArchive();
        RefreshHeldManagedStart();
        ManagedSpaceRecoveryRoute.IsEnabled=false;
        DisableManagedSpaceButton.IsEnabled=false;
        using var closed=new CancellationTokenSource();
        void OnClosed(object? sender,EventArgs args)=>closed.Cancel();
        Closed+=OnClosed;
        bool started=false;
        try { started=await StartHeldManagedSpaceAsync(archive.SpaceId,archive.Path,closed.Token); }
        catch (Exception)
        {
            // The engine owns cleanup and never hands this window to the ordinary renderer.
        }
        finally
        {
            Closed-=OnClosed;
            heldManagedStartBusy=false;
            if (ready)
            {
                ManagedSpaceRecoveryRoute.IsEnabled=!managedPersistentRetirementUncertain;
                DisableManagedSpaceButton.IsEnabled=!managedPersistentRetirementUncertain &&
                    ManagedSpaceRecoveryRoute.SelectedItem is ManagedRouteChoice;
                RefreshHeldManagedStart();
                if (!started && !managedPersistentRetirementUncertain && Space.Id==archive.SpaceId)
                    HeldManagedArchiveStatus.Text=L("Could not start the managed proxy. This Space stays blocked. Use recovery below or try again after restarting.",
                        "未能启动托管代理。此空间仍禁止浏览。请在下方恢复，或重启后重试。");
            }
        }
    }

    private void ReserveCurrentManagedSpace()
    {
        var space=Space;
        if (!CanReserveManagedSpace(space) || CurrentReservableManagedRoute(space) is not { } route) return;
        ConfirmManagedIntentAndQuit(space,route,disable:false,capturedIntent:null);
    }

    private void ReserveCurrentManagedSpaceChain(ManagedChainChoice choice)
    {
        var space=Space;
        if (!CanReserveManagedSpace(space) || CurrentReservableManagedRoute(space)!=choice.Route.First ||
            !ReservableManagedChains(choice.Route.First).Contains(choice)) return;
        ConfirmManagedIntentAndQuit(space,choice.Route.First,disable:false,capturedIntent:null,chainChoice:choice);
    }

    private sealed record ManagedAdvancedChoice(ManagedProxyNodeSnapshot Catalog,SavedManagedProxyNode Node);

    private static string AdvancedNodeDisplay(SavedManagedProxyNode node)=>
        $"{node.Name} ({node.Protocol} · {node.Endpoint["https://".Length..]})";

    private IReadOnlyList<ManagedAdvancedChoice> ReservableAdvancedNodes(bool allowAdvanced=false)
    {
        if(!allowAdvanced || !CanReserveManagedSpace(Space) ||
            !ManagedSpaceIntent.CanReserveAdvanced(Space.Preferences,settings.SavedProxies)) return [];
        try
        {
            var catalog=store.LoadManagedProxyNodes();
            return catalog.Nodes.Select(node=>new ManagedAdvancedChoice(catalog,node)).ToArray();
        }
        catch(Exception error) when(error is InvalidOperationException or FormatException or SqliteException or IOException or System.Text.Json.JsonException)
        {return [];}
    }

    private void ReserveCurrentManagedAdvanced(ManagedAdvancedChoice choice,bool allowAdvanced=false)
    {
        var space=Space;
        bool InputsAreCurrent()=>!heldManagedStartBusy && ReferenceEquals(Space,space) &&
            ReservableAdvancedNodes(allowAdvanced).Any(candidate=>candidate.Catalog.Revision==choice.Catalog.Revision && candidate.Node==choice.Node);
        if(managedIntentConfirmationOpen || !InputsAreCurrent()) return;
        managedIntentConfirmationOpen=true;
        try
        {
            string detail=L($"Reserve {AdvancedNodeDisplay(choice.Node)} for {space.Name}? After restarting, this Space stays blocked until you explicitly start the exact saved node. Replacing or deleting the node requires explicit recovery with an existing saved ordinary proxy. Save and quit?",
                $"为 {space.Name} 预留 {AdvancedNodeDisplay(choice.Node)}？重启后，此空间保持暂停，直至您明确启动原保存节点。替换或删除节点后必须明确选择已保存的普通代理恢复。保存并退出？");
            if(MessageBox.Show(this,detail,L("Reserve advanced proxy and quit","预留高级代理并退出"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            if(!InputsAreCurrent() || !profile.ReserveManagedAdvancedForRestart(space.Id,choice.Catalog,choice.Node))
            {
                MessageBox.Show(this,L("The route or Space changed; reservation unchanged.","线路或空间已变化，预留不变。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
        }
        catch(BrowserStateConflictException) {profile.ReportConflict();return;}
        catch(Exception error) when(error is InvalidOperationException or ArgumentException or FormatException or SqliteException or IOException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this,L("The route or Space could not be verified; reservation unchanged.","无法验证线路或空间，预留不变。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        finally {managedIntentConfirmationOpen=false;}
        Application.Current.Shutdown();
    }

    private sealed record ManagedMixedChoice(HttpAdvancedChainSnapshot Chains,ManagedProxyNodeSnapshot Nodes,SavedHttpAdvancedChain Chain,ManagedStartupRoute Route);
    private static string MixedRouteDisplay(ManagedStartupRoute route)=>
        L($"{route.MixedChain!.Name}\nEntry: {route.First.Name} ({route.First.Endpoint})\nExit: {AdvancedNodeDisplay(route.AdvancedNode!)}",
            $"{route.MixedChain!.Name}\n入口：{route.First.Name}（{route.First.Endpoint}）\n出口：{AdvancedNodeDisplay(route.AdvancedNode!)}");
    private IReadOnlyList<ManagedMixedChoice> ReservableMixedChains(bool allowMixed=false)
    {
        if(!allowMixed || !CanReserveManagedSpace(Space) || !ManagedSpaceIntent.CanReserveAdvanced(Space.Preferences,settings.SavedProxies))return [];
        try
        {
            var chains=store.LoadHttpAdvancedChains();var nodes=store.LoadManagedProxyNodes();var result=new List<ManagedMixedChoice>();
            foreach(var chain in chains.Chains)
                if(SavedHttpAdvancedChains.TryResolve(chain,settings.SavedProxies,nodes.Nodes,out var entry,out var exit))
                    result.Add(new(chains,nodes,chain,new(entry,new SavedProxyProfile(exit.Id,exit.Name,exit.Endpoint),exit,chain)));
            return result;
        }
        catch(Exception error) when(error is FormatException or InvalidOperationException or SqliteException or IOException or System.Text.Json.JsonException){return [];}
    }
    private void ReserveCurrentManagedMixed(ManagedMixedChoice choice,bool allowMixed=false)
    {
        var space=Space;
        bool Current()=>!heldManagedStartBusy && ReferenceEquals(Space,space) && ReservableMixedChains(allowMixed).Any(candidate=>
            candidate.Chains.Revision==choice.Chains.Revision && candidate.Nodes.Revision==choice.Nodes.Revision && candidate.Route==choice.Route);
        if(managedIntentConfirmationOpen||!Current())return;
        managedIntentConfirmationOpen=true;
        try
        {
            string detail=L($"Reserve this exact ordered pair for {space.Name}? The space stays held after restart until explicitly started.\n\n{MixedRouteDisplay(choice.Route)}\n\nSave and quit?",
                $"为 {space.Name} 预留此固定顺序的双跳链？重启后空间会保持暂停，直至明确启动。\n\n{MixedRouteDisplay(choice.Route)}\n\n保存并退出？");
            if(MessageBox.Show(this,detail,L("Reserve mixed proxy and quit","预留混合代理并退出"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!Current()||!profile.ReserveManagedMixedForRestart(space.Id,choice.Chains,choice.Nodes,choice.Chain))throw new InvalidOperationException("The exact mixed pair changed.");
        }
        catch(BrowserStateConflictException){profile.ReportConflict();return;}
        catch(Exception error) when(error is FormatException or InvalidOperationException or ArgumentException or SqliteException or IOException or System.Text.Json.JsonException)
        {MessageBox.Show(this,L("The exact pair could not be verified; reservation unchanged.","无法验证固定双跳链，预留不变。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);return;}
        finally {managedIntentConfirmationOpen=false;}
        Application.Current.Shutdown();
    }

    private void DisableCurrentManagedSpace()
    {
        var space=Space;
        if (heldManagedStartBusy || !CanChangeManagedSpaceIntent(space) ||
            !space.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var capturedIntent) ||
            ManagedSpaceRecoveryRoute.SelectedItem is not ManagedRouteChoice choice) return;
        ConfirmManagedIntentAndQuit(space,choice.Route,disable:true,capturedIntent:capturedIntent);
    }

    private void ConfirmManagedIntentAndQuit(SpaceState space,SavedProxyProfile route,bool disable,string? capturedIntent,
        ManagedChainChoice? chainChoice=null)
    {
        if (managedIntentConfirmationOpen) return;
        bool InputsAreCurrent()=>!heldManagedStartBusy && CanChangeManagedSpaceIntent(space) && (disable
            ? space.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var intent) && intent==capturedIntent &&
              ManagedRecoveryRoutes().Contains(route)
            : CanReserveManagedSpace(space) && CurrentReservableManagedRoute(space)==route &&
              (chainChoice is null || ReservableManagedChains(route).Contains(chainChoice)));
        if (!InputsAreCurrent()) return;
        managedIntentConfirmationOpen=true;
        try
        {
            var caption=disable ? L("Disable managed proxy and quit","停用托管代理并退出") : L("Reserve managed proxy and quit","预留托管代理并退出");
            var detail=disable
                ? L($"After restarting, {space.Name} will use {route.Name} ({route.Endpoint}) for ordinary browsing. Disable the managed reservation and quit?",
                    $"重启后，{space.Name} 将通过 {route.Name}（{route.Endpoint}）进行普通浏览。要停用托管预留并退出吗？")
                : chainChoice is not null
                ? L($"Reserve the saved two-hop proxy {chainChoice.Chain.Name} (experimental) for {space.Name}? After restarting, this Space stays blocked until you start the frozen route.\n\n{ManagedChainOrder(chainChoice.Route)}\n\nReserve and quit?",
                    $"要为 {space.Name} 预留已保存的双跳代理 {chainChoice.Chain.Name}（实验性）吗？重启后，此空间会保持暂停，直到你启动这条固定线路。\n\n{ManagedChainOrder(chainChoice.Route)}\n\n预留并退出？")
                : L($"This experimental feature supports one existing Space and one saved HTTP proxy without authentication. After restarting, {space.Name} stays blocked until its managed proxy is started. Reserve {route.Name} ({route.Endpoint}) and quit?",
                    $"此实验功能只支持一个现有空间和一个无需认证的已保存 HTTP 代理。重启后，{space.Name} 在启动托管代理前将无法浏览。要预留 {route.Name}（{route.Endpoint}）并退出吗？");
            if (MessageBox.Show(this,detail,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return;
            if (!InputsAreCurrent() || !profile.SaveManagedIntentForRestart(space.Id,route,disable,capturedIntent,chainChoice?.Chain))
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

    internal bool SaveNamedHttpPairs(IReadOnlyList<SavedHttpProxyChain> pairs)
    {
        if (SharedManagedSpaceLatched || !ready) return false;
        var old=settings.SavedHttpChains;
        settings.SavedHttpChains=[..pairs];
        bool saved=false;
        try {return saved=profile.SaveSettings();}
        finally {if(!saved) settings.SavedHttpChains=old;}
    }

    internal bool SaveNamedProxyCatalog(IReadOnlyList<SavedProxyProfile> proxies,IReadOnlyList<SavedHttpProxyChain> pairs)
    {
        if(SharedManagedSpaceLatched || !ready || ChangesRouteWithExceptions(proxies)) return false;
        var oldProxies=settings.SavedProxies;
        var oldPairs=settings.SavedHttpChains;
        settings.SavedProxies=[..proxies];
        settings.SavedHttpChains=[..pairs];
        bool saved=false;
        try {return saved=profile.SaveSettings();}
        finally
        {
            if(!saved)
            {
                settings.SavedProxies=oldProxies;
                settings.SavedHttpChains=oldPairs;
            }
        }
    }

    private bool ChangesRouteWithExceptions(IReadOnlyList<SavedProxyProfile> proposed) =>
        SpaceSettingsTargets.Any(space=>space.Preferences.ContainsKey(FixedProxyExceptions.Preference) &&
            SavedProxyProfiles.EffectiveRoute(space.Preferences,settings.SavedProxies)!=
            SavedProxyProfiles.EffectiveRoute(space.Preferences,proposed));

    internal bool SaveNamedProxies(IReadOnlyList<SavedProxyProfile> proxies)
    {
        if (SharedManagedSpaceLatched || ChangesRouteWithExceptions(proxies)) return false;
        var old = settings.SavedProxies;
        settings.SavedProxies = [..proxies];
        if (profile.SaveSettings()) return true;
        settings.SavedProxies = old;
        return false;
    }
}
