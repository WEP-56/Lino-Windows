# Windows extension smoke

This is a disposable native-WebView2 compatibility test for Lino local MV3 import, not package redistribution. It runs using the already-installed .NET 10 SDK at the user's local Microsoft dotnet directory, and one shared E-drive dependency/cache/temp directory. No additional worktree is needed.

From the repository root:

    pwsh -NoProfile -File tests/Lino.Extensions.WindowsSmoke/Invoke-ExtensionSmoke.ps1
    pwsh -NoProfile -File tests/Lino.Extensions.WindowsSmoke/Invoke-ExtensionSmoke.ps1 -Mode Build
    pwsh -NoProfile -File tests/Lino.Extensions.WindowsSmoke/Invoke-ExtensionSmoke.ps1 -Mode Run -CacheRoot E:\Lino-extension-inspect\dev-cache -Package E:\Lino-extension-inspect\chrome-immersive-translate-1.36.5.zip

Default Info is read-only. Build is the coordinated single project-reference build. Run requires an interactive desktop and opens a clearly labeled disposable WPF window and short-lived embedded panel. Do not run unattended while the user is working in the foreground. Run does not rebuild or use CI. The official ZIP must already exist at the verified local path; it is never placed in the repository, packaged or redistributed.

Default cache is artifacts\extension-smoke-cache on the checkout drive; pass -CacheRoot for an external same-drive cache. This execution uses E:\Lino-extension-inspect\dev-cache\temp for all test data, and subsequently removed when possible. The SDK is reused in place; the new shared NuGet and transient paths are process-scoped, not global settings. The original official ZIP and shared package cache are intentionally retained outside the repository. To reclaim space, inspect those paths and remove only this project's rebuildable E-drive cache after all builds and test processes have stopped.

The native synthetic test exercises MV3 install, re-enable, disable, remove, content script execution, popup execution, separate site cookies/localStorage and separate extension-local storage. The controlled package test checks actual pinned ZIP identity, native registration, removal and idempotence. The product TabSurface test checks selected Space registration before navigation, lazy profile creation, same-Space browser-process reuse, private and disabled-Space isolation, incompatible WebRTC protection and unknown-extension refusal, then invokes the actual internal action entry, requiring real popup proof, native child-window ordering and exact profile/runtime inheritance. It clicks the real popup settings element, loads the requested options tab in TabSurface, and checks that the options UI renders.

The fixtures use owned localhost content; an unavailable local proxy route blocks ordinary Internet requests. No real browsing, user WebView2 storage, accounts or translation-service credentials are accessed. A translated result from an external service is intentionally not asserted. Direct synthetic popup execution alone is NOT evidence of activeTab or product action dispatch; the actual action checks are separate. No extension package is committed.


Round 2 full native regression with both externally supplied official packages:

    pwsh -NoProfile -File tests/Lino.Extensions.WindowsSmoke/Invoke-ExtensionSmoke.ps1 -Mode Run -CacheRoot E:\Lino-extension-inspect\dev-cache -Package E:\Lino-extension-inspect\chrome-immersive-translate-1.36.5.zip -DarkReaderPackage E:\Lino-extension-inspect\darkreader-chrome-mv3-4.9.137.zip

The script verifies the actual Dark Reader release digest (GitHub v4.9.137 MV3 asset SHA-256 029070f4935db942e1ccba2ede0ae54049918b9a8d70741d192195f0c8fac65b). GenericOnly runs the additional generic lifecycle and Dark Reader fixture without repeating the legacy suite; GenericActionOnly isolates the real native Dark Reader action/popup/option/site toggle path for debugging. ActionOnly remains the separate legacy Immersive Translate upgrade and command regression.

See docs/CONTROLLED-EXTENSIONS.md for tested behavior and boundaries. No real user profile is used and no third-party service login is asserted.
Round 3 complete local test includes official Stylus v2.4.20 (MV3 release SHA-256 0af2c8fbaef8bf5ed20340bb169eb48ae709de6ef16b11292a7c5abc31d3adac):

    pwsh -NoProfile -File tests/Lino.Extensions.WindowsSmoke/Invoke-ExtensionSmoke.ps1 -Mode Run -CacheRoot E:\Lino-extension-inspect\dev-cache -Package E:\Lino-extension-inspect\chrome-immersive-translate-1.36.5.zip -DarkReaderPackage E:\Lino-extension-inspect\darkreader-chrome-mv3-4.9.137.zip -StylusPackage E:\Lino-extension-inspect\stylus-chrome-mv3-v2.4.20-id.zip

ActivationOnly runs action-only onClicked, actual activeTab grants, native ordinary context entries/private marker suppression, prevented contextmenu, static side panel, and product hot lifecycle helper. StylusPackage alone runs the genuine third extension popup/style/manager test. BaselineBlock is only a negative-control mode for the earlier unpatched baseline product; it must not pass against the fixed product. The usual full regression exercises the positive counterpart.