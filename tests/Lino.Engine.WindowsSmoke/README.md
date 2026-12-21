# Native WebView2 acceptance (Windows)

With an interactive Windows 11 desktop, the Microsoft Edge Evergreen runtime, and the project's .NET SDK:

```powershell
dotnet run -c Release --project tests/Lino.Engine.WindowsSmoke
```

A real WPF window hosts the same TabSurface as the shipping browser. The test serves synthetic pages from a loopback port; cookies, WebView2 user data and test downloads go into a new temporary folder, not your browser profile. It reports a nonzero exit on failed assertions/timeouts.

Checks: page-side JS and titles; shared cookies and localStorage within a Space but not between Spaces; back/forward and tab reactivation; native find match IDs/count; request blocking (request must not reach the server); rejecting file navigation from address input; per-Space data clearing; native pause/resume and byte-for-byte contents of a local text download; native cancel; InPrivate separation even inside the same environment; a synthetic canvas-stream HTML video exercises real playback, background pause/resume, volume and JPEG preview; close while a new renderer is still initializing. Download control is intentionally not reconstructed for sessions which are no longer live.

For only the proxy checks, run `dotnet run -c Release --project tests/Lino.Engine.WindowsSmoke -- --proxy-only`. Two loopback-only HTTP proxy fixtures each serve unique titles for an absolute-form request to the same reserved `.test` origin and never forward any request. The positive cases check destination, destination-to-proxy assignment, and switching back to the first Space. The negative case reserves but does not listen on a third loopback port and expects a WebView2 navigation error for a reserved `.invalid` origin. This is a fixed HTTP proxy route acceptance test, not a system traffic capture, authenticated SOCKS test, or proof about every possible DNS/WebRTC path.

The scoped data fixtures warm each Space's independent browser HTTP cache, then clear only cache and only cookies in the inactive Space. They check that A fetches a new asset after cache clearing, while B retains its cached asset; the cookie-only path preserves A's localStorage and HTTP cache, and does not change B's cookies. Only synthetic data is created or cleared.

Navigation checks include same-document fragment history and synthetic WPF key routing through actual hosted WebView2 controls, covering active/inactive guest ownership, tunneling vs bubbling, and unbound input. These are not physical accelerator tests. On Windows, put focus in a local page text field and check that ordinary typing stays in the page, Ctrl+L goes to Lino's address bar, Ctrl+N opens one window, and Alt+Left/Right and dedicated browser back/forward keys traverse the same active tab's native history. Repeat Ctrl+L from the Lino shell.

This harness does not verify visual parity, native permission dialogs, media codecs/DRM, third-party identity sign-in or device-specific graphics composition. Building this project on Linux is not a native Windows run.

The script bodies also have small platform-independent DOM-double tests:
```text
node tests/Lino.Engine.WindowsSmoke/media-scripts.check.mjs
```
These exercise selection, empty and ended media, decoded dimensions, media keys, and a tainted preview canvas; they are not a WebView2 run.

Manual Windows follow-up: a tab containing ordinary HTML video should reveal the media card in the sidebar; float it, switch tabs, pause and resume, adjust volume, select its source tab, then dock again. Toggle video previews in General, and ensure protected or cross-origin media shows only the controls if frame sampling is denied. The owned WPF mini-player itself remains separate from native Picture-in-Picture. The card exposes a PiP button only when the current top-level video reports support; clicking it returns to the playing tab if necessary and requests actual native PiP. Previous/next track actions are enabled only for the exact document's registered MediaSession callbacks (distinct from ten-second seeking). The dedicated hosted smoke `--media-card-pip` exercises a real card press, actual native enter/leave events, same-URL stale-card rejection and a site opt-out. The default engine smoke checks real registered callbacks, removal, and background source ownership.

**System Picture-in-Picture gate.** A site may offer its own Picture-in-Picture control. When evaluating renderer support on Windows, start with an ordinary local test video and click the site's actual player button in WebView2. Opening a video Picture-in-Picture window through the [web API](https://www.w3.org/TR/picture-in-picture/#request-pip) requires a transient document activation and must honor the site's Permissions Policy. Confirm a separate always-on-top video surface actually opens and exits, and that a document denied by policy remains denied. The shell's floating-card button neither supplies document activation nor exports video; do not infer shell-level support from a site button, an app-owned thumbnail, or a Linux cross-build.

For the webpage scrollbar visual check, open a tall page without scrollbar
CSS and one with explicit scrollbar CSS. Check thumb hover/drag, wheel,
keyboard and nested scrolling. WebView2 should use its Fluent overlay default
on the unstyled page and keep the site's CSS on the styled page. Start a new
Lino process with Windows Contrast themes enabled to verify that the browser
default is selected there. This decision is held for the process lifetime so
windows sharing a profile cannot request conflicting environment options.

## Actual sing-box (disposable Windows runner only)

Run `pwsh ./scripts/check-sing-box-windows.ps1 -DisposableRunner` on a fresh
interactive Windows x64 machine with Evergreen WebView2. The fixture verifies
the official immutable sing-box 1.14.7 release asset, expands only the
required executable and DLL, and runs its own loopback-only temporary config.
It checks PID/port ownership, tests a real WebView2 tab using Lino's imported
listener, confirms a non-fixture destination is rejected, and tears down its
process. No binary, user profile, subscriptions, credentials, system proxy
changes or TUN are involved. This tests actual sing-box interoperability,
not in-app process lifecycle.
