using System.Windows;
using Lino.Windows.Extensions;
using Lino.Windows.Visual;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal FrameworkElement? ExtensionAnchor { get; set; }
    internal Action<string>? OpenExtensionTab { get; set; }

    private InstalledControlledExtension? OptionsPackageForSpace(string spaceId,string? url)
    {
        if(disposed || managedOnly || IsEphemeralSpace?.Invoke(spaceId)==true ||
            IsSpaceRendererBlocked?.Invoke(spaceId)==true ||
            url is null || !url.StartsWith("chrome-extension://",StringComparison.Ordinal) ||
            ControlledExtensions is not { } store)return null;
        try
        {
            foreach(var id in ExtensionPackageIdsForSpace(spaceId))
                if(store.GetInstalledExtension(id) is { } package && ControlledExtensionPages.IsOptions(url,package))
                    return package;
        }
        catch(Exception e) when(e is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException or
            ArgumentException or System.Text.Json.JsonException or System.Security.SecurityException)
        { /* A corrupt package cannot authorize a chrome-extension navigation. */ }
        return null;
    }

    internal bool CanOpenExtensionOptions(string spaceId,string url) =>
        OptionsPackageForSpace(spaceId,url)!=null;

    private bool CanNavigateOptions(Page page,string url) =>
        page.OptionsPackageId is { } id && !page.PrivateMode && !managedOnly && !page.Closed &&
        OptionsPackageForSpace(page.SpaceId,url) is { } package && package.PackageId==id &&
        page.ControlledExtensionIds.GetValueOrDefault(id)==package.ExpectedExtensionId;

    internal (ulong Navigation, string? Url) ExtensionTarget => (selected?.Navigation ?? 0, selected?.Url);

    internal bool HasExtensionAction(string spaceId, string tabId) =>
        CanActivateExtension(spaceId, tabId, ControlledExtensionStore.PackageId,ControlledExtensionStore.NativeId);

    // One explicit extension activation at a time across windows. No
    // context-menu callback remains installed after this request completes.
    static readonly SemaphoreSlim controlledActionGate = new(1, 1);
    internal Action<string>? ControlledExtensionDiagnostic { get; set; }
    private void ExtensionStage(string stage) => ControlledExtensionDiagnostic?.Invoke(stage);

    internal bool CanOpenControlledExtension(string spaceId, string tabId, InstalledControlledExtension package) =>
        package.UsesActionReceipt && package.PopupPath.Length>0 && CanActivateExtension(spaceId, tabId,package.PackageId,package.ExpectedExtensionId);

    private bool CanActivateExtension(string spaceId, string tabId, string packageId,string extensionId)
    {
        VerifyAccess();
        return !disposed && !managedOnly && selected is { } page &&
            page.SpaceId == spaceId && page.TabId == tabId && !page.PrivateMode &&
            IsEphemeralSpace?.Invoke(spaceId) != true &&
            ExtensionPackageIdsForSpace(spaceId).Contains(packageId,StringComparer.Ordinal) &&
            IsSpaceRendererBlocked?.Invoke(spaceId) != true &&
            page.ControlledExtensionIds.GetValueOrDefault(packageId)==extensionId &&
            !page.Loading && page.Error is null && page.Navigation != 0 &&
            page.View.IsVisible && !PerformancePaused(page) &&
            page.Core is { IsSuspended: false } core &&
            Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
    }

    internal async Task<bool> RunControlledActionAsync(Window owner, string spaceId, string tabId,
        InstalledControlledExtension package, string? command)
    {
        VerifyAccess();
        if (command != null && !package.Commands.Values.Contains(command)) return false;
        if (!owner.IsActive) { ExtensionStage("action.owner-inactive"); return false; }
        if (!CanOpenControlledExtension(spaceId, tabId, package)) { ExtensionStage("action.target-ineligible"); return false; }
        if (!controlledActionGate.Wait(0)) { ExtensionStage("action.already-busy"); return false; }
        try
        {
            var page = selected!;
            var core = page.Core!;
            string source = core.Source;
            ulong navigation = page.Navigation;
            bool Current()
            {
                try
                {
                    return owner.IsLoaded && owner.WindowState != WindowState.Minimized &&
                        ReferenceEquals(selected,page) && ReferenceEquals(page.Core,core) &&
                        page.Navigation == navigation && core.Source == source &&
                        CanOpenControlledExtension(spaceId,tabId,package);
                }
                catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException)
                { return false; }
            }
            bool CurrentForeground() => owner.IsActive && Current();
            ExtensionStage("action.target-admitted");
            string marker = ControlledExtensionShim.Marker(package.AdaptedFolder);
            var installed = await core.Profile.GetBrowserExtensionsAsync().WaitAsync(TimeSpan.FromSeconds(3), page.Lifetime.Token);
            if (!CurrentForeground() || installed.Count(e => e.Id == package.ExpectedExtensionId && e.IsEnabled) != 1) { ExtensionStage("action.native-install-or-target-invalid"); return false; }
            ExtensionStage("action.native-install-verified");
            var hit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool armed = false;
            void OnMenu(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
            {
                if (!armed || !ReferenceEquals(sender,core)) return;
                armed = false;
                ExtensionStage("action.context-menu-received");
                // Cancel only this bounded, native action request; ordinary
                // subsequent webpage context menus remain untouched.
                args.Handled = true;
                if (!CurrentForeground()) { ExtensionStage("action.context-target-invalid"); hit.TrySetResult(false); return; }
                var match = FindControlledMenuItems(args.MenuItems, marker).ToArray();
                if (match.Length != 1) { ExtensionStage(match.Length==0?"action.marker-missing":"action.marker-ambiguous"); hit.TrySetResult(false); return; }
                args.SelectedCommandId = match[0].CommandId;
                ExtensionStage("action.native-command-selected");
                hit.TrySetResult(true);
            }
            core.ContextMenuRequested += OnMenu;
            long after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            try
            {
                if (!CurrentForeground()) return false;
                armed = true;
                ExtensionStage("action.native-input-started");
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    """{"type":"mousePressed","button":"right","buttons":2,"x":4,"y":4,"clickCount":1}""")
                    .WaitAsync(TimeSpan.FromSeconds(2),page.Lifetime.Token);
                if (!CurrentForeground()) return false;
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    """{"type":"mouseReleased","button":"right","buttons":0,"x":4,"y":4,"clickCount":1}""")
                    .WaitAsync(TimeSpan.FromSeconds(2),page.Lifetime.Token);
                if (!await hit.Task.WaitAsync(TimeSpan.FromSeconds(2),page.Lifetime.Token) || !CurrentForeground()) return false;
            }
            finally
            {
                armed = false;
                core.ContextMenuRequested -= OnMenu;
            }
            if (!CurrentForeground()) return false;
            return await ExtensionPopupHost.ShowVerifiedAsync(owner, host, ExtensionAnchor, page.View, core, package,
                marker, source, after, CurrentForeground, page.Lifetime.Token, ExtensionStage, command,
                url => { if (CurrentForeground()) OpenExtensionTab?.Invoke(url); });
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or OperationCanceledException or
            System.Runtime.InteropServices.COMException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            ExtensionStage("action.failed." + e.GetType().Name);
            return false;
        }
        finally { controlledActionGate.Release(); }
    }

    private static IEnumerable<CoreWebView2ContextMenuItem> FindControlledMenuItems(
        IEnumerable<CoreWebView2ContextMenuItem> items, string marker)
    {
        foreach (var item in items)
        {
            if (!item.IsEnabled) continue;
            if (item.Kind == CoreWebView2ContextMenuItemKind.Command && item.Name == "extension" && item.Label == marker)
                yield return item;
            if (item.Kind == CoreWebView2ContextMenuItemKind.Submenu)
                foreach (var child in FindControlledMenuItems(item.Children,marker)) yield return child;
        }
    }
}
