using System.Windows;
using System.Runtime.CompilerServices;
using Lino.Windows.Extensions;
using Lino.Windows.Visual;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal FrameworkElement? ExtensionAnchor { get; set; }
    internal Action<string>? OpenExtensionTab { get; set; }
    internal System.Windows.Controls.Grid? ExtensionSidePanelContainer {get;set;}
    internal Action? CloseExtensionPanel {get;set;}
    private Action? closeExtensionPresentation;
    private CancellationTokenSource? presentationCancellation;
    private string? presentationSpace;
    private sealed record NativeOwnedRoute(string SpaceId,string PackageId,string Url,string Address,DateTimeOffset Expires);
    private sealed record OwnedExtensionDocument(string PackageId,string Address);
    private NativeOwnedRoute? pendingOwnedRoute;
    private readonly ConditionalWeakTable<Page,OwnedExtensionDocument> ownedExtensionDocuments=new();

    internal void CloseExtensionPresentation(string spaceId)
    {
        VerifyAccess();
        if(presentationSpace!=spaceId)return;
        presentationCancellation?.Cancel();
        closeExtensionPresentation?.Invoke();
    }
    internal static Task<bool> WaitExtensionActionGateAsync(CancellationToken token)=>
        controlledActionGate.WaitAsync(TimeSpan.FromSeconds(8),token);
    internal static void ReleaseExtensionActionGate()=>controlledActionGate.Release();

    private InstalledControlledExtension? EnabledPackageForExtensionAddress(string spaceId,string? url)
    {
        if(disposed || managedOnly || IsEphemeralSpace?.Invoke(spaceId)==true ||
            IsSpaceRendererBlocked?.Invoke(spaceId)==true ||
            url is null || !url.StartsWith("chrome-extension://",StringComparison.Ordinal) ||
            ControlledExtensions is not { } store)return null;
        try
        {
            if(!Uri.TryCreate(url,UriKind.Absolute,out var uri))return null;
            string id=uri.Host==ControlledExtensionStore.NativeId?ControlledExtensionStore.PackageId:uri.Host;
            if(ExtensionPackageIdsForSpace(spaceId).Contains(id,StringComparer.Ordinal)&&
                store.GetInstalledExtension(id) is { } package&&package.ExpectedExtensionId==uri.Host)
                return package;
        }
        catch(Exception e) when(e is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException or
            ArgumentException or System.Text.Json.JsonException or System.Security.SecurityException)
        { /* A corrupt package cannot authorize a chrome-extension navigation. */ }
        return null;
    }

    private bool PendingOwnedRouteMatches(string spaceId,string? url,InstalledControlledExtension package) =>
        pendingOwnedRoute is { } route&&DateTimeOffset.UtcNow<=route.Expires&&
        route.SpaceId==spaceId&&route.PackageId==package.PackageId&&route.Url==url&&
        ControlledExtensionPages.OwnedDocumentAddress(url,package)==route.Address;

    private InstalledControlledExtension? OptionsPackageForSpace(string spaceId,string? url)
    {
        var package=EnabledPackageForExtensionAddress(spaceId,url);
        return package!=null&&(ControlledExtensionPages.IsOptions(url,package)||PendingOwnedRouteMatches(spaceId,url,package))
            ?package:null;
    }

    internal bool CanOpenExtensionOptions(string spaceId,string url) =>
        OptionsPackageForSpace(spaceId,url)!=null;

    // A verified popup's native user-initiated window request may open one
    // exact same-package HTML address. This one-use admission expires quickly
    // and is neither a general navigation permission nor persisted state.
    private bool AdmitOwnedExtensionDocument(string spaceId,string url,InstalledControlledExtension expected)
    {
        var package=EnabledPackageForExtensionAddress(spaceId,url);
        if(package==null||package.PackageId!=expected.PackageId||
            package.AdaptedSha256!=expected.AdaptedSha256||
            ControlledExtensionPages.OwnedDocumentAddress(url,package) is not { } address)return false;
        pendingOwnedRoute=new(spaceId,package.PackageId,url,address,DateTimeOffset.UtcNow.AddSeconds(15));
        return true;
    }

    private void BindExtensionDocument(Page page,string? url)
    {
        if(page.PrivateMode)return;
        if(OptionsPackageForSpace(page.SpaceId,url) is not { } package)return;
        if(ControlledExtensionPages.IsOptions(url,package)){page.OptionsPackageId=package.PackageId;return;}
        if(!PendingOwnedRouteMatches(page.SpaceId,url,package)||pendingOwnedRoute is not { } route)return;
        pendingOwnedRoute=null;
        ownedExtensionDocuments.Add(page,new(package.PackageId,route.Address));
        page.OptionsPackageId=package.PackageId;
    }

    private bool CanNavigateOptions(Page page,string url)
    {
        if(page.OptionsPackageId is not { } id||page.PrivateMode||managedOnly||page.Closed||
            EnabledPackageForExtensionAddress(page.SpaceId,url) is not { } package||package.PackageId!=id||
            page.ControlledExtensionIds.GetValueOrDefault(id)!=package.ExpectedExtensionId)return false;
        return ControlledExtensionPages.IsOptions(url,package) ||
            ownedExtensionDocuments.TryGetValue(page,out var doc)&&doc.PackageId==id&&
            ControlledExtensionPages.OwnedDocumentAddress(url,package)==doc.Address;
    }

    internal (ulong Navigation, string? Url) ExtensionTarget => (selected?.Navigation ?? 0, selected?.Url);

    internal bool HasExtensionAction(string spaceId, string tabId) =>
        CanActivateExtension(spaceId, tabId, ControlledExtensionStore.PackageId,ControlledExtensionStore.NativeId);

    // One explicit extension activation at a time across windows. No
    // context-menu callback remains installed after this request completes.
    static readonly SemaphoreSlim controlledActionGate = new(1, 1);
    internal Action<string>? ControlledExtensionDiagnostic { get; set; }
    private void ExtensionStage(string stage) => ControlledExtensionDiagnostic?.Invoke(stage);

    internal bool CanOpenControlledExtension(string spaceId, string tabId, InstalledControlledExtension package) =>
        package.UsesActionReceipt && CanActivateExtension(spaceId, tabId,package.PackageId,package.ExpectedExtensionId);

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

    internal Task<bool> RunControlledActionAsync(Window owner,string spaceId,string tabId,
        InstalledControlledExtension package,string? command)=>
        RunControlledActionCoreAsync(owner,spaceId,tabId,package,command,false);

    internal Task<bool> RunControlledSidePanelAsync(Window owner,string spaceId,string tabId,InstalledControlledExtension package)=>
        RunControlledActionCoreAsync(owner,spaceId,tabId,package,null,true);

    private async Task<bool> RunControlledActionCoreAsync(Window owner,string spaceId,string tabId,
        InstalledControlledExtension package,string? command,bool forcePanel)
    {
        VerifyAccess();
        if(command!=null&&(command==ControlledExtensionShim.ActionClickCommand||!package.Commands.Values.Contains(command)))return false;
        string requestedPath=ControlledExtensionShim.ActionViewPath(package,forcePanel);
        if(requestedPath.Length==0)return false;
        bool panel=command==null&&package.SidePanelPath is {Length:>0}&&(forcePanel||package.PopupPath.Length==0);
        if(panel&&ExtensionSidePanelContainer==null)return false;
        if(command==null&&package.HasAction&&package.PopupPath.Length==0&&package.SidePanelPath==null)
            command=ControlledExtensionShim.ActionClickCommand;
        if (!owner.IsActive) { ExtensionStage("action.owner-inactive"); return false; }
        if (!CanOpenControlledExtension(spaceId, tabId, package)) { ExtensionStage("action.target-ineligible"); return false; }
        if (!controlledActionGate.Wait(0)) { ExtensionStage("action.already-busy"); return false; }
        var page = selected!;
        using var presentation=CancellationTokenSource.CreateLinkedTokenSource(page.Lifetime.Token);
        presentationCancellation=presentation; presentationSpace=spaceId;
        var actionToken=presentation.Token;
        try
        {
            var core = page.Core!;
            string source = core.Source;
            ulong navigation = page.Navigation;
            bool Current()
            {
                try
                {
                    return !actionToken.IsCancellationRequested && owner.IsLoaded && owner.WindowState != WindowState.Minimized &&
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
            var installed = await core.Profile.GetBrowserExtensionsAsync().WaitAsync(TimeSpan.FromSeconds(3), actionToken);
            if (!CurrentForeground() || installed.Count(e => e.Id == package.ExpectedExtensionId && e.IsEnabled) != 1) { ExtensionStage("action.native-install-or-target-invalid"); return false; }
            ExtensionStage("action.native-install-verified");
            if(!extensionContextGuards.TryGetValue(page,out var guard))
            { ExtensionStage("action.context-guard-unavailable");return false; }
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
                if(!CurrentForeground())return false;
                guard.Armed=true;
                if(!await SetExtensionContextArmedAsync(core,guard,true,actionToken)||!CurrentForeground())
                { ExtensionStage("action.context-guard-not-armed");return false; }
                armed = true;
                ExtensionStage("action.native-input-started");
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    """{"type":"mousePressed","button":"right","buttons":2,"x":4,"y":4,"clickCount":1}""")
                    .WaitAsync(TimeSpan.FromSeconds(2),actionToken);
                if (!CurrentForeground()) return false;
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    """{"type":"mouseReleased","button":"right","buttons":0,"x":4,"y":4,"clickCount":1}""")
                    .WaitAsync(TimeSpan.FromSeconds(2),actionToken);
                if (!await hit.Task.WaitAsync(TimeSpan.FromSeconds(2),actionToken) || !CurrentForeground()) return false;
            }
            finally
            {
                armed = false; guard.Armed=false;
                core.ContextMenuRequested -= OnMenu;
                try
                {
                    if(ReferenceEquals(page.Core,core)&&page.Navigation==navigation&&core.Source==source)
                        await SetExtensionContextArmedAsync(core,guard,false,CancellationToken.None).WaitAsync(TimeSpan.FromMilliseconds(500));
                }
                catch(Exception ex) when(ex is InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException) { }
            }
            if (!CurrentForeground()) return false;
            var destination=panel?ExtensionSidePanelContainer!:host;
            return await ExtensionPopupHost.ShowVerifiedAsync(owner,destination,ExtensionAnchor,page.View,core,package,
                marker,source,after,CurrentForeground,actionToken,ExtensionStage,command,
                url=>
                {
                    if(!CurrentForeground()||OpenExtensionTab is not { } open)return;
                    if(ControlledExtensionPages.IsTabTarget(url,package)||AdmitOwnedExtensionDocument(spaceId,url,package))
                        open(url);
                },requestedPath,panel,close=>
                {
                    closeExtensionPresentation=close;
                    if(panel)CloseExtensionPanel=close;
                });
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or OperationCanceledException or
            System.Runtime.InteropServices.COMException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            ExtensionStage("action.failed." + e.GetType().Name);
            return false;
        }
        finally
        {
            presentationCancellation=null; presentationSpace=null; closeExtensionPresentation=null; CloseExtensionPanel=null;
            controlledActionGate.Release();
        }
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
