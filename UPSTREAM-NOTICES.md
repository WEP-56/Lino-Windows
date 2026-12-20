# Third-Party Notices

Lino Browser is licensed under [GPL-3.0](LICENSE). This repository redistributes and/or depends on third-party software that remains subject to its own licenses. This file lists the projects Lino uses so attribution stays complete.

The original macOS notices below are preserved for attribution. They describe the upstream macOS distribution, not the dependencies bundled with the Windows port. For Windows redistribution, see [Windows-port dependencies](licenses/WINDOWS-NOTICES.md). This Windows distribution does not bundle sing-box; any separately obtained archive remains subject to its own license.

Unless noted otherwise, versions match what is pinned in `project.yml`, build scripts, or bundled resource manifests at the time of writing.

---

## Upstream project

### Ora Browser

Lino Browser is a modified fork of **Ora Browser**. Substantial portions of the application architecture, UI, and feature code originated there and remain covered by the same GPL-3.0 terms.

- Project: [the-ora/browser](https://github.com/the-ora/browser)
- Website: [orabrowser.com](https://orabrowser.com/)
- License: GPL-3.0
- Relationship: Lino started from Ora and has since been rebranded and modified (including engine/UI changes). This notice exists so Ora’s authorship and license obligations are not lost after the local history rewrite.

Ora’s own third-party dependencies (Sparkle, Inject, SafariConverterLib, DuckDuckGo Autofill, AdGuard filter tooling, SplitView, and related assets) are listed in the sections below insofar as Lino still uses them.

---

## Swift Package Manager dependencies

Declared in `project.yml` and linked into the app (or Debug builds).

### Sparkle

- Project: [sparkle-project/Sparkle](https://github.com/sparkle-project/Sparkle)
- Version constraint: `from: 2.6.0`
- Use: in-app software updates (`UpdateService`, embedded `Sparkle.framework`)
- License: MIT (plus Sparkle’s bundled external notices for bsdiff/sais/etc.)

### Inject

- Project: [krzysztofzablocki/Inject](https://github.com/krzysztofzablocki/Inject)
- Version constraint: `from: 1.5.2`
- Use: Debug-only SwiftUI/AppKit hot reloading (`@ObserveInjection` / `enableInjectionIfDebug()`)
- License: MIT
- Note: intended for local Debug workflows with InjectionIII; not a shipping Release feature dependency beyond the SPM link

### AdGuard SafariConverterLib

- Project: [AdguardTeam/SafariConverterLib](https://github.com/AdguardTeam/SafariConverterLib)
- Version constraint: `from: 4.3.2`
- Products used: `ContentBlockerConverter`, `FilterEngine`
- Use: compile AdGuard/EasyList-compatible rules into WebKit content-blocker / advanced blocking payloads
- License: GPL-3.0

#### Transitive SwiftPM packages (via SafariConverterLib)

- **[ameshkov/swift-psl](https://github.com/ameshkov/swift-psl)** (`1.1.218`, MIT) — Public Suffix List lookup and bundled `swift-psl_PublicSuffixList.bundle`
- **[gumob/PunycodeSwift](https://github.com/gumob/PunycodeSwift)** (`3.0.0`, MIT) — IDNA / Punycode domain conversion
- **[apple/swift-argument-parser](https://github.com/apple/swift-argument-parser)** (`1.5.0`, Apache-2.0) — transitive package dependency of `SafariConverterLib`

---

## Bundled native binary

### sing-box

- Project: [SagerNet/sing-box](https://github.com/SagerNet/sing-box)
- Version: `1.14.7` (override with `SING_BOX_VERSION` / `SING_BOX_REF`)
- Local path: `lino/Resources/bin/sing-box`
- Build script: `scripts/build-sing-box.sh`
- Default build tags: `with_quic,with_utls` (arm64 macOS, `CGO_ENABLED=0`)
- Use: embedded proxy / tunnel helper shipped inside the app bundle
- License: GPL-3.0-or-later (upstream also adds a name/association restriction; see upstream `LICENSE`)

---

## Vendored / bundled web scripts

### DuckDuckGo Autofill

- Project: [duckduckgo/duckduckgo-autofill](https://github.com/duckduckgo/duckduckgo-autofill)
- Version / tag: `19.3.0`
- Local path: `lino/Resources/WebScripts/duckduckgo-autofill.js`
- Build script: `scripts/update-autofill-engine.sh`
- Use: password / autofill WebKit user script
- License: Apache-2.0

### mark.js

- Project: [julmot/mark.js](https://github.com/julmot/mark.js) ([markjs.io](https://markjs.io/))
- Version: `8.11.1`
- Local path: `lino/Resources/WebScripts/mark.js`
- Use: text highlighting helper bundled under `WebScripts`
- License: MIT
- Copyright: Julian Kühnel

### AdGuard Scriptlets

- Package: [`@adguard/scriptlets`](https://github.com/AdguardTeam/Scriptlets) `2.3.1`
- Local path: `lino/Resources/AdBlock/scriptlets.corelibs.json.gz`
- Update script: `scripts/update-adblock-baseline.py`
- Use: AdGuard scriptlet payloads for advanced cosmetic / anti-adblock rules
- License: GPL-3.0

### AdGuard ExtendedCss

- Package: [`@adguard/extended-css`](https://github.com/AdguardTeam/ExtendedCss) `2.1.1`
- Local path: `lino/Resources/AdBlock/extended-css.min.js`
- Update script: `scripts/update-adblock-baseline.py`
- Use: extended CSS selectors for cosmetic filtering
- License: LGPL-3.0

---

## Ad blocking filter lists

Baseline Safari-optimized lists are fetched from AdGuard’s filter CDN, packaged under `lino/Resources/AdBlock/`, and described by `baseline-manifest.json`. Update with `scripts/update-adblock-baseline.py`.

| Local asset | Upstream ID / URL | Title (as published upstream) | Role in Lino |
| --- | --- | --- | --- |
| `2_optimized.txt.gz` | [filters/2_optimized.txt](https://filters.adtidy.org/extension/safari/filters/2_optimized.txt) | AdGuard Base filter (Optimized) — EasyList + AdGuard English | Ads |
| `204_optimized.txt.gz` | [filters/204_optimized.txt](https://filters.adtidy.org/extension/safari/filters/204_optimized.txt) | Peter Lowe’s Blocklist (Optimized) | Ads |
| `3_optimized.txt.gz` | [filters/3_optimized.txt](https://filters.adtidy.org/extension/safari/filters/3_optimized.txt) | AdGuard Tracking Protection filter (Optimized) | Trackers & analytics |
| `118_optimized.txt.gz` | [filters/118_optimized.txt](https://filters.adtidy.org/extension/safari/filters/118_optimized.txt) | EasyPrivacy (Optimized) | Trackers & analytics |
| `224_optimized.txt.gz` | [filters/224_optimized.txt](https://filters.adtidy.org/extension/safari/filters/224_optimized.txt) | AdGuard Chinese filter (Optimized) — EasyList China + AdGuard Chinese | Chinese regional |
| `14_optimized.txt.gz` | [filters/14_optimized.txt](https://filters.adtidy.org/extension/safari/filters/14_optimized.txt) | AdGuard Annoyances filter (Optimized) | Annoyances / cookie banners |

Filter list licensing follows the upstream AdGuard / EasyList / community list terms (commonly GPL-3.0 and/or CC BY-SA 3.0, depending on the specific list). See each list header and the AdGuard / EasyList project documentation for authoritative terms.

Related upstream projects:

- [AdguardTeam/AdguardFilters](https://github.com/AdguardTeam/AdguardFilters)
- [easylist/easylist](https://github.com/easylist/easylist) (EasyList / EasyPrivacy / EasyList China components incorporated into AdGuard Safari-optimized lists)
- Peter Lowe’s Hosts / blocklist — [pgl.yoyo.org](https://pgl.yoyo.org/adservers/)

---

## Retained license text (no longer shipped as product code)

### SplitView

- Upstream project: [stevengharris/SplitView](https://github.com/stevengharris/SplitView)
- License: MIT
- Included license text: `Vendor/SplitView/LICENSE`
- Status: Lino’s window chrome now uses native AppKit `NSSplitView` / `NSSplitViewController`. The vendored SplitView **source is no longer part of the app**; only the upstream license text remains in-tree for historical attribution.

---

## First-party bundled scripts (not third-party)

These are Lino’s own resources and are listed here only to avoid confusion with vendored scripts in the same folders:

- `lino/Resources/WebScripts/agent-runtime.js` — Lino agent browser runtime
- Inline user scripts in `lino/Core/BrowserEngine/Scripts/LinoBrowserScripts.swift`

---

## Apple system frameworks

Lino links Apple-provided frameworks such as WebKit, Network, LocalAuthentication, SwiftUI, AppKit, and SwiftData. Those remain subject to Apple’s applicable SDK / OS terms and are not reproduced here.

---

## How to refresh attributions

When adding or bumping a dependency:

1. Update the pin in `project.yml`, the relevant `scripts/*.sh` / `scripts/*.py`, or the bundled asset.
2. Add or revise the matching section in this file (project URL, version, local path, license).
3. Keep license texts that must be redistributed (for example MIT notices) next to the vendored copy when required.

The searchable Space icon picker reuses Lino’s pinned `lino/Shared/EmojiPicker/emoji-set.json` data. Windows supplies the actual glyph rendering; this port does not bundle Apple emoji artwork.

## Windows port: Public Suffix List

- Project: [publicsuffix.org](https://publicsuffix.org/).
- Snapshot: `2026-12-18_13-31-53_UTC`, commit `12c041cdee5e0c1f58bbb79e9b5bb8866d556023`.
- Local file, unmodified: `src/Lino.Core/Privacy/public_suffix_list.dat`.
- License: [Mozilla Public License, version 2.0](https://www.mozilla.org/MPL/2.0/). Its original license notice stays with the source.
- Use: Distinguish same-site and third-party resource requests for the network blocker. The list is bundled data, not executable code.

## Space emoji artwork

The optional Space badges and picker use small raster renders of Google Noto Color Emoji 2.051, source revision `e92753bfa55fd449e427d4d325f9c8c40408c74e`. No font binary or remote font fetch is included. See [Noto Emoji](https://github.com/googlefonts/noto-emoji) and `licenses/noto-emoji-license.txt` for attribution and license texts. The build-time generator is `scripts/generate-space-emoji.py`. Text choices remain in the existing Unicode Space settings.
