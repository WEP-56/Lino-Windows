# Windows validation scope

Run **Windows proxy and Agent validation** on `main` or a PR.
No job publishes an installer, bundle, portable artifact, or GitHub Release.

The [11-job Windows baseline](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156)
passed on commit `1cb3236`. Check the target commit separately. Optional hosted
diagnostics and canonical managed-profile jobs run separately; success on one
does not imply full upstream parity.

| Area | What the CI workflow exercises | What a green result does not establish |
| --- | --- | --- |
| Space | Production WebView2 cookie and storage sharing within one Space, isolation between Spaces, temporary-window teardown, and fail-closed renderer assignment. | macOS's same-window temporary mode, hardware-identity emulation, or crash-time forensic erasure. |
| Proxy | [Ordinary native routing](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156/job/156235797642) checks fixed-route separation, profile reopen with storage retained, SOCKS5, and exact-domain exceptions without unmatched direct fallback. [Pinned sing-box](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156/job/156235797482) checks the owned child, replacement-peer rejection, short-lived backend authentication, and actual applicable routes in the temporary window. [The Chrome fixture](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156/job/156235797543) verifies local subscription preview/cancel/Save with no route activation. | Bundled sing-box, remote subscriptions or automatic refresh, arbitrary protocols/configurations, all traffic coverage, or enabled HTTPS credential entry. |
| Agent | Same-user named-pipe ACL, typed CLI, live MCP stdio, selected normal Space scope, and foreground confirmation. [Address draft proof at `ef11690`](https://github.com/WEP-56/Lino-Windows/actions/runs/50633244235/job/156236631565) checks cancellation, stale approval, revocation and a read-only approved draft that does not navigate. | macOS-style client pairing, a permanent authorization grant, arbitrary browser automation, or Agent-controlled address navigation. |
| Privacy | Selected Space/site camera and mic permission inspection and reset; exact-host cookie deletion with other sites and Spaces preserved. [Site time-display diagnostic](https://github.com/WEP-56/Lino-Windows/actions/runs/50632974090) verifies the supported time-zone choices in a fresh top-level page's first script, plus reset and invalid-ID rejection. | System/device time-zone changes, arbitrary scriptlets, WebRTC leak prevention, or iframe and worker time-display coverage. |
| Media | Real engine playback on loopback, background media appearance, existing controls, and source mute independent of volume. [The separate site-video probe](https://github.com/WEP-56/Lino-Windows/actions/runs/50632608632) verified that trusted hosted keyboard input opened native Picture-in-Picture and that native exit occurred. | GPU/DRM/site compatibility, browser context-menu or Lino media-card PiP controls, arbitrary previous/next track, or physical Windows 11 visuals. |

The [separate ordinary managed profile gate](https://github.com/WEP-56/Lino-Windows/actions/runs/50633244232)
checks the existing normal profile and fail-closed ownership and route changes.
The [named ordinary HTTP-pair gate at `15fe1e1`](https://github.com/WEP-56/Lino-Windows/actions/runs/50633303739)
passed the actual MainWindow two-hop path, first-hop refusal with zero second-hop
connections, storage after retirement, and the real reserve menu's ordered confirmation
with default **No** and no write on decline. The pinned runtime and these gates do
not certify additional protocols or all authentication cases.

The [optional WebRTC observation](https://github.com/WEP-56/Lino-Windows/actions/runs/50633244596)
found one owned UDP hit and numeric host/server-reflexive candidates in each
case (A, B and A′). The diagnostic flag did not change that result. The
[optional PiP context-menu probe](https://github.com/WEP-56/Lino-Windows/actions/runs/50632977977)
did not observe a matching native menu event, so the site-video success does not
establish that menu path.

The Chrome and theme row runs the existing no-argument fixture against a
disposable WPF window: theme changes, floating chrome, menus and caption
hit-testing. It is not a screenshot review or proof of the Windows Snap flyout.

The same workflow runs offline Launcher checks for layout and local history
ranking. These are not visual, keyboard or live-provider acceptance tests.

A missing desktop or failed Evergreen WebView2 startup is a failing native job,
not a pass. The runners use generated fixtures and disposable profiles; do not
point them at an existing user profile, remote target, or real proxy credentials.
The standalone proxy-authentication probe is not included: it exercises its own
test WebView2 challenge behavior, not the shipping managed backend's authentication.
