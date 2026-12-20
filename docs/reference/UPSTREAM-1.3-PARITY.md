# Upstream parity target: Lino 1.3.0

The active target is [macOS v1.3.0](https://github.com/the-lino/LinoBrowser/releases/tag/v1.3.0), commit `3a698f4b1d841c7267b9ba433fd7e7431e8a5f2f` (also the macOS default-branch head when checked). It is nine commits ahead of `6350d403`. The [1.3.0 release notes](https://github.com/the-lino/LinoBrowser/blob/3a698f4b1d841c7267b9ba433fd7e7431e8a5f2f/docs/release-notes/v1.3.0.zh-Hans.html) describe the delta. Existing reference captures remain historical; they are not claimed as 1.3.0 screenshots.

| Priority | Capability | Windows implementation and acceptance needed |
|---|---|---|
| P0 | Space and proxy are independent; proxy shortcut in the browser menu | An ordinary Space already has a separate settings-backed route, independent of storage. The browser menu opens the active Space’s route picker without changing it. An effective change still needs explicit Save and quit; this is not macOS hot switching. Validate unchanged route on cancel, per-Space isolation, and no fallback on an invalid saved route. |
| P0 | Dedicated Proxies settings; custom nodes, chains, import/export and bypass rules | Named unauthenticated HTTP(S)/SOCKS5, local text/paste import and configured local sing-box listeners are partial coverage. Managed sing-box and lifecycle tests, supported chained routes, subscriptions, export, and explicit bypass handling are not complete. A passing disposable sing-box test does not establish managed production behavior. |
| P1 | More reliable password autofill | Windows uses its opt-in WebView2 native password/save and form autofill. Add synthetic login scenarios with no real credentials; do not treat macOS's implementation as an equivalent test. |
| P1 | HTTP, website language, and detailed navigation errors | Windows supports explicit HTTP, per-Space WebView2 language, and displays the navigation error. The language change still requires Save and quit. Keep both loopback HTTP and separate Space language checks in native validation. |
| P2 | Launcher history and site icons | Windows currently relies on a recent-history list and WebView2 favicon callbacks. Match token/relevance ordering and dedup with bounded local history fixtures; measure icon reuse rather than infer it from the callback API. |

The upstream 1.3.0 diff does not add Agent or media implementation changes. Keep their earlier gaps open: client session management, genuine OS picture-in-picture, and correctly scoped previous/next track. The status above is not a claim of full native parity.
