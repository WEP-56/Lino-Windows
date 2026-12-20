using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows;

public partial class MainWindow
{
    // No menu or public activation calls this staged entry.
    private static readonly bool ManagedPersistentBrowserEnabled=false;
    private Guid? managedPersistentSpaceId;
    private bool managedPersistentControlsReady;
    private bool EffectiveSidebar => managedPersistentControlsReady || settings.ShowSidebar;
    private bool EffectiveToolbar => managedPersistentControlsReady || settings.ShowToolbar;
    private ManagedTemporaryProxySession? managedPersistentScope;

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
        return StartHeldManagedSpaceCoreAsync(spaceId,archivePath,cancellationToken);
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
        ManagedWebViewProfileTarget? fixture=null, Action? assertNoUpstream=null)
    {
        var application=Application.Current;
        if (application is null || cancellationToken.IsCancellationRequested || !ready || privateMode ||
            HasManagedPersistentLatch || !settings.OnboardingComplete || Space.Id!=spaceId || Active is not { } startupTab ||
            application.Windows.OfType<MainWindow>().Any(window=>window!=this) ||
            application.Windows.OfType<Window>().Any(window=>window!=this && window.IsVisible) ||
            profile.HasRequestedSpaceEnvironment(spaceId) || profile.HasPendingNativeSpaceWork(spaceId) ||
            !profile.IsCurrentForManagedStartup ||
            store.ReadManagedStartupRoute(session,settings,spaceId) is not { } route) return false;
        if (fixture is not null && new Uri(route.Endpoint) is not { Scheme:"http",Host:"127.0.0.1" }) return false;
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
                ? ManagedTemporaryProxySession.StartReservedPersistentAsync(anchor,spaceId,archivePath,token)
                : ManagedTemporaryProxySession.StartPersistentFixtureAsync(anchor,fixture,archivePath,route,token,assertNoUpstream!);
            scope=await managedStartup;
            token.ThrowIfCancellationRequested();
            if (managedWindowClosed || Space.Id!=spaceId || route!=store.ReadManagedStartupRoute(session,settings,spaceId) ||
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
            return true;
        }
        catch
        {
            managedPersistentControlsReady=false;
            RailPane.IsEnabled=false;
            ToolbarDock.IsEnabled=false;
            Surface.StopManagedAdmission();
            managedPersistentScope=null;
            profile.Windows.ReleaseHeldSpace(cursor);
            try
            {
                try
                {
                    foreach(var id in rendererSpaces.Where(pair=>pair.Value==spaceId).Select(pair=>pair.Key).ToArray())
                        ReleaseRenderer(id);
                }
                finally
                {
                    if (scope is not null) await scope.DisposeAsync();
                    else if (!transferred) anchor.Dispose();
                }
            }
            finally
            {
                if (!managedWindowClosed)
                {
                    ShellGrid.Children.Remove(anchor);
                    ShellGrid.IsEnabled=true;
                    await ShowActive(); // Only the held/recovery screen is possible.
                }
            }
            throw;
        }
    }
}
