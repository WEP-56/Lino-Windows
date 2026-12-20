using System.Runtime.InteropServices;
using System.Text.Json;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal Func<string,BrowserPrivacy>? PrivacyForSpace { get; set; }
    private BrowserPrivacy Privacy(string space) => PrivacyForSpace?.Invoke(space) ?? BrowserPrivacy.Default;

    private async Task ApplyCosmeticFilter(Page page,CoreWebView2 core,ulong navigation)
    {
        if (page.Closed || page.Navigation != navigation) return;
        try {
            string url = core.Source;
            var css = Privacy(page.SpaceId).CosmeticStyle(url);
            if (css is null) return;
            await core.ExecuteScriptAsync(CosmeticScript(url, css)).WaitAsync(TimeSpan.FromSeconds(2),page.Lifetime.Token);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            // A navigated/closed document may no longer accept style changes.
        }
    }

    // Static browser UI code only. JSON-quoted HTML/CSS data is never interpreted
    // as JavaScript. Inserting an ordinary style element respects document CSP.
    internal static string CosmeticScript(string url,string css) => """
        ((expected, css) => {
            if (window !== top || location.href !== expected || !document.head) return false;
            const style = document.createElement('style');
            style.textContent = css;
            document.head.appendChild(style);
            return true;
        })(
        """+ JsonSerializer.Serialize(url)+"," + JsonSerializer.Serialize(css)+")";
}
