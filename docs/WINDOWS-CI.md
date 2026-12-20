# Windows validation scope

Run **Windows proxy and Agent validation** on the `main` branch or a PR.
The two jobs do not generate an installer, upload artifacts, or publish a release.

| Area | What the first workflow exercises | What a green result does not establish |
| --- | --- | --- |
| Space / proxies | Browser settings contracts and the shipping WebView2 tab surface using independent loopback fixture routes, including a failed route. | Authenticated proxies, sing-box lifecycle, subscriptions, or equivalence with the complete macOS route catalog. |
| Agent | Windows same-user named-pipe ACL, typed CLI and live MCP stdio metadata exchange, and foreground approval in a real browser shell on synthetic pages. | A permanent authorization grant, arbitrary automation, or parity with macOS client/session and workspace UI. |
| Privacy / media | Existing defensive configuration tests. Native desktop controls can be exercised separately using `scripts/test-windows-native.ps1`. | DRM/browser permission behavior or the look and feel of physical Windows 11 devices. |

A missing desktop or failed WebView2 startup is a failing native job, not a pass.
These jobs use disposable material; do not point them at a user's existing profile,
remote targets, or proxy credentials. The standalone proxy-authentication probe is
not included: it checks its own test WebView2, not shipping route authentication.
