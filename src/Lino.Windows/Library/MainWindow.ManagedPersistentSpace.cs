using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows;

public partial class MainWindow
{
    // Explicit opt-in for the held, canonical normal Space only.
    private static readonly bool ManagedPersistentBrowserEnabled=true;
    // Explicit opt-in for a frozen, named HTTP pair; independent of the single-route gate.
    private static readonly bool ManagedPersistentHttpChainEnabled=true;
    private static readonly bool ManagedPersistentAdvancedEnabled=true;
    private static readonly bool ManagedPersistentMixedEnabled=false;
    private Guid? managedPersistentSpaceId;
    private bool managedPersistentControlsReady;
    private bool EffectiveSidebar => managedPersistentControlsReady || settings.ShowSidebar;
    private bool EffectiveToolbar => managedPersistentControlsReady || settings.ShowToolbar;
    private ManagedTemporaryProxySession? managedPersistentScope;
    private Task? managedPersistentRuntimeRetirement;
    private bool managedPersistentRetirementUncertain;

    internal bool HasManagedPersistentLatch=>managedPersistentSpaceId!=null;
    internal bool ExcludesPublicIntegrations=>privateMode || HasManagedPersistentLatch;

    private bool CanUseManagedPersistentSpace(Guid spaceId) =>
        managedPersistentSpaceId==spaceId && managedPersistentScope is { } scope &&
        profile.Windows.OwnsHeldSpace(cursor,spaceId) && scope.CanNavigate();

    private bool CanWriteWindowSpace(Guid spaceId) =>
        HasManagedPersistentLatch ? CanUseManagedPersistentSpace(spaceId) : privateMode || !profile.IsManagedSpaceReserved(spaceId);

    internal Task<bool> StartHeldManagedSpaceAsync(Guid spaceId,string archivePath,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (!ManagedPersistentBrowserEnabled || Application.Current is not App app ||
            !ReferenceEquals(app.Profile,profile) || profile.ManagedStartupFixture!=null)
            return Task.FromResult(false);
        return StartHeldManagedSpaceCoreAsync(spaceId,archivePath,cancellationToken,allowChain:ManagedPersistentHttpChainEnabled,allowAdvanced:ManagedPersistentAdvancedEnabled,allowMixed:ManagedPersistentMixedEnabled);
    }

    // Native fixture only: the exact typed allocation binds both this
    // synthetic SQLite profile and its generated ordinary Space UDF.
    internal Task<bool> StartHeldManagedSpaceFixtureAsync(ManagedWebViewProfileTarget fixture,string archivePath,
        CancellationToken cancellationToken, Action assertNoUpstream)
    {
        VerifyAccess();
        if (!ReferenceEquals(profile.ManagedStartupFixture,fixture) ||
            !string.Equals(Surface.ProfileRoot,fixture.FixtureProfileRoot,StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(false);
        return StartHeldManagedSpaceCoreAsync(fixture.FixtureSpaceId,archivePath,cancellationToken,fixture,assertNoUpstream);
    }

    private async Task<bool> StartHeldManagedSpaceCoreAsync(Guid spaceId,string archivePath,CancellationToken cancellationToken,
        ManagedWebViewProfileTarget? fixture=null, Action? assertNoUpstream=null, bool allowChain=false,bool allowAdvanced=false,bool allowMixed=false)
    {
        var application=Application.Current;
        if ((allowChain || allowAdvanced || allowMixed) && (fixture!=null || application is not App app || profile.ManagedStartupFixture!=null ||
            !ReferenceEquals(app.Profile,profile))) return false;
        if (application is null || cancellationToken.IsCancellationRequested || !ready || privateMode ||
            HasManagedPersistentLatch || !settings.OnboardingComplete || Space.Id!=spaceId || Active is not { } startupTab ||
            application.Windows.OfType<MainWindow>().Any(window=>window!=this) ||
            application.Windows.OfType<Window>().Any(window=>window!=this && window.IsVisible) ||
            profile.HasRequestedSpaceEnvironment(spaceId) || profile.HasPendingNativeSpaceWork(spaceId) ||
            !profile.IsCurrentForManagedStartup ||
            store.ReadManagedStartupRoutePlan(session,settings,spaceId,allowChain,allowAdvanced,allowMixed) is not { } route) return false;
        if (fixture is not null && new Uri(route.First.Endpoint) is not { Scheme:"http",Host:"127.0.0.1" }) return false;
        if (!Surface.TryLatchManagedPersistentSpace(spaceId)) return false;

        // This window never returns to ordinary browsing, even on failure.
        managedPersistentSpaceId=spaceId;
        if (profile.LastFocused==this) profile.LastFocused=null;
        CloseLauncher();
        CloseFind();
        EndAddressEdit();
        CloseFloatingRail();
        CloseFloatingAddress();
        Surface.Visibility=Visibility.Collapsed;
        ShellGrid.IsEnabled=false;
        RailPane.IsEnabled=false;
        ToolbarDock.IsEnabled=false;
        var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        managedLifetime=lifetime;
        var token=lifetime.Token;
        var anchor=new WebView2 { Width=1,Height=1,Focusable=false,IsHitTestVisible=false,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top };
        bool transferred=false;
        ManagedTemporaryProxySession? scope=null;
        try
        {
            Panel.SetZIndex(anchor,-1);
            ShellGrid.Children.Add(anchor);
            await TabSurface.WaitUntilLoadedAsync(anchor,token);
            token.ThrowIfCancellationRequested();
            transferred=true;
            managedStartup=fixture is null
                ? ManagedTemporaryProxySession.StartReservedPersistentAsync(anchor,spaceId,archivePath,token,allowChain,allowAdvanced,allowMixed)
                : ManagedTemporaryProxySession.StartPersistentFixtureAsync(anchor,fixture,archivePath,route.First,token,assertNoUpstream!);
            scope=await managedStartup;
            token.ThrowIfCancellationRequested();
            if (managedWindowClosed || Space.Id!=spaceId || route!=store.ReadManagedStartupRoutePlan(session,settings,spaceId,allowChain,allowAdvanced,allowMixed) ||
                (fixture is null ? !scope.OwnsReservedPersistentSpace(spaceId) : !scope.OwnsPersistentFixtureTarget(fixture)) ||
                !profile.Windows.TryOwnHeldSpace(cursor,spaceId))
                throw new InvalidOperationException("The exact held Space is no longer available.");
            Surface.InstallManagedPersistentSession(scope,spaceId,fixture);
            managedPersistentScope=scope;
            ShellGrid.IsEnabled=true;
            profile.Windows.Focus(cursor);
            await ShowActive();
            token.ThrowIfCancellationRequested();
            if (managedWindowClosed || Space.Id!=spaceId || Active!=startupTab ||
                !Surface.HasAttachedManagedPersistentTab(spaceId,startupTab.Id,scope))
                throw new InvalidOperationException("The exact managed Space tab could not attach. Ordinary browsing remains blocked.");
            // Restore only this owned window's controls, not saved preferences.
            managedPersistentControlsReady=true;
            RailPane.IsEnabled=true;
            ToolbarDock.IsEnabled=true;
            ClampRail();
            Render();
            ObservePersistentAdmissionStop(spaceId,scope,anchor);
            return true;
        }
        catch(Exception startupError)
        {
            managedPersistentControlsReady=false;
            RailPane.IsEnabled=false;
            ToolbarDock.IsEnabled=false;
            Surface.StopManagedAdmission();
            bool retired=transferred && scope is null && startupError is not ManagedWebViewRetirementUncertainException;
            try
            {
                try
                {
                    foreach(var id in rendererSpaces.Where(pair=>pair.Value==spaceId).Select(pair=>pair.Key).ToArray())
                        ReleaseRenderer(id);
                }
                finally
                {
                    if (scope is not null) { await scope.DisposeAsync(); retired=true; }
                    else if (!transferred) { anchor.Dispose(); retired=true; }
                }
            }
            finally
            {
                if(!retired)managedPersistentRetirementUncertain=true;
                if (retired)
                {
                    managedPersistentScope=null;
                    profile.Windows.ReleaseHeldSpace(cursor);
                }
                if (!managedWindowClosed)
                {
                    if(retired)ShellGrid.Children.Remove(anchor);
                    ShellGrid.IsEnabled=true;
                    await ShowActive(); // Only the held/recovery screen is possible.
                    if(!retired) ShowPersistentStopStatus(retired:false,retiring:false);
                }
            }
            throw;
        }
    }

    private void ObservePersistentAdmissionStop(Guid spaceId,ManagedTemporaryProxySession scope,WebView2 anchor)
    {
        void Stopped()
        {
            scope.AdmissionStopped-=Stopped;
            if(managedWindowClosed || managedPersistentSpaceId!=spaceId ||
                !ReferenceEquals(managedPersistentScope,scope) || managedPersistentRuntimeRetirement!=null) return;
            managedPersistentRuntimeRetirement=RetireStoppedPersistentSpaceAsync(spaceId,scope,anchor);
        }
        scope.AdmissionStopped+=Stopped;
        if(scope.IsAdmissionStopped) _=Dispatcher.InvokeAsync(Stopped);
    }

    private async Task RetireStoppedPersistentSpaceAsync(Guid spaceId,ManagedTemporaryProxySession scope,WebView2 anchor)
    {
        managedPersistentControlsReady=false;
        RailPane.IsEnabled=false;
        ToolbarDock.IsEnabled=false;
        CloseLauncher();
        CloseFloatingRail();
        Surface.StopManagedAdmission();
        await ShowActive(); // Scope is already irreversibly denied on the engine callback.
        ShowPersistentStopStatus(retired:false,retiring:true);
        bool retired=false;
        try
        {
            try
            {
                foreach(var id in rendererSpaces.Where(pair=>pair.Value==spaceId).Select(pair=>pair.Key).ToArray())
                    ReleaseRenderer(id);
            }
            finally
            {
                await scope.DisposeAsync();
                retired=true;
            }
        }
        catch(Exception error)
        {
            // Do not clear an unconfirmed owner or offer recovery that would
            // reactivate an ordinary renderer in this process.
            System.Diagnostics.Trace.TraceWarning("Managed Space runtime retirement: {0}",error.GetType().Name);
        }

        if(!retired)managedPersistentRetirementUncertain=true;
        if(retired)
        {
            managedPersistentScope=null;
            profile.Windows.ReleaseHeldSpace(cursor);
        }
        if(managedWindowClosed) return;
        if(retired)ShellGrid.Children.Remove(anchor);
        ClampRail();
        await ShowActive();
        ShowPersistentStopStatus(retired,retiring:false);
    }

    private void ShowPersistentStopStatus(bool retired,bool retiring)
    {
        RetryButton.Visibility=Visibility.Collapsed;
        if(!retired)ManagedSpaceRecovery.Visibility=Visibility.Collapsed;
        ErrorText.Text=retiring
            ? L("The managed proxy stopped. Closing its browser securely; ordinary browsing remains blocked.",
                "托管代理已停止。正在关闭其浏览器，普通浏览仍被阻止。")
            : retired
                ? L("The managed proxy stopped. Your tabs are preserved. Restart to start it again, or choose a saved fixed route below and quit.",
                    "托管代理已停止，标签页已保留。请重启后再次启动托管代理，也可在下方选择已保存的固定代理并退出。")
                : L("The managed proxy stopped, but its browser could not be confirmed closed. Restart Lino before recovery. Ordinary browsing remains blocked.",
                    "托管代理已停止，但无法确认其浏览器已关闭。请先重启 Lino 再恢复，普通浏览仍被阻止。");
    }
}
