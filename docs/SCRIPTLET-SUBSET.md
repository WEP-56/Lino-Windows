# Narrow document-start scriptlet subset (Windows)

The upstream Lino macOS runtime loads an AdGuard Scriptlets 2.3.1 payload (99 definitions/aliases) and ExtendedCSS. The Windows port **does not** load that executable payload. It ships three locally implemented and audited operations, derived from the same five SHA-256-pinned GPL baseline resources as the ordinary network and cosmetic filters:

- `set-constant`: only named, explicitly allowed ad-related **global** properties with an exact boolean constant. A later nonboolean assignment stops the constant trap; existing/inherited properties are never overridden.
- `abort-on-property-read`: throws a ReferenceError only for a specified allowed ad global.
- `abort-on-property-write`: throws a ReferenceError only when assigning a specified allowed ad global.

The generated table has 1,537 literal DNS host/action rows, 79 site-wide exception hosts, seven wildcard exception scopes conservatively excluded, and an explicit global document-path exception for `/owa/service.svc`. Host scopes match exact domain and descendant labels only. Public-suffix action hosts are excluded by the pinned Public Suffix List, avoiding a broad injection into unrelated registrants. Negative, unknown and unsupported rule syntax is rejected. Positively scoped wildcard and IP entries are not imported. Any advanced-scriptlet, `jsinject` or document exception is broadened conservatively; an unrepresentable new exception stops the generator. Conflicting operations on the same global for one page are skipped. The source categories and the Space's master Ads switch and manually allowed sites retain their normal meanings.

The implementation installs a fixed script through WebView2's [AddScriptToExecuteOnDocumentCreatedAsync](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.addscripttoexecuteondocumentcreatedasync) **before** the first navigation, after other profile privacy guards. Only the top-level HTTP(S) document runs it. The only varying content is JSON-encoded, validated host/operation data. It does not execute list-supplied JavaScript, trusted scriptlets, nested or native prototype changes, arbitrary callbacks, regex matching, cookie/storage modifications, host bridges or request rewrites. No global timer wrapper, DOM observer, runtime list download, arbitrary script execution or additional website request is introduced.

Settings changes replace this exact controller's future-document registration. Stale registrations are retired before another navigation is admitted; a very rapid request during replacement may need to be repeated. The existing document is not reloaded or patched again, and its previously executed changes cannot be undone retroactively. A sleeping background controller is not woken merely to change a future-document registration. If initial registration is unavailable, the subset remains off and the ordinary network/cosmetic filters continue; a failed retirement of a known old registration requires reopening that tab rather than silently using revoked policy. Full scriptlet compatibility, subframes, extended selectors and trusted/raw scripts remain out of scope.

## Reproduction and test

```powershell
pwsh ./scripts/import-scriptlet-baseline.ps1 -SourceCheckout ../LinoBrowser-upstream
```

The input checkout is the pinned upstream commit described in [privacy notes](PRIVACY-NETWORK.md). The generator validates every source digest and emits the small text-only table; its permit list is duplicated at the runtime parser boundary. It never executes downloaded content.

Hosted test `tests/Lino.Scriptlet.WindowsSmoke` uses virtual-host-mapped local synthetic `.test` documents, verifies first-inline script results on exact hosts, subdomains and nonmatches, category toggles, explicit/source/path exemptions, conflicting operations, no injection in iframes and live policy retirement/re-enable. It also parses the actual bundled table and rejects arbitrary/global-prototype/wildcard/unsupported data. The test never visits a real host from the generated baseline; this is not evidence of real-world anti-adblock parity.
