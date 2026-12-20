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
    private ManagedTemporaryProxySession? managedPersistentScope;

    internal bool HasManagedPersistentLatch=>managedPersistentSpaceId!=null;
    internal bool ExcludesPublicIntegrations=>privateMode || HasManagedPersistentLatch;

    private bool CanUseManagedPersistentSpace(Guid spaceId) =>
        managedPersistentSpaceId==spaceId && managedPersistentScope is { } scope &&
        profile.Windows.OwnsHeldSpace(cursor,spaceId) && scope.CanNavigate();

    private bool CanWriteWindowSpace(Guid spaceId) =>
        HasManagedPersistentLatch ? CanUseManagedPersistentSpace(spaceId) : privateMode || !profile.IsManagedSpaceReserved(spaceId);

    internal async Task<bool> StartHeldManagedSpaceAsync(Guid spaceId,string archivePath,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (!ManagedPersistentBrowserEnabled || cancellationToken.IsCancellationRequested || !ready || privateMode ||
            HasManagedPersistentLatch || !settings.OnboardingComplete || Space.Id!=spaceId || Active is null ||
            Application.Current is not App app || !ReferenceEquals(app.Profile,profile) ||
            app.Windows.OfType<MainWindow>().Any(window=>window!=this) ||
            app.Windows.OfType<Window>().Any(window=>window!=this && window.IsVisible) ||
            profile.HasRequestedSpaceEnvironment(spaceId) || profile.HasPendingNativeSpaceWork(spaceId) ||
            !profile.IsCurrentForManagedStartup ||
            store.ReadManagedStartupRoute(session,settings,spaceId) is null ||
            !Surface.TryLatchManagedPersistentSpace(spaceId)) return false;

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
            managedStartup=ManagedTemporaryProxySession.StartReservedPersistentAsync(anchor,spaceId,archivePath,token);
            scope=await managedStartup;
            token.ThrowIfCancellationRequested();
            if (managedWindowClosed || Space.Id!=spaceId || !scope.OwnsReservedPersistentSpace(spaceId) ||
                !profile.Windows.TryOwnHeldSpace(cursor,spaceId))
                throw new InvalidOperationException("The exact held Space is no longer available.");
            Surface.InstallManagedPersistentSession(scope,spaceId);
            managedPersistentScope=scope;
            ShellGrid.IsEnabled=true;
            profile.Windows.Focus(cursor);
            await ShowActive();
            return true;
        }
        catch
        {
            Surface.StopManagedAdmission();
            managedPersistentScope=null;
            profile.Windows.ReleaseHeldSpace(cursor);
            try
            {
                if (scope is not null) await scope.DisposeAsync();
                else if (!transferred) anchor.Dispose();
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
