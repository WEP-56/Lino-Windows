# Windows validation scope

Run **Windows proxy and Agent validation** on `main` or a PR.
No job publishes an installer, bundle, portable artifact, or GitHub Release.

The [8-job Windows baseline](https://github.com/WEP-56/Lino-Windows/actions/runs/50605650434)
passed on commit `7c2a74b`. Verify the current commit separately; this run is
evidence for the capabilities below, not a full upstream parity certification.

| Area | What the CI workflow exercises | What a green result does not establish |
| --- | --- | --- |
| Space | Production WebView2 cookie and storage sharing within one Space, isolation between Spaces, temporary-window teardown, and fail-closed renderer assignment. | macOS's same-window temporary mode, hardware-identity emulation, or crash-time forensic erasure. |
| Proxy | Typed configuration and per-Space saved routes over local fixtures. A separate disposable Windows job verifies an official, checksum-pinned sing-box binary with controlled loopback traffic. The proxy tests also close two windows, wait for the exact shared WebView2 process to exit, then reopen the same profile with a different loopback proxy and verify the original synthetic cookie and local storage. The separate sing-box fixture enrolls the pinned child in an owned Windows Job before sending generated config; its test-only connector verifies the connected backend PID and refuses to write bytes to a replacement on the same port. | Bundled or managed sing-box lifecycle, subscription sync, or all auth/protocol combinations. The app's local sing-box import is not itself a process launcher. |
| Agent | Same-user named-pipe ACL, typed CLI, live MCP stdio, selected normal Space scope, and foreground confirmation in the browser shell. | macOS-style client pairing, a permanent authorization grant or arbitrary browser automation. |
| Privacy | Selected Space/site camera and mic permission inspection and reset; exact-host cookie deletion with other sites and Spaces preserved. | Arbitrary scriptlets, cross-platform password store equivalence, or extra permissions the app does not expose. |
| Media | Real engine playback on loopback, background media appearance, existing controls, and source mute independent of volume. | GPU/DRM/site compatibility, system Picture-in-Picture, previous/next for arbitrary sites, or physical Windows 11 visuals. |

The Chrome and theme row runs the existing no-argument fixture against a
disposable WPF window: theme changes, floating chrome, menus and caption
hit-testing. It is not a screenshot review or proof of the Windows Snap flyout.

The same workflow runs offline Launcher checks for layout and local history
ranking. These are not visual, keyboard or live-provider acceptance tests.

A missing desktop or failed Evergreen WebView2 startup is a failing native job,
not a pass. The runners use generated fixtures and disposable profiles; do not
point them at an existing user profile, remote target, or real proxy credentials.
The standalone proxy-authentication probe is not included: it exercises its own
test WebView2, not shipping route authentication.
