using System.Runtime.InteropServices;
using System.Text.Json;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    // This exits an existing fullscreen element only. WebView2 still owns request
    // admission, user activation, iframe permission policy and all page input.
    const string LeaveFullscreenScript = """
        if (!document.fullscreenElement || typeof document.exitFullscreen !== 'function') return false;
        document.exitFullscreen().catch(() => {});
        return true;
        """;

    public bool TryReadSelectedContentFullscreen(string tabId,out bool fullscreen)
    {
        fullscreen = false;
        if (selected is not { } page || page.TabId != tabId || page.Core is not { } core) return false;
        try
        {
            bool contentIsFullscreen = core.ContainsFullScreenElement;
            if (!contentIsFullscreen) page.ContentExitRequested = false;
            fullscreen = contentIsFullscreen && !page.ContentExitRequested;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException) { return false; }
    }

    public async Task ExitContentFullscreenAsync(string tabId)
    {
        if (!pages.TryGetValue(tabId,out var page) || page.Core is not { } core || page.ContentExitRequested) return;
        try
        {
            if (!core.ContainsFullScreenElement) return;

            // Mark this request before calling Chromium. A queued old fullscreen
            // notification must not re-hide the frame after F11 or a tab switch.
            page.ContentExitRequested = true;
            string source = JsonSerializer.Serialize(core.Source);
            await core.ExecuteScriptAsync("(() => { if (location.href !== " + source +
                ") return false; " + LeaveFullscreenScript + " })()").WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or TimeoutException)
        {
            // Native document-reported exit (or closing the page) is authoritative.
            // Do not reload forms, retry in a later document, or reopen the frame.
        }
    }
}
