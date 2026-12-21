using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    // Observe the two optional standard MediaSession handlers before page code
    // runs. No WebMessage or host object is exposed. These are page-local
    // callbacks the page already owns, not a global OS media-key target.
    const string MediaActionRegistration = """
        (() => {
            if (window !== window.top || globalThis.__linoMediaControlsV1) return;
            const token = Array.from(crypto.getRandomValues(new Uint8Array(16)),
                b => b.toString(16).padStart(2, '0')).join('');
            let previous = null, next = null;
            const apply = Reflect.apply;
            const request = globalThis.HTMLVideoElement?.prototype.requestPictureInPicture;
            const exit = globalThis.Document?.prototype.exitPictureInPicture;
            const session = navigator.mediaSession;
            if (session) {
                try {
                    const prototype = Object.getPrototypeOf(session);
                    const descriptor = Object.getOwnPropertyDescriptor(prototype, 'setActionHandler');
                    if (typeof descriptor?.value === 'function') {
                        const original = descriptor.value;
                        Object.defineProperty(prototype, 'setActionHandler', {
                            ...descriptor,
                            value: function setActionHandler(action, handler) {
                                const result = apply(original, this, arguments);
                                if (this === session) {
                                    if (action === 'previoustrack') previous = typeof handler === 'function' ? handler : null;
                                    if (action === 'nexttrack') next = typeof handler === 'function' ? handler : null;
                                }
                                return result;
                            }
                        });
                    }
                } catch (_) { /* unsupported runtime: no track controls */ }
            }
            const canPip = m => typeof request === 'function' && typeof exit === 'function'
                && document.pictureInPictureEnabled === true && m instanceof HTMLVideoElement
                && m.readyState >= 1 && m.videoWidth > 0 && !m.disablePictureInPicture;
            const controller = Object.freeze({
                token,
                capabilities: m => [previous !== null, next !== null, canPip(m),
                    document.pictureInPictureElement === m, token],
                track: (direction, expected) => {
                    if (token !== expected) return false;
                    const handler = direction === 'nexttrack' ? next :
                        direction === 'previoustrack' ? previous : null;
                    if (!handler) return false;
                    try {
                        apply(handler, undefined, [{ action: direction }]);
                        return true;
                    } catch (_) { return false; }
                },
                pip: async (m, expected, opening) => {
                    if (token !== expected || !(m instanceof HTMLVideoElement)) return false;
                    try {
                        if (opening) {
                            if (!canPip(m) || document.pictureInPictureElement) return false;
                            await apply(request, m, []);
                            return document.pictureInPictureElement === m;
                        }
                        if (document.pictureInPictureElement !== m) return false;
                        await apply(exit, document, []);
                        return document.pictureInPictureElement === null;
                    } catch (_) { return false; }
                }
            });
            Object.defineProperty(globalThis, '__linoMediaControlsV1', { value: controller });
        })();
        """;

    // Failure to register optional controls must never prevent ordinary browsing.
    static async Task RegisterMediaActionsAsync(CoreWebView2 core)
    {
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(MediaActionRegistration); }
        catch (Exception error) when (error is COMException or InvalidOperationException or NotImplementedException or NotSupportedException) { }
    }

    // Internal entry point for the media card only; token binds the control to the
    // document it was drawn for. The script rechecks handler registration at use.
    internal async Task<bool> ChangeMediaTrackAsync(string tabId, string? token, bool next)
    {
        VerifyAccess();
        if (string.IsNullOrEmpty(token) || !pages.TryGetValue(tabId, out var page) ||
            !media.TryGetValue(page, out var state) || state.DocumentToken != token ||
            !(next ? state.CanNextTrack : state.CanPreviousTrack)) return false;
        using var result = await RunMediaAsync(page, "return globalThis.__linoMediaControlsV1?.track(" +
            (next ? "'nexttrack'," : "'previoustrack',") + JsonSerializer.Serialize(token) + ") === true;", 64);
        await UpdateMediaAsync(page);
        return result?.RootElement.ValueKind == JsonValueKind.True;
    }

    // A WPF click in the active Lino media card is the user's request to enter PiP.
    // Runtime.callFunctionOn is used only here, with a fixed media expression carrying
    // that explicit gesture into the selected document. No general evaluation,
    // Agent path, global input or background gesture is available.
    internal async Task<bool> ChangeMediaPictureInPictureAsync(string tabId, string? token, bool opening)
    {
        VerifyAccess();
        if (string.IsNullOrEmpty(token) || selected is not { } page || page.TabId != tabId ||
            !page.View.IsVisible || !CanProbeMedia(page) || page.Core is not { } core ||
            !media.TryGetValue(page, out var state) || state.DocumentToken != token ||
            (opening ? !state.CanPictureInPicture || state.PictureInPicture : !state.PictureInPicture)) return false;
        ulong nav = page.Navigation;
        string url = page.Url;
        string? objectId = null;
        bool Current() => !disposed && !page.Closed && !page.NativeInvalid && !page.Loading &&
            page.Navigation == nav && page.Url == url && selected == page && page.View.IsVisible &&
            Window.GetWindow(this)?.IsActive == true;

        try
        {
            if (!Current()) return false;
            // Resolve the remote controller object without a user gesture. Its
            // identity is bound to this JS execution context; a same-URL reload
            // destroys the object, so a queued gesture cannot target a new page.
            string expression = "location.href === " + JsonSerializer.Serialize(url) +
                " && globalThis.__linoMediaControlsV1?.token === " + JsonSerializer.Serialize(token) +
                " ? globalThis.__linoMediaControlsV1 : null";
            string lookup = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression, userGesture = false, returnByValue = false }))
                .WaitAsync(TimeSpan.FromSeconds(2));
            if (lookup.Length > 4096) return false;
            using (var remote = JsonDocument.Parse(lookup))
            {
                if (!remote.RootElement.TryGetProperty("result", out var remoteValue) ||
                    !remoteValue.TryGetProperty("objectId", out var id) || id.ValueKind != JsonValueKind.String) return false;
                objectId = id.GetString();
            }
            if (string.IsNullOrEmpty(objectId) || objectId.Length > 256 || !Current()) return false;
            string functionDeclaration = "async function () { if (location.href !== " + JsonSerializer.Serialize(url) +
                ") return false; " + PickMedia + "return this.pip(m," + JsonSerializer.Serialize(token) +
                (opening ? ",true" : ",false") + "); }";
            var parameters = JsonSerializer.Serialize(new {
                objectId, functionDeclaration, userGesture = opening, awaitPromise = true, returnByValue = true
            });
            string raw = await core.CallDevToolsProtocolMethodAsync("Runtime.callFunctionOn", parameters)
                .WaitAsync(TimeSpan.FromSeconds(3));
            // Entering PiP can itself change foreground; only the document must
            // remain unchanged to interpret the result.
            if (disposed || page.Closed || page.NativeInvalid || page.Loading || page.Navigation != nav || page.Url != url ||
                raw.Length > 4096) return false;
            using var result = JsonDocument.Parse(raw);
            bool success = result.RootElement.TryGetProperty("result", out var value) &&
                value.TryGetProperty("value", out var returned) && returned.ValueKind == JsonValueKind.True;
            await UpdateMediaAsync(page);
            return success;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or JsonException or TimeoutException)
        { return false; }
        finally
        {
            if (objectId != null && !page.Closed && !page.NativeInvalid)
            {
                try { await core.CallDevToolsProtocolMethodAsync("Runtime.releaseObject",JsonSerializer.Serialize(new { objectId }))
                    .WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (Exception error) when (error is COMException or InvalidOperationException or TimeoutException) { }
            }
        }
    }
}
