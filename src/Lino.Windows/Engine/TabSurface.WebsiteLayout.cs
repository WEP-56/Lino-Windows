using System.Windows;
using System.Windows.Threading;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    // Native WPF layout only. The WebView2 viewport actually gets smaller;
    // user agent, client hints, screen, devicePixelRatio, input type, and
    // hardware APIs are not overridden. Preserve private/managed behavior.
    public Func<string,bool>? NarrowWebsiteLayoutForSpace { get; set; }

    private bool NarrowWebsitePage(Page page) => !managedOnly && !page.PrivateMode &&
        NarrowWebsiteLayoutForSpace?.Invoke(page.SpaceId)==true;

    private void ApplyWebsiteLayout(Page page,bool contentFullscreen=false)
    {
        page.View.MaxWidth=NarrowWebsitePage(page)&&!contentFullscreen
            ? BrowserWebsiteLayout.NarrowMaxWidth : double.PositiveInfinity;
        // Stretch with MaxWidth centers a constrained FrameworkElement in its
        // available Grid slot; do not wrap WebView2 or change its HWND ancestry.
        page.View.HorizontalAlignment=HorizontalAlignment.Stretch;
    }

    private async Task LayoutWebsiteBeforeNavigationAsync(Page page)
    {
        if(!NarrowWebsitePage(page) || selected!=page || page.Closed || !page.View.IsVisible)return;
        // Apply actual WPF arrange/native bounds before the first document
        // request, including the blank target used by a user-initiated popup.
        await Dispatcher.InvokeAsync(()=>host.UpdateLayout(),DispatcherPriority.Loaded).Task.WaitAsync(page.Lifetime.Token);
        if(!page.Closed && selected==page && page.View.IsVisible &&
            page.View.ActualWidth>BrowserWebsiteLayout.NarrowMaxWidth+1)
            throw new InvalidOperationException("The narrow webpage viewport could not be applied.");
    }

    private void RefreshWebsiteFullscreenLayout(Page page,CoreWebView2 core)
    {
        if(!NarrowWebsitePage(page))return;
        // Avoid resizing the native view inside its fullscreen event.
        _=Dispatcher.BeginInvoke(new Action(()=>
        {
            if(!page.Closed && !page.NativeInvalid && page.Core==core)
                ApplyWebsiteLayout(page,core.ContainsFullScreenElement);
        }),DispatcherPriority.Loaded);
    }
}
