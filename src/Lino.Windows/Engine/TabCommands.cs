using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    public void Navigate(string url)
    {
        if (selected is { } page) Navigate(page,url);
    }

    void Navigate(Page page, string url)
    {
        // WebView2 may start an HTTP request before NavigationStarting
        // cancellation takes effect. Reject app navigation before native entry.
        if (IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
        if (!IsWebAddress(url) && !CanNavigateOptions(page, url))
        {
            page.Error = "Only HTTP and HTTPS addresses can be opened here.";
            Emit(page);
            return;
        }
        if (page.Core is { } core) core.Navigate(url);
        else page.PendingUrl = url;
    }

    internal bool HasReadyDocument(string spaceId,string tabId,string url) =>
        pages.GetValueOrDefault(tabId) is { Core: not null, Loading: false, Error: null, PrivateMode: false } page &&
        page.SpaceId == spaceId && page.Url == url;

    public void Back()
    {
        if (selected is { Core: { CanGoBack: true } core } page && IsSpaceRendererBlocked?.Invoke(page.SpaceId)!=true)
            core.GoBack();
    }
    public void Forward()
    {
        if (selected is { Core: { CanGoForward: true } core } page && IsSpaceRendererBlocked?.Invoke(page.SpaceId)!=true)
            core.GoForward();
    }
    public void Stop() => selected?.Core?.Stop();
    public void Reload()
    {
        if (selected is not { } p || IsSpaceRendererBlocked?.Invoke(p.SpaceId)==true) return;
        if (!p.NativeInvalid) { p.Core?.Reload(); return; }
        var address = p.PendingUrl ?? p.Url;
        CloseTab(p.TabId);
        _ = ShowAsync(p.SpaceId,p.TabId,address);
    }

    public void SetZoom(double factor)
    {
        if (selected is { } p && double.IsFinite(factor)) p.View.ZoomFactor = Math.Clamp(factor,0.25,5);
    }
    public void SetMuted(bool mute) { if (selected?.Core is { } core) core.IsMuted = mute; }
    public void SetMuted(string tabId,bool mute) { if (pages.GetValueOrDefault(tabId)?.Core is { } core) core.IsMuted = mute; }
    public void Print() => selected?.Core?.ShowPrintUI();
    public Task ClearSiteDataAsync()
    {
        if (selected?.Core is not { } core)
            throw new InvalidOperationException("Select a loaded page in this Space first.");
        return core.Profile.ClearBrowsingDataAsync();
    }

    public Task ClearSpaceDataAsync(string spaceId, bool cookies, bool cache)
    {
        var kinds = (cookies ? CoreWebView2BrowsingDataKinds.Cookies : 0)
            | (cache ? CoreWebView2BrowsingDataKinds.DiskCache : 0);
        return kinds == 0 ? Task.CompletedTask : ClearSpaceDataAsync(spaceId,kinds);
    }

    internal Task ClearSpaceDataAsync(string spaceId, CoreWebView2BrowsingDataKinds kind) =>
        NormalSpaceProfile(spaceId).ClearBrowsingDataAsync(kind);

    public Task<int> ResetSpaceMediaPermissionsAsync(string spaceId)
    {
        var profile = NormalSpaceProfile(spaceId);
        return ResetAsync();

        async Task<int> ResetAsync()
        {
            int reset = 0;
            foreach (var setting in await profile.GetNonDefaultPermissionSettingsAsync())
            {
                if (setting.PermissionKind is not (CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone))
                    continue;
                await profile.SetPermissionStateAsync(setting.PermissionKind,setting.PermissionOrigin,
                    CoreWebView2PermissionState.Default);
                reset++;
            }
            return reset;
        }
    }

    private CoreWebView2Profile NormalSpaceProfile(string spaceId) =>
        pages.Values.Where(p => !p.PrivateMode && p.SpaceId == spaceId)
            .Select(p => p.Core?.Profile).FirstOrDefault(profile => profile is { IsInPrivateModeEnabled: false })
        ?? throw new InvalidOperationException("Open a page in the requested Space first.");

    async void Popup(Page opener, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (opener.Closed || !e.IsUserInitiated || !IsWebAddress(e.Uri)) return;
        if (CreatePopupTabAsync == null)
        {
            if (e.Uri != "about:blank")
            {
                var url = e.Uri;
                _ = Dispatcher.BeginInvoke(new Action(() => { if (!opener.Closed) NewTabRequested?.Invoke(opener.SpaceId,url); }));
            }
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            // Leave the WebView callback before creating another HWND/controller.
            await System.Windows.Threading.Dispatcher.Yield();
            var id = await CreatePopupTabAsync(opener.SpaceId);
            if (id == null || id == opener.TabId || opener.Closed || !pages.TryGetValue(id, out var target) ||
                target.SpaceId != opener.SpaceId || target.PrivateMode != opener.PrivateMode) return;
            if (target.Initialization != null) await target.Initialization;
            if (opener.Closed || target.Core == null || target.Navigation != 0) return;
            e.NewWindow = target.Core;
            target.IsPopup = true;
            ApplyResourceFilter(target,target.Core);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // A closed tab or a cancelled allocation must not launch an external browser.
        }
        finally
        {
            // WebView2 may already have exited while the fresh tab was initializing.
            try { deferral.Dispose(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
    }

}
