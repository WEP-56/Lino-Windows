using System.Runtime.InteropServices;
using System.Text.Json;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

internal static class WebsiteTimeDisplay
{
    internal static async Task ApplyAsync(CoreWebView2 core, string zone, CancellationToken token,bool proxyResolved=false,Action? targetFailure=null)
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

            // A renderer-local native override covers same-process frames and
            // workers, but an OOPIF may be another Chromium renderer process.
            // Set auto-attach on this exact page target before navigation.
            // No browser-global enumeration or target ID guessing is permitted.
            await AttachFrameTimeZonesAsync(core,expected,token,deadline.Token,targetFailure);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or JsonException or InvalidOperationException or NotImplementedException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            // TabSurface reports this as an initialization failure and never sends the pending URL.
            throw new InvalidOperationException("Lino could not apply the selected website time zone. Choose Follow system in Space settings, then restart Lino.", ex);
        }
    }
    const string IframeAutoAttach="""{"autoAttach":true,"waitForDebuggerOnStart":true,"flatten":true,"filter":[{"type":"iframe","exclude":false},{"exclude":true}]}""";

    static async Task AttachFrameTimeZonesAsync(CoreWebView2 core,string zone,CancellationToken lifetime,
        CancellationToken startup,Action? targetFailure)
    {
        var receiver=core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget");
        string parameters=JsonSerializer.Serialize(new{timezoneId=zone});
        bool invalid=false;
        async void OnTarget(object? sender,CoreWebView2DevToolsProtocolEventReceivedEventArgs args)
        {
            if(lifetime.IsCancellationRequested||invalid)return;
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                using var json=JsonDocument.Parse(args.ParameterObjectAsJson);
                var root=json.RootElement;
                string session=root.GetProperty("sessionId").GetString()??"";
                if(session.Length==0||root.GetProperty("targetInfo").GetProperty("type").GetString()!="iframe")
                    throw new InvalidOperationException("Unexpected timezone target.");
                // Pausing on attach stops first-script observation until the
                // native override and recursive related-frame attachment are
                // installed. Child workers were observed inheriting their
                // originating renderer's native timezone; do not attach global
                // service workers or unrelated pages.
                if(!root.GetProperty("waitingForDebugger").GetBoolean())
                    throw new InvalidOperationException("The frame was not paused before script execution.");
                var applied=await core.CallDevToolsProtocolMethodForSessionAsync(session,"Emulation.setTimezoneOverride",parameters).WaitAsync(deadline.Token);
                RequireReply(applied);
                var nested=await core.CallDevToolsProtocolMethodForSessionAsync(session,"Target.setAutoAttach",IframeAutoAttach).WaitAsync(deadline.Token);
                RequireReply(nested);
                var resumed=await core.CallDevToolsProtocolMethodForSessionAsync(session,"Runtime.runIfWaitingForDebugger","{}").WaitAsync(deadline.Token);
                RequireReply(resumed);
            }
            catch(Exception ex) when(ex is COMException or InvalidOperationException or NotSupportedException or NotImplementedException or
                ArgumentException or KeyNotFoundException or JsonException or OperationCanceledException)
            {
                if(lifetime.IsCancellationRequested||invalid)return;
                invalid=true;
                // Never resume an unverified paused target. The product closes
                // the affected opted-in page; ordinary/default pages have no
                // auto-attach registration.
                receiver.DevToolsProtocolEventReceived-=OnTarget;
                if(targetFailure!=null)targetFailure();
                else core.Stop();
            }
        }
        receiver.DevToolsProtocolEventReceived+=OnTarget;
        try{RequireReply(await core.CallDevToolsProtocolMethodAsync("Target.setAutoAttach",IframeAutoAttach).WaitAsync(startup));}
        catch{receiver.DevToolsProtocolEventReceived-=OnTarget;throw;}
    }

    static void RequireReply(string response)
    {
        using var data=JsonDocument.Parse(response);
        if(data.RootElement.ValueKind!=JsonValueKind.Object||data.RootElement.TryGetProperty("error",out _))
            throw new InvalidOperationException("Native frame timezone initialization was not confirmed.");
    }
}
