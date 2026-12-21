using System.Runtime.InteropServices;
using System.Text.Json;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

internal static class WebsiteTimeDisplay
{
    internal static async Task ApplyAsync(CoreWebView2 core, string zone, CancellationToken token,bool proxyResolved=false)
    {
        if (!(proxyResolved?BrowserTimeDisplay.IsResolvedProxyZoneSupported(zone):BrowserTimeDisplay.IsSupported(zone)))
            throw new FormatException("The selected website time zone is unsupported. Choose Follow system or a listed zone in Space settings.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            // Canonical aliases vary between OS and Chromium ICU versions. Ask
            // the untouched document itself which native IANA identifier it
            // recognizes, then apply and verify that specific canonical zone.
            string expected=zone;
            if(proxyResolved)
            {
                string encoded=JsonSerializer.Serialize(zone);
                string response=await core.ExecuteScriptAsync($"Intl.DateTimeFormat('en-US',{{timeZone:{encoded}}}).resolvedOptions().timeZone")
                    .WaitAsync(deadline.Token);
                expected=JsonSerializer.Deserialize<string>(response)??throw new InvalidOperationException("WebView2 does not recognize the proxy time zone.");
                if(!BrowserTimeDisplay.IsResolvedProxyZoneSupported(expected))
                    throw new InvalidOperationException("The canonical proxy time zone is not recognized by Windows.");
            }
            var reply = await core.CallDevToolsProtocolMethodAsync("Emulation.setTimezoneOverride",
                JsonSerializer.Serialize(new { timezoneId = expected })).WaitAsync(deadline.Token);
            using var confirmation = JsonDocument.Parse(reply);
            if (confirmation.RootElement.ValueKind != JsonValueKind.Object ||
                confirmation.RootElement.TryGetProperty("error", out _))
                throw new InvalidOperationException("WebView2 returned an unexpected time-zone response.");

            // An empty CDP result is not evidence of a working override. Verify the untouched
            // initial document on this exact ordinary controller, before handing it a website URL.
            var effective = await core.ExecuteScriptAsync("Intl.DateTimeFormat().resolvedOptions().timeZone")
                .WaitAsync(deadline.Token);
            if (!string.Equals(JsonSerializer.Deserialize<string>(effective), expected, StringComparison.Ordinal))
                throw new InvalidOperationException("The initial WebView2 document did not report the selected time zone.");
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or JsonException or InvalidOperationException or NotImplementedException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            // TabSurface reports this as an initialization failure and never sends the pending URL.
            throw new InvalidOperationException("Lino could not apply the selected website time zone. Choose Follow system in Space settings, then restart Lino.", ex);
        }
    }
}
