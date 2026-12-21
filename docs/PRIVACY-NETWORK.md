# Space privacy & network

Settings → Spaces → Privacy & network edits only the current space. Changes to the content filter affect subsequent subresource requests; reload an already open page to re-fetch content and refresh cosmetic styles. Proxy configuration belongs to the browser environment. In one normal window, an eligible idle Space can explicitly apply a change between two fixed routes from the browser menu. Other active changes still offer **Save and quit**; choosing No leaves settings unchanged. Empty proxy input restores the platform default (which may itself be a proxy).

## What the port does

- Five pinned upstream lists contribute **157,289** rules (including 7,640 exceptions and 20,373 URL-path or scope-qualified rules) across **149,719** unique hosts to an offline network filter. There are four independent category masks: Ads is the master enable, Trackers and Chinese Regional are enabled by default, and Annoyances is opt-in. Allowlisting a website skips this filter for its subresources, not for other sites using the same resources. Matching is on complete DNS labels, case-insensitive and IDNA-aware. No response or page body is inspected.
- WebView2 [request interception](https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/webresourcerequested) answers blocked requests locally. The network filter is deliberately limited to HTTP(S) subresources and does not block deliberate top-level visits. Normal TLS checks and runtime security boundaries are left intact.
- The scoped cosmetic subset includes **53,564** site/selector entries (4,299 selector exceptions, plus 21 separate site-wide exceptions). Pinned lists can hide qualified targets using class, ID, or literal quoted attribute selectors with optional child or descendant relationships. The site allowlist and cosmetic exceptions still apply. The only emitted declaration is `display:none!important`. Styles run only in top-level HTTP(S) documents through a static WebView2 host routine, so a document can refuse the style via CSP. No page source is passed back, and neither remotely supplied scripts nor arbitrary CSS declarations are evaluated.
- A space can follow Windows routing, enter a one-off endpoint, or choose a reusable named proxy profile. Named profiles can be shared by multiple Spaces; changing an in-use endpoint requires the same explicit restart confirmation as a manual route change. A referenced profile cannot be removed until its Spaces choose another route. Older per-Space endpoints require no migration. Invalid, missing or duplicated saved references fail closed, never silently falling back to a previous endpoint or to system routing. All endpoints are validated HTTP, HTTPS, or SOCKS5. No passwords or usernames are accepted in this field. No PAC, raw browser flags, automatic relay selection, system proxy write or global tunnel. A malformed saved endpoint prevents creation of that space's environment rather than retrying direct. Lino never adds a DIRECT alternative. If WebView2's user-data override is present or a fixed-route Space would inherit additional browser flags, Lino refuses to create the conflicting environment instead of silently changing its routing or profile. This **is not a VPN or a guarantee that all browser/OS traffic is contained**. Edge/Chromium has implicit local bypasses, platform services and network types outside the URL proxy. See [Chromium proxy behavior](https://chromium.googlesource.com/chromium/src/+/HEAD/net/docs/proxy.md).
- Each space has its own WebView2 user-data folder. On-device acceptance should check cookie/storage separation, proxy unreachable/error behavior and rejection of invalid saved endpoints; Linux managed-code tests are not evidence of Edge behavior.

## Proxy catalog, local import and direct exceptions

**Settings → Proxies** manages saved HTTP(S)/SOCKS5 nodes and named two-hop HTTP pairs. The existing UTF-8 lists and versioned Lino JSON remain available; Lino JSON can optionally carry named pairs without internal IDs or Space bindings. In **Paste endpoints**, select **Local subscription content (text or Base64)** to preview a local subscription snapshot. Only unauthenticated HTTP(S)/SOCKS5 links with explicit ports are accepted (`socks5h` is normalized to SOCKS5); unsupported entries and duplicates are counted. The importer accepts a UTF-8 list or a single Base64 layer. Adding to the draft and saving are separate, and neither import path selects or activates a route. There are no URL downloads, automatic updates or remote subscriptions. [Native import evidence](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156/job/156235797543).

In an ordinary fixed-proxy Space, **Direct exceptions for this fixed proxy** explicitly connects up to 16 exact domains directly, exposing the connection to those sites. No suffix, wildcard, IP, URL, or port matching is accepted. Nothing is added by default; Chromium's existing implicit local bypass behavior is unchanged. Clear the exceptions before changing the fixed endpoint. They are never inherited by a duplicated or private Space or passed to managed routing. Changes to an in-use route apply on restart. [Windows wire verification](https://github.com/WEP-56/Lino-Windows/actions/runs/50632973156/job/156235797642).

## Managed proxy routes (experimental)

On Windows x64, **Managed Temporary Space (experimental)** opens a fresh InPrivate window. Choose one saved unauthenticated HTTP(S)/SOCKS5 node, or two distinct saved unauthenticated HTTP nodes in order. A named pair can be reused from the catalog. Ordinary history and local Agent access are unavailable in this window. If startup fails, Lino closes the window instead of opening another browsing route.

An eligible **existing normal Space** can reserve its saved single HTTP route, or reserve a named pair whose first hop already matches its saved HTTP route. This requires session restoration, one idle normal window, and explicit confirmation to save the reservation and quit. After restart the original Space is held until managed startup succeeds. Both hop IDs, canonical addresses and their order are frozen. If the binding changes or cannot be resolved, the Space stays held; it does not fall back to direct, system routing or the remaining hop. The existing normal WebView2 profile, tabs and storage are kept. To stop using managed routing, explicitly recover onto a chosen saved ordinary route and restart. A Space with direct exceptions or a custom website time zone cannot reserve managed routing. [Actual two-hop path and decline confirmation](https://github.com/WEP-56/Lino-Windows/actions/runs/50633303739/job/156236817279).

Both modes ask for the official [sing-box 1.14.7 Windows x64 ZIP](https://github.com/SagerNet/sing-box/releases/tag/v1.14.7) at startup. Lino verifies the pinned archive, owns the local child and authenticates the backend with short-lived certificates that are not added to Windows trust. It does not bundle or download sing-box, save the archive selection, or modify Windows proxy settings. Managed routing refuses explicit local/private network addresses and localhost names. It covers supported browser URLs only, not a VPN, a WebRTC leak-prevention feature, or isolation from same-user or administrator software. If a session outlasts its temporary certificates, reopen it. Session-only HTTPS upstream authentication remains unavailable, as do remote subscriptions and managed chains using other protocols. See the [proxy gate reference](reference/PROXY-PARITY-GATE.md) for evidence and limits.

## Website time display and WebRTC limits

An ordinary Space can choose the system default or Shanghai, Singapore, Tokyo, UTC, London, New York or Los Angeles. After restart this affects supported time displays in top-level pages, not the Windows clock, iframes, workers, or device fingerprint. [Windows first-script time display checks](https://github.com/WEP-56/Lino-Windows/actions/runs/50632974090). The optional **Match selected website time zone** language mode maps a chosen zone to an actual supported WebView2 display language and therefore its outgoing Accept-Language header. Singapore uses English (US), since Edge does not support English (Singapore) as a browser display language; UTC/system time keeps the default language. It is a local deterministic choice, not an IP or proxy-location lookup.

**Block local font enumeration** is an independent opt-in setting. Following the next start, Lino resets only previously saved Local Font Access Allow grants in that Space and denies new native permission requests without permanently saving a fresh Deny. Disabling the block restores normal permission requests, not old Allow grants. The [hosted native acceptance](https://github.com/WEP-56/Lino-Windows/actions/runs/50714409672/job/156492113337) withheld the font list after trusted input, preserved another Space and an unrelated native permission, and verified persistence of the opt-in preference. Chromium may resolve a denied query as an empty list (see its [FontAccess source](https://chromium.googlesource.com/chromium/src/+/main/third_party/blink/renderer/modules/font_access/font_access.cc)). This prevents the permission-gated installed-font list only; CSS/rendering-based font detection and device/WebGL identity are not spoofed.

The [original hosted WebRTC diagnostic](https://github.com/WEP-56/Lino-Windows/actions/runs/50633244596) observed an owned UDP request in each of three cases and numeric host and server-reflexive ICE candidates. The Chromium command-line test flag did not change those observations. A [second native diagnostic](https://github.com/WEP-56/Lino-Windows/actions/runs/50713930382/job/156490541685) used a disposable profile's built-in local extension and Chrome's privacy setting: A/default and A-prime/default each sent one owned STUN binding and had numeric host/server-reflexive candidates; B confirmed disable_non_proxied_udp through the extension API and sent zero owned bindings with zero host/server-reflexive/mDNS candidates. These are synthetic owned-loopback controls, not proof about all networks. A production candidate with the same narrowly scoped built-in extension is gated from new user opt-ins until the actual ordinary Space path proves isolated enable/disable and same-profile recovery. No unsupported system-wide flags or Windows policy changes are used.

## Upstream parity boundaries

The original uses SafariConverterLib, WebKit content rules, ExtendedCSS, Scriptlets and a sing-box helper. This Windows implementation does **not** claim equivalence to those engines. The importer accepts DNS-anchored blocks and exceptions, with optional URL path/query literals and bounded wildcards, trailing separator or end anchors, site scopes, first/third-party scopes based on the Public Suffix List, and supported WebView2 request types. Exceptions win when their scopes match. Wildcards are compiled to ordered literal fragments with at most eight stars; no regex is evaluated against a request. URLs over 16,384 characters skip the entire network filter so broad blocks cannot outlive skipped exceptions. The supported wildcard and trailing-anchor subset follows the [AdGuard filter syntax](https://adguard.com/kb/general/ad-filtering/create-own-filters/#special-characters). Site conditions refer to the top-level tab URL WebView2 reports, not every iframe initiator; rules that need a site are skipped when one is unknown. Unrepresentable host-addressed exceptions and badfilter directives conservatively suppress covering host rules. The Windows port still does not apply unanchored wildcards, regex network filters, interior separators, priority modifiers, generic or extended CSS hiding, online list refresh or the full scriptlet repertoire. A [narrow document-start scriptlet subset](SCRIPTLET-SUBSET.md) uses three allowlisted global ad-property operations; no raw or remotely supplied scripts are executed. Sites requiring a non-domain exception can be manually allowlisted. The browser does not spoof device identity or override normal site security checks. No non-browser network tunnel is included.

## Baseline provenance & offline reproduction

Data is derived from [Lino](https://github.com/the-lino/LinoBrowser/tree/6350d4030cf241f60efd526d4f69f75fe7427d5c/lino/Resources/AdBlock) at commit `6350d4030cf241f60efd526d4f69f75fe7427d5c`: 2 (AdGuard Base with EasyList), 3/118 (AdGuard Tracking Protection; EasyPrivacy), 224 (AdGuard Chinese), 14 (AdGuard Annoyances). Attribution, list source URLs and project links are in [upstream notices](../UPSTREAM-NOTICES.md#ad-blocking-filter-lists). The AdGuard authors' [GPL-3.0 license](https://github.com/AdguardTeam/AdguardFilters/blob/master/LICENSE) and [The EasyList authors](https://easylist.to/pages/licence.html) provide the rules; the GPL-3 distribution option is used for EasyList/EasyPrivacy. The separate upstream Peter Lowe list (204) is not included in this Windows derivative; its licensing differs from the other bundled sources.

```sh
python3 scripts/import-domain-baseline.py ../LinoBrowser-upstream
dotnet run --project tests/Lino.Privacy.Checks -c Release
```

The Public Suffix List is the unmodified upstream [MPL-2.0 snapshot](https://publicsuffix.org/list/public_suffix_list.dat) at commit `12c041cdee5e0c1f58bbb79e9b5bb8866d556023`, SHA-256 `6b5c49ce1c462b04ebeab445561f046fba96546de629df84c0b10765015d278c`. Its source file and license notice are kept separately from filter rules.

The generator verifies every compressed source digest and requires no network. Tests use URL strings only; they do not contact the domains represented in the list.


### Tracking protection supplied by WebView2

Space settings separately offer the WebView2 profile's **Strict** tracking-prevention level; otherwise Lino uses **Balanced**. A change takes effect on the Space's next navigation. Strict may interfere with some sites. Lino's own request and cosmetic rule exceptions do not override the underlying WebView2 tracking protection. This is not equivalent to upstream advanced scriptlets, device or font isolation, or WebRTC protections.

### Saved website media permissions

The [macOS browser delegate](https://github.com/the-lino/LinoBrowser/blob/6350d4030cf241f60efd526d4f69f75fe7427d5c/lino/Features/Tabs/Browser/TabBrowserPageDelegate.swift#L251-L290)
remembers camera and microphone choices by hostname. Windows keeps the native
[WebView2 profile permission settings](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2profile.setpermissionstateasync):
Settings → Spaces → Clear data → **Manage camera and microphone choices** shows
saved choices by exact origin and kind, in the selected normal Space only.
Resetting a confirmed row removes it so the site may ask again; it does not
grant permission, affect active capture, or change another Space's choices.
Open a webpage in that Space first so its browser profile is available.

The native fixture uses two temporary profiles and no microphone or camera:
`dotnet run -c Release --project tests/Lino.Engine.WindowsSmoke -- --permissions-only`.

### Clear cookies for one host

Settings → Spaces → Clear data also accepts an exact host name to reset only
its cookies. It follows the macOS [per-host operation](https://github.com/the-lino/LinoBrowser/blob/6350d4030cf241f60efd526d4f69f75fe7427d5c/lino/Features/Privacy/Services/PrivacyService.swift#L65-L68)
using the selected profile's [WebView2 CookieManager](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2cookiemanager).
This removes all paths for that cookie domain, leaves parent, subdomain and
other-host cookie domains alone, and does not touch other Spaces or other data
types. A domain cookie for the exact host can also be visible to its subdomains.
Cookie values are never shown or logged. WebView2 does not offer a corresponding
per-host disk cache clear through this API, so cache clearing remains Space-wide.
The same disposable `--permissions-only` fixture verifies the cookie operation.
