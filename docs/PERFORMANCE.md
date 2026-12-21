# Tab performance and hover previews (Windows)

Settings → General → Performance offers a configurable idle background-tab sleep timeout (Never by default, then 1/5/10/15/30/60 minutes). It uses WebView2's native [TrySuspendAsync](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.trysuspendasync), not a tab reload or controller disposal. The active tab is excluded. Selecting a sleeping tab resumes that controller and retains its live document and navigation history. Disabling sleep stops new suspensions; any sleeping tab resumes on selection. Web content can pause while suspended, so use Never for sites that need background activity.

This is intentionally conservative: private/held managed windows, blocked or unowned renderers, loading/error/popup pages, pending Agent approvals, fullscreen, active/paused/resumable downloads in the window, observed playing/media sessions, and documents containing HTML video/audio or embedded frames are not eligible. The media discovery timer never probes a Lino-suspended controller. Chromium can refuse suspension, and a document's activity can change; this is not a guarantee that every idle tab will sleep or a complete detector of all web background tasks.

A normal owned tab's hover card displays a recent image captured by [CapturePreviewAsync](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.capturepreviewasync) during foreground viewing. Images are cached only in process memory (up to 24 small images per window), are invalidated on navigation and closure, and are never captured from unopened, sleeping, private, or managed tabs. If capture is unavailable, the card remains text-only. The preview switch hides and clears cached images without reopening a tab.

The card also reports two real process measurements, in MiB:

- Associated renderer process working sets from [GetProcessExtendedInfosAsync](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2environment.getprocessextendedinfosasync), connected by native main-frame and child-frame identifiers.
- Space WebView2 environment process working sets from [GetProcessInfos](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2environment.getprocessinfos) (includes processes shared by multiple tabs).

These are resident process working-set sums measured by Windows, **not** private per-tab RAM; shared pages/processes can be counted in more than one hover card. Missing, stale, or inaccessible process information is shown as unavailable, never estimated from a division of profile memory or fabricated. Hovering does not load or resume the page.

The disposable hosted Windows fixture `tests/Lino.Performance.WindowsSmoke` exercises real WebView2 capture, renderer/Space process measurement, one elapsed idle minute, continued muted media and active foreground protection, native suspension, selection/resume of the same document/back stack, and settings persistence. The fixture uses only synthetic local pages and bundled media. Desktop appearance remains a separate hands-on acceptance concern.
