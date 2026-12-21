# Fluent desktop acceptance

This is a runbook, not a record of a Windows desktop run. A Linux cross-build verifies the SDK, C# and compiled XAML, not native WPF behaviors, WebView2 interactions, font rasterization or the visible DWM backdrop. Record OS build, WebView2 version, DPI, theme and the tested app revision for each observation.

## Automated smoke on Windows

Run the existing `scripts/test-windows-native.ps1` on an interactive x64 desktop with the WebView2 Evergreen Runtime. The smoke fixtures use synthetic local content or disposable profiles, not the normal browser data. The following checks are specifically relevant to the Fluent changes:

- Resolved Fluent palette and Lino ink on owned surfaces, round-trip Light → Dark → Light, System theme after an explicit override, and native standard Mica main frames on supported Windows and solid fallbacks in both themes. Do not test wallpaper pixels against an RGB magic number.
- Native caption drag, resize border, caption button roles, maximize hit test, rectangle restoration and fullscreen. On supported Windows 11 with composition enabled, the regular HWND keeps zero WindowChrome glass and requests standard Mica (backdrop type 2) in the partial frame after actual layout, retaining the custom caption group. Full glass was reverted after physical desktop duplicate-button and tint regressions. Fullscreen, high contrast, unsupported systems and failed requests retain solid fallback. A successful `HTMAXBUTTON` check does **not** observe the Snap flyout.
- When explicitly shown, the address controls remain client hit targets and do not overlap caption buttons. Floating address, preview rail and modal launcher still use independent popup HWNDs.
- Keyboard focus and Escape behavior on actual launcher, menu, tool-window and Find controls. Site fullscreen still requires real interaction with the loopback page. A theme resource or template assertion does not verify a real pointer gesture or how a GPU compositor renders it.

## Short visual and input pass

| Condition | Verify |
|---|---|
| Windows 11 at 100%, then 150% or mixed 100% / 150% displays | Resize to minimum, move across monitors, maximize then restore. Drag blank title area, click all three caption buttons, open Snap by hover/Win+Z, and enter/leave F11 and browser video fullscreen. No dead address/toolbar buttons, clipped focus outlines, overlap or pixels stranded from the old frame. A narrow fallback can use a separate toolbar row. |
| Switch Light, Dark and System with existing normal and tool windows open | Theme follows settings and System follows the OS. Change the OS accent in System to inspect the real selection indicator, focused form inputs, and contrast. Open menus live while changing theme; verify support for cold startup, not just applied colors after repaint. |
| Contrast Theme on; reduced motion on | Main surfaces remain solid and readable; no physical wallpaper is used as a contrast background. Focus and selection remain distinguishable without shadows or color alone. State changes finish without motion when Windows requests it. Do not treat a solid fallback as a visual failure. |
| Home and a real public page or the included local fullscreen fixture | Home field focuses without duplicate toolbar. On a page, Ctrl+L and Ctrl+T remain usable. Check floating rail/address over a real WebView2 (not an empty Home), position at either screen edge, chained submenus and dismissal after Tab/Escape or clicking outside. |
| Layout and library surfaces | Compare normal/hover/selected sidebar tabs, drag to pinned/favorites, Space switcher, media and Downloads drawer, Settings/Space, and edit sheets at narrow widths. Check keyboard activation, RTL/long search labels where applicable, cancellation, destructive default-No and local Agent action confirmation without personal data. A system dialog is valid when it preserves native consent and keyboard focus. |

A patch, test fixture or HTML mockup does not establish native appearance. Where possible attach authentic Windows captures at matching DPI and theme and make limitations explicit if no desktop is available.

## Appearance hotfix checks

- With Windows set to the opposite theme, select Light and then Dark in Lino. The side rail and Home must use readable foregrounds on solid surfaces rather than inherit a partial wallpaper or a different theme's fill. In both states, the Home search has one text-field boundary.
- Confirm one visible set of title buttons at normal and maximized sizes, with Snap, drag and full-screen restore unchanged.
- In Settings → General → Media turn **Show media card and video preview** off while a video plays. The rail card disappears, and a pinned or unpinned floating player closes without pausing the page. Turning it back on restores the card.
- Select several Space emoji and inspect their centered color icons in the dock and in the icon picker. Emoji spellings saved in older profiles must remain unchanged.

## Windows-first visual review

The WinUI material is reference guidance; this port remains WPF. Apply the
principles from [WinUI 3 Skills](https://github.com/SudoCode76/winui3-skills),
[OpenAI WinUI App](https://github.com/openai/skills/tree/main/skills/.curated/winui-app)
and [Microsoft WinApp CLI WinUI](https://github.com/microsoft/winappCli/tree/main/plugins/winui)
without substituting WinUI-only APIs for working WPF controls.

- **Settings:** identify the current destination at a glance. Reserve accent for
  selection and focus, distinguish sections by typography and spacing, and read
  the settings in rows rather than as stacked bordered boxes.
- **Snipping Tool and Paint:** compare the idle browser command surfaces. Buttons
  should share a baseline and icon scale; ordinary commands should not compete
  with the web page or Home canvas. Keep the window frame distinct from app
  actions without drawing another whole-window frame.
- **Calculator:** disabled controls remain recognizable without drawing attention;
  hover, pressed, selected and keyboard-focused states are distinguishable.
- **Browser-specific:** compare Home with browsing, and an empty sidebar with a
  populated sidebar while dragging a tab. Keep the drop affordances and keyboard
  paths, but reserve any strong drop indicator for an active drag.
- Compare Settings, Library, Downloads, and the Space/proxy editors under both
  themes, with a narrow window and at 125% or 150% scale. Check text clipping,
  focus indicators, popover positioning and contrast. A real screenshot is
  evidence of appearance at the captured size only, not evidence of interaction.

## Address capsule and bounded native material

- Docked desktop address is capped at 620 DIP. With enough width it centers in
  the browser lane after balancing navigation, menu and caption reserves. On
  narrower windows it gives up symmetry before sacrificing the editing area.
  The compact address inside the sidebar retains its existing full-width layout.
- On Windows, inspect long and short addresses in display and Ctrl+L states.
  Confirm the stock text editor has one rounded frame and preserves selection,
  clipboard, IME, Escape and anchored results. Repeat with left/right/hidden
  sidebar, normal/maximized, docked/floating toolbar and mixed DPI. The address
  well and caption hit targets must not overlap.
- On Windows 11 build 22621+, main browser chrome requests native standard Mica
  in the actual arranged Card's exposed frame margins after WPF layout. The zero-glass custom caption is intentionally retained. Its separate
  WebView2 workspace, Home content and PageSeam stay opaque; the navigation rail,
  title band and narrow gutter expose the backdrop. Native-caption auxiliary
  windows retain their current Mica implementation. The FrameChrome fallback
  is solid on unsupported systems, high contrast, fullscreen or failed requests.
  [Microsoft's material policy](https://learn.microsoft.com/en-us/windows/apps/design/style/mica)
  governs the effect when transparency is off, the window is inactive or battery
  saver is on. A native DWM attribute and transparent target verify configuration,
  not visible wallpaper composition. Visually inspect the active main rail and
  title band as well as its unchanged workspace shadow; compare a sufficiently
  colorful desktop at the same theme, DPI and geometry.
- In Settings and Library, toggle Windows Transparency effects while both are
  open, switch focus and theme, turn Contrast themes on, and resize across the
  compact threshold or move between displays. There must be one native caption,
  stable navigation ink, no black strip between columns, and no material beneath
  the text-heavy detail panel. Also verify the custom browser caption stays
  single when tools are open. A Windows cross-build is not a rendering test.

## Page scrollbars and media card

- Compare a long unstyled webpage and one with authored scrollbar CSS.
  Verify the default WebView2 overlay track and normal grab/wheel/PageDown
  interaction without injecting a replacement style into either page.
  The engine keeps a consistent scrollbar option until the app restarts;
  if testing the classic fallback in a Windows Contrast theme, enable it
  before launching Lino. See the
  [WebView2 option](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environmentoptions.scrollbarstyle).
- Compare audio-only playback, video with a readable preview and video with
  no available preview. Check that the card remains compact, its title can
  truncate without crowding its buttons, and the central transport stays
  centered. Repeat in the floating window, narrow sidebar, and both themes.
- Verify source navigation, hide, float/dock, volume and session selection.
  For seekable content confirm both ten-second jumps; do not expect skips
  for live/unseekable media. The global media-card setting hides both card
  and floating player without interrupting the page's playback.

## Grouped address controls and native dragging

- The browser menu travels with the capped address capsule. Open it on
  the wide docked toolbar, the narrow two-row fallback, and the floating
  toolbar. Its anchor is the actual ellipsis, with the native popup able
  to move to the available screen area.
- On the one-row toolbar, grab the empty spaces before and after the
  address/menu group to move the window. Try dragging from maximized to
  restore, and resizing from the thin top edge when restored. Then click
  the address, copy, reload, menu and Windows caption controls normally.
  Tests for WM_NCHITTEST classification are not a real pointer gesture.
