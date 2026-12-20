# Browser-only authenticated proxy: candidate, not shipped

The existing per-Space route uses a single explicit endpoint in WebView2. The port does not start sing-box. Shipping a built-in relay merely to reach the original feature count is not an acceptable substitute for checking the routing and authentication boundary.

## What the current APIs establish

- [Chromium proxy behavior](https://chromium.googlesource.com/chromium/src/+/HEAD/net/docs/proxy.md): the browser does not support SOCKS5 proxy credentials. It supports standard HTTP proxy authentication, and an unreachable fixed HTTP proxy without an alternative does not imply a direct route. The proxy applies to supported URL requests, not the entire browser process or device.
- [WebView2 BasicAuthenticationRequested](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.basicauthenticationrequested) can respond to an authentication challenge. The installed SDK documentation for event args `Uri` specifies that a proxy challenge reports the proxy URI. The event does not expose a separate, explicit proxy-vs-origin flag. The URI report is useful for matching the intended endpoint but is **not enough by itself** to approve sending credentials.
- A candidate sing-box relay would accept authenticated HTTP from the browser, on loopback only, and connect to one explicitly configured upstream for that Space. No TUN, global/system proxy, unattended subscription fetching, device identity overrides, or arbitrary imported configs. The browse route and authentication policy are separate from any longer-term upstream protocol parity.

## Preconditions before implementation moves to a distributable build

1. Use a pinned official build with verified provenance and compatible redistribution terms, or an explicitly installed fixed dependency. Start only that executable, without a shell, from a typed narrow configuration. Never disable the browser's certificate checks or weaken upstream TLS. Do not make a local listener accessible on a LAN interface.
2. One managed relay per active Space with unique per-instance ephemeral authentication. Persist no relay secret. If upstream credentials are eventually supported, protect them with Windows credentials storage; never put them into command-line flags, web content, telemetry, plaintext logs or persistent JSON. Verify a credential-bearing launch channel and lifecycle before choosing it.
3. Supply the credential only in an authenticated exchange with the owned local listener. Prove the configured endpoint is bound by the expected child, validate the exact URI and negotiated challenge identity, and independently ensure an ordinary origin challenge cannot receive it. Do not answer a challenge based on just a realm, prefix, pathname or host string. The app should not quietly fall back to an unauthenticated relay if these checks are unavailable.
4. Expose no page-accessible host credential bridge. Keep the browser's secure-origin localhost behavior; do not send normal local pages to a remote proxy. If the safe idle-to-authenticated transition or a hard ownership check cannot be built with the chosen runtime, keep the existing explicitly external endpoint feature.
5. Establish deterministic stop/restart ownership and fail closed for supported URL requests when the named relay is absent, exits, or fails authentication. A successful renderer initialization is not evidence that the proxy path is connected.

## Windows acceptance gate

Use isolated Windows/WebView2 integration tests with a synthetic local origin and a test relay. Confirm: correct proxy challenge gets only the ephemeral credential; ordinary site/origin authentication never gets it; local peers without credentials cannot relay; second Space cannot reuse it; the old instance, port or credential cannot survive a restart; killing/misconfiguring a helper yields a route failure and never a direct fallback. Inspect generated fixture logs and persisted state for secret-free handling. Verify that the browser's process and profile policies still pass isolation checks. Scope any assurance to supported URL traffic, not UDP, local callbacks or the entire OS.

This is a design gate, not a claim of tested authentication or a recipe for installing a relay. No candidate binary or launch code is included.

## Narrow authentication acceptance fixture

`tests/Lino.ProxyAuth.WindowsSmoke` is a test-only program for a maintainer using a clean, disposable, interactive Windows VM with WebView2 Evergreen. Run it inside that VM with `dotnet run -c Release --project tests/Lino.ProxyAuth.WindowsSmoke -- --disposable-vm`, or pass `-DisposableProxyVm` to the shared native acceptance runner. Do not run it on your own Windows installation or in a VM holding real browser data or credentials. The fixture requires explicit opt-in and recognizable virtual hardware; virtual hardware alone cannot verify that a VM is disposable. It does not run Lino, use your browser profile, require actual proxy credentials, fetch the web, or change any OS network settings.

- Before WebView2 creation the fixture rejects environment overrides and checks both applicable registry views under HKLM/HKCU for browser-executable, profile-directory, and extra-argument [WebView2 policies](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environment.createasync). A redirect detected only after creation would be too late to protect someone’s existing profile. No keys are modified.
- Two ephemeral Space profiles navigate to their corresponding synthetic HTTP proxies and verify that each owns its own generated route request. Both proxies may send requests only to an owned listener on 127.0.0.1.
- An origin 401 with the proxy's realm must never get the synthetic proxy response or credentials; wrong-credential 407 and an unavailable fixed proxy must never reach the owned origin directly.
- An origin challenge on the proxy's exact fixture authority exercises the suspected ambiguity: the fixture arms a positive synthetic candidate but deliberately cancels the otherwise matching URI and realm. Both authentication header presence bits must remain false on the owned server. The native event evidence must confirm or refute that ambiguity; there is no production fallback that trusts the URI alone.
- Only the isolated fixture subtracts Chromium's implicit loopback proxy bypass. This is necessary so known local URLs can exercise the proxy and its negative controls; production still retains safe local handling.

The fixture is cross-compiled by Windows CI but compilation is not a Windows result. An interactive maintainer run is still required, including separate checks for a real owned helper before implementation could be enabled. The GUI-only product acceptance is not responsible for running this harness.

### Optional browser-owned prompt check

On the same clean disposable Windows VM, run `dotnet run -c Release --project tests/Lino.ProxyAuth.WindowsSmoke -- --disposable-vm --manual-native-prompt`. This explicit mode is not part of the unattended suite. It creates a temporary InPrivate WebView2 profile, allows one owned test navigation through a loopback proxy, and does not register an authentication handler. When WebView2 prompts, use only the public synthetic username and password printed by the fixture; do not enter real credentials. If no prompt appears, let the fixture time out; never enter a credential in another window.

The fixture verifies the initial proxy challenge, arrival at the owned page, and that neither authorization header reaches the owned origin. The loopback bypass override exists only inside this fixture. Even a pass covers only this runtime and synthetic HTTP proxy; it does not establish persistent auth, real HTTPS or SOCKS proxy compatibility, cross-Space behavior of the browser's own prompts, or production tunnel support.

## Current verification

The [official 1.14.7 Linux amd64 archive](https://github.com/SagerNet/sing-box/releases/expanded_assets/v1.14.7) was verified against its published SHA-256, `f75e976ec0159c7d4734708d66247303a3f5c923614aa37c5764bfd82e57b97a`. The shipped binary accepted a typed authenticated HTTP listener on loopback with only one owned HTTP outbound when checking config over stdin. Starting that owned fixture is blocked here at network initialization because the host denies the required netlink socket; the listener never started, so neither the relay authorization nor Windows/WebView2 challenge handling has been proven. No system proxy, routing table, or TUN settings were changed. The port therefore does not bundle or spawn the helper.

The pinned upstream [Space Environment editor](https://github.com/the-lino/LinoBrowser/blob/6350d4030cf241f60efd526d4f69f75fe7427d5c/lino/Features/Environment/Views/SpaceEnvironmentEditorView.swift) offers System, Direct, DNS/device settings, manual routes and named saved profiles, with pre-hop editing in a shared profile list. This port places System, Space-only manual, and names from its shared profile catalog in one native Environment & Privacy dialog. It deliberately keeps Windows and managed network policy in place, and forbids deleting a profile while any Space still uses it.

The supported reduced surface is native WebView2 fixed routing with a reusable catalog of HTTP(S)/SOCKS5 endpoints and per-Space bindings. Paste import accepts up to 100 bare endpoints, one per line. Preview shows only normalized endpoints that would be added; the import stays in the dialog draft until it is saved and never switches the selected route on its own. A malformed or credential-bearing line rejects the whole batch. Nothing is fetched and subscription URLs are not supported. Upstream chaining, protocol support beyond the three listed, and managed tunnel lifecycle remain out of scope for this increment.

## Per-Space website language

The Privacy & Network sheet also offers a preferred website language per Space, or the runtime default when following the system. A specific choice uses [WebView2's Environment Language option](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environmentoptions.language), which controls the browser runtime UI language and the `Accept-Language` request header. Lino's own interface locale is independent. Existing preferences need no migration. A changed language requests the same explicit save-and-quit as a changed fixed route so that new tabs don't share an old browser environment or get a conflicting option set.

This doesn't emulate another time zone, device, or font installation, and it isn't an anti-fingerprinting guarantee. The native engine smoke fixture verifies the actual header sent to a loopback server from two differently configured Spaces and then again from the first one. It requires Windows and WebView2; cross-building that fixture is not a runtime result.

### Local proxy list import

From the Space proxy sheet, open a local UTF-8 text list or paste endpoints into the same preview. One supported endpoint per line; an optional `#name` is display-only, and the upstream `socks://` alias normalizes to SOCKS5. Invalid lines stop the entire import. Duplicates are skipped, and the current route is not changed. Adding to the draft and saving are separate actions. This never fetches a subscription or accepts authentication.
