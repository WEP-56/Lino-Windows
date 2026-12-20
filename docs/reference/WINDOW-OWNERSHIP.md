# Normal-window and profile ownership

Lino macOS creates window-scoped `WindowServicesHost` and `TabManager` objects and shares one persistent SwiftData container for ordinary windows. Private windows get their own in-memory container. See upstream `lino/App/LinoRoot.swift`, `lino/App/LinoApp.swift` and `lino/Core/Extensions/ModelConfiguration+Shared.swift` at the pinned commit.

The Windows port follows that ownership split. **Ctrl+N / New Window** creates another native window with its own active Space and tab selection. Validated external HTTP(S) launches activate the last normal browser without creating new writers. Normal windows on the same Windows account share a profile lifetime and canonical Spaces, favorites, tabs, history, and settings. They still have separate WebView2 controller instances; selecting a shared tab in two windows is not a duplication of its durable ID. Each controller has its own in-memory back stack and DOM. A tab's last focused renderer has authority to record its URL/title in the catalog; older or background callbacks cannot overwrite another renderer's claim. Removing or moving a tab removes renderers that no longer belong to its Space.

Closing a window does not delete its tabs or overwrite another window's selection. The last focused normal picks are used after restart. The per-user mutex is global to protect the single on-disk database across Windows login sessions; activation remains local to the interactive session. The revision guard fails safely if another writer somehow changes the database. Private windows keep their app state in a separate memory store and their browser data in a dedicated, short-lived WebView2 folder; normal windows and the local Agent never use private state.

## Validation

- `tests/Lino.WindowSessions.Checks`: offline canonical ownership, selection, stale renderer, deletion and SQLite reload checks.
- `tests/Lino.WindowSessions.WindowsSmoke`: starts two real normal shells against a unique disposable database and WebView2 data root. Checks separate native windows, shared model, independent selection, close behavior and disk reload. Requires an interactive Windows desktop and WebView2 Runtime; compilation alone does not verify input behavior or visual fidelity.

### Idle renderer policy

Background tabs currently use WebView2's low-memory target without closing or suspending their controllers. That retains the browser's original back stack, form state, scripts, and network activity. It does not impose a hard renderer-count cap. There is no automatic logical-tab deletion, including on profiles migrated from earlier versions.

The next step is to qualify a separate, opt-in sleep policy on an interactive Windows host. [WebView2 distinguishes low-memory targeting from native sleep](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.memoryusagetargetlevel) and advises against using both policies on the same controller. [Native sleep pauses script timers and is best-effort](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.trysuspendasync); it must not be inferred from time since last selection alone. Acceptance gates before enabling it are:

1. Inactivity starts only when a controller is successfully hidden. An active controller, pending navigation, native media session, docked or floating player, and resumable/in-progress download must not be a candidate.
2. Exercise audio, muted video in cross-origin frames, live browser calls/capture, ordinary downloads, and private downloads. Current host media observation cannot certify all of those cases. If the runtime does not reliably protect a class, keep that class out of the sleep policy rather than force it.
3. Re-select during an in-flight sleep request, switch windows or Spaces, and close the source window during the operation. A stale native completion cannot put the visible page to sleep, trigger a reload, or discard the durable tab. Verify preserved form inputs and back/forward state.
4. Test with several dozen tabs and collect idle working set and wake latency. Consider a soft *candidate* cap only once the exclusions work. Keep logical deletion an explicit independent user action.
