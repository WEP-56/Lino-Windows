using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Wpf;
using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

namespace Lino.Windows;

public partial class MainWindow
{
    private bool managedWindowClosed;
    private CancellationTokenSource? managedLifetime;
    private Task<ManagedTemporaryProxySession>? managedStartup;
    internal Task ManagedTemporaryRetirement { get; private set; }=Task.CompletedTask;
    internal int? ManagedTemporaryPortForFixture => managedStartup is { IsCompletedSuccessfully:true } startup
        ? startup.Result.HeldPortForFixture : null;

    // Staged off: no menu/shortcut calls this until native integration passes.
    internal async Task<MainWindow?> OpenManagedTemporarySpaceAsync(ManagedTemporarySpaceDialog.Selection selection,
        CancellationToken cancellationToken)
    {
        VerifyAccess();
        using var credentials=selection.Credentials;
        using var protocol=selection.Protocol;
        bool IsLive(SavedProxyProfile profile)=>settings.SavedProxies.Count(p=>p.Id==profile.Id)==1 &&
            settings.SavedProxies.Contains(profile);
        var secondHop=selection.SecondHop;
        bool ProtectedNodeIsLive()
        {
            if(protocol?.SavedNodeOrigin!=selection.SavedNode) return false;
            if(selection.SavedNode is not {} selected) return true;
            var nodes=store.LoadManagedProxyNodes().Nodes;
            return nodes.Count(node=>node.Id==selected.Id)==1 && nodes.Contains(selected);
        }
        bool SelectionIsLive()=>protocol is not null
            ? selection.Profile==protocol.Profile && secondHop is null && selection.Preset is null && credentials is null &&
                ProtectedNodeIsLive()
            : selection.SavedNode is null && IsLive(selection.Profile) && (secondHop is null || IsLive(secondHop)) &&
            (selection.Preset is null || (credentials is null &&
                ManagedTemporarySpaceDialog.SelectPreset(selection.Preset,selection.ArchivePath,settings.SavedProxies,
                    settings.SavedHttpChains ?? []) is { } resolved && resolved.Profile==selection.Profile && resolved.SecondHop==secondHop));
        if (ExcludesPublicIntegrations || !ready || !SelectionIsLive() || cancellationToken.IsCancellationRequested) return null;
        credentials?.RequireFor(selection.Profile);
        protocol?.RequireFor(selection.Profile);
        if(secondHop is not null)
        {
            if(credentials is not null) throw new FormatException("Two-hop launch does not accept upstream credentials.");
            ManagedSingBoxConfig.RequireHttpChain(selection.Profile,secondHop);
        }
        var window=new MainWindow(new BrowserSettings{ Theme=settings.Theme, Language=settings.Language },null,null,
            temporarySpace:true,managedTemporary:true);
        var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.managedLifetime=lifetime;
        var token=lifetime.Token;
        window.ShellGrid.IsEnabled=false;
        var anchor=new WebView2
        {
            Focusable=false, IsHitTestVisible=false, Width=1, Height=1,
            HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Top
        };
        bool anchorTransferred=false;
        try
        {
            Panel.SetZIndex(anchor,-1);
            window.ShellGrid.Children.Add(anchor);
            window.Show();
            await TabSurface.WaitUntilLoadedAsync(anchor,token);
            token.ThrowIfCancellationRequested();
            if (!ready || !SelectionIsLive()) throw new InvalidOperationException("The selected saved route changed.");
            string folder=ManagedTemporaryProxySession.FreshTemporaryFolder();
            anchorTransferred=true;
            window.managedStartup=ManagedTemporaryProxySession.StartAsync(anchor,folder,selection.ArchivePath,selection.Profile,token,
                credentials:credentials,secondHop:secondHop,protocol:protocol);
            var scope=await window.managedStartup;
            token.ThrowIfCancellationRequested();
            if (!ready || !SelectionIsLive()) throw new InvalidOperationException("The selected saved route changed.");
            window.Surface.InstallManagedTemporarySession(scope);
            window.ShellGrid.IsEnabled=true;
            window.CompleteWindowStartup();
            return window;
        }
        catch
        {
            try { if (!anchorTransferred) anchor.Dispose(); }
            finally
            {
                try { if (!window.managedWindowClosed) window.Close(); }
                finally { await window.ManagedTemporaryRetirement; }
            }
            throw;
        }
    }

    private async Task RetireManagedTemporaryWindowAsync()
    {
        try
        {
            if(managedPersistentRuntimeRetirement is { } retirement)
            {
                await retirement;
                return;
            }
            if (managedStartup is { } startup)
            {
                ManagedTemporaryProxySession scope;
                try { scope=await startup; }
                catch { return; } // StartAsync owns and reports failed-start cleanup.
                scope.StopAdmission();
                await scope.DisposeAsync();
            }
        }
        finally { managedLifetime?.Dispose(); }
    }

    // Opt-in after the native isolated-window and backend authentication checks.
    private static readonly bool ManagedTemporaryMenuEnabled = true;
    private static bool managedTemporaryLaunchPending;
    private bool CanOfferManagedTemporarySpace => ManagedTemporaryMenuEnabled && ready && !ExcludesPublicIntegrations &&
        OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
            System.Runtime.InteropServices.Architecture.X64;

    private async void NewManagedTemporarySpace()
    {
        if (!CanOfferManagedTemporarySpace || managedTemporaryLaunchPending) return;
        managedTemporaryLaunchPending=true;
        using var ownerClosed=new CancellationTokenSource();
        void OnOwnerClosed(object? sender, EventArgs args) => ownerClosed.Cancel();
        Closed+=OnOwnerClosed;
        try
        {
            var selection=ManagedTemporarySpaceDialog.Choose(this,settings.SavedProxies,settings.SavedHttpChains ?? [],store.LoadManagedProxyNodes().Nodes);
            using var credentials=selection?.Credentials; // Also clean up if the owner closed in the dialog.
            using var protocol=selection?.Protocol;
            if (selection is null || ownerClosed.IsCancellationRequested) return;
            if (await OpenManagedTemporarySpaceAsync(selection,ownerClosed.Token) is null)
                ReportFailure();
        }
        catch (Exception)
        {
            ReportFailure();
        }
        finally
        {
            Closed-=OnOwnerClosed;
            managedTemporaryLaunchPending=false;
        }

        void ReportFailure()
        {
            if (ownerClosed.IsCancellationRequested || !ready || Dispatcher.HasShutdownStarted) return;
            MessageBox.Show(this,L(
                "The managed Temporary Space could not open. Check the selected proxy and official sing-box 1.14.7 Windows x64 ZIP, then try again. Lino did not fall back to a direct connection.",
                "无法打开托管临时空间。请检查所选代理和官方 sing-box 1.14.7 Windows x64 ZIP 后重试。Lino 没有改用直连。"),
                L("Managed Temporary Space","托管临时空间"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    private void NewTemporarySpace()
    {
        if (ExcludesPublicIntegrations) return;
        // Keep the selected Space's network/privacy choices, not its profile,
        // tabs, library or passwords. The fresh browser window never joins the
        // shared persistent Space catalog.
        var window = new MainWindow(settings, Space.Preferences, null, temporarySpace: true);
        window.Show();
    }

    private void DuplicateSpace(SpaceState source)
    {
        if (ExcludesPublicIntegrations || !session.Spaces.Contains(source)) return;

        SpaceState copy;
        try
        {
            copy = store.DuplicateSpace(session, source.Id, L($"{source.Name} Copy", $"{source.Name} 副本"));
        }
        catch (BrowserStateConflictException)
        {
            profile.ReportConflict();
            return;
        }
        catch (SqliteException)
        {
            MessageBox.Show(this, L("Could not save the Space copy. The original is unchanged.",
                "无法保存空间副本。原空间未受影响。"), "Lino", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ProfileChanged();
        SwitchSpace(copy);
    }
}
