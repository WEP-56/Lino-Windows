# Full/compact address display and Copy URL

Pinned upstream evidence:

- `lino/Features/Browser/State/ToolbarManager.swift`: renderer uses `ui.toolbar.showfullurl`, defaulting to **full URL**. The View menu in `lino/App/LinoCommands.swift` toggles “Hide Full URL” / “Show Full URL”.
- `lino/Core/Utilities/URLDisplayUtils.swift`: full display is the absolute URL; compact display is host with `www.` removed and a secondary trimmed page title if present.
- `lino/Features/Browser/URLBar/URLBar.swift` and `lino/Features/Sidebar/Views/SidebarURLDisplay.swift`: both have a separate link button, whose copy target is the full URL, never the presentation string or current typed query. Upstream `KeyboardShortcuts.Address.copyURL` uses Command+Shift+C.

The Windows browser menu now changes the presentation in the normal/floating toolbar and the hidden-toolbar sidebar. It is a persisted UI choice (full URL still defaults on for old profiles). The link buttons and remappable **Ctrl+Shift+C** copy the current committed full URL as plain text; ordinary Ctrl+C remains available for selected text. Ctrl+L still edits the full URL in both display modes. A short inline confirmation appears after clipboard success, or near the caption when neither address surface is visible. A busy clipboard reports failure instead of suggesting it copied.

The port retains WPF text trimming and native keyboard/automation behavior rather than claiming the macOS copy-wheel effect or material/pixel equivalence. Test right floating, left compact and standard layouts with an opted-in ordinary Windows fixture page that has a path, query and fragment. Paste into a blank disposable editor to verify the actual copied address; do not inspect a user's existing clipboard. The Linux-run tests exercised formatting (including exact unmodified full URL), old settings/defaults, real SQLite persistence and shortcut reassignment. The native Chrome smoke additionally checks the address controls, complete editor text and accessibility affordances without modifying the system clipboard; it was cross-compiled, not run on Windows here.
