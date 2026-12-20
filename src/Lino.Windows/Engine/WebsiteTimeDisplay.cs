using System.Runtime.InteropServices;
using System.Text.Json;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

internal static class WebsiteTimeDisplay
{
    internal static async Task ApplyAsync(CoreWebView2 core, string zone, CancellationToken token)
    {
        if (!BrowserTimeDisplay.IsSupported(zone))
            throw new FormatException("The selected website time zone is unsupported. Choose Follow system or a listed zone in Space settings.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var reply = await core.CallDevToolsProtocolMethodAsync("Emulation.setTimezoneOverride",
                JsonSerializer.Serialize(new { timezoneId = zone })).WaitAsync(deadline.Token);
            using var confirmation = JsonDocument.Parse(reply);
            if (confirmation.RootElement.ValueKind != JsonValueKind.Object ||
                confirmation.RootElement.TryGetProperty("error", out _))
                throw new InvalidOperationException("WebView2 returned an unexpected time-zone response.");

            // An empty CDP result is not evidence of a working override. Verify the untouched
            // initial document on this exact ordinary controller, before handing it a website URL.
            var effective = await core.ExecuteScriptAsync("Intl.DateTimeFormat().resolvedOptions().timeZone")
                .WaitAsync(deadline.Token);
            if (!string.Equals(JsonSerializer.Deserialize<string>(effective), zone, StringComparison.Ordinal))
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
