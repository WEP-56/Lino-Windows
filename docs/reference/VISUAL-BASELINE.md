# Lino Windows: visual evidence and capture sheet

**What we verified:** upstream UI source at [6350d403](https://github.com/the-lino/LinoBrowser/tree/6350d4030cf241f60efd526d4f69f75fe7427d5c) and three images published by the original project's author. These are **not** screenshots of this Windows port. The upstream v1.2.0 release is ddca26b; 6350d40 changes release notes tooling. No macOS machine was available for independently running v1.2.0. The latest release assets are DMGs, update data and source; the repo's assets include logos/installer artwork, not application screenshots. Do not treat an earlier release image as proof of a later feature or compare a promotional composite as a flat window capture.

## Primary photographic references

[Wholiver’s release announcement, first post](https://linux.do/t/topic/3366408/1), introducing v1.0.0, contains the following three original screenshots. Links, not redistributed images: forum art is not part of the GPL source tree.

| Screenshot | Visible evidence | Scope |
|---|---|---|
| [Light homepage, 1920×1252](https://cdn3.ldstatic.com/original/4X/6/2/2/622b7595cd9e9effc58d4d3b88bd90fe977b6379.webp) | Muted silver shell; prominent favorites above a dashed empty pinned region. New Tab below divider. The lighter document card has a faint centered wordmark, tagline and centered search. Bottom bar is anchored, not in the tab list. | v1.0.0, Chinese UI; bottom pixels contain original macOS drop shadow. Do not rescale display pixels as DIPs. |
| [Dark browser with active page, 1920×1252](https://cdn3.ldstatic.com/original/4X/3/6/5/365c8ae6127fedb3411700f4e5c0a56d69ea7071.webp) | Warm charcoal sidebar. Favicon and title on selected row, muted rounded highlight, close glyph at right. Compact toolbar is inside the content card, not above the sidebar. | v1.0.0. The green and purple belong to a third-party webpage, not the browser theme. No test of ad blocking was performed here. |
| [New Space dialog, 1082×1260](https://cdn3.ldstatic.com/original/4X/2/4/4/2443e50b3355bae101b9853f6447dccf7e0a8407.jpeg) | Dark sheet, centered heading, compact emoji/name row, subdued inset groups, pinned cancel/create footer. | v1.0.0; visual reference only. Dialog dimensions/content should follow current checkout. |

No verified current-version screenshot of Settings or a modal launcher over a live page was found in those locations. Use the view sources below, not a generated lookalike.

## Reproducible dimensions (upstream points → Windows logical DIPs)

| Area | Read these paths at the pinned source revision | Layout/style to verify |
|---|---|---|
| Frame | `lino/App/LinoApp.swift`, `lino/Features/Browser/Views/BrowserContentPaneViewController.swift` | Browser/private window defaults to 1440×900 (500×360 minimum). Card has 6 top/bottom/outer insets, flush at inner edge of visible sidebar; corners 13 on modern macOS, 6 on earlier macOS. In fullscreen with rail hidden, insets and radius zero. **Intentional Windows substitution:** real minimize/maximize-or-restore/close at upper right, native drag, snap and keyboard behavior, no decorative traffic lights. |
| Palette | `lino/Core/Constants/Theme.swift` | Light/dark shell base #F3E5D6 / #141414, subtle material tint 30%; foreground black/white. Content white / #0F0E0E; accent #4A6FA5 / #6289BF; popover white / #242424. System material and compositing affect screenshot color. Do not flatten the entire rail to the unblended base. |
| Empty home | `lino/Features/Browser/Views/HomeView.swift`, `HomeShortcutsView.swift` | Card foreground at 20% opacity for wordmark and tagline. Group anchored top-center with x −10 / y 120, 72×72 vector wordmark, gap 16, 16 semibold tagline. Always-on home launcher centered at y 250, embedded scrim transparent. Shortcuts start y 324, gap 10, tiles 96×96, inner icon plate 48×48/r14. Use actual wordmark resource, not app launcher icon or a typeset stand-in. |
| New Tab & launcher | `lino/Features/Launcher/LauncherView.swift`, `Main/LauncherMain.swift`; `lino/Features/Sidebar/Views/ContainerView.swift` | New Tab invokes launcher; distinct from closing last page to Home. Modal: scrim 30%; 20 outer horizontal padding; min 320, max 814 wide; radius 18, internal padding 8. Translate y 242→250, spring response .24/damping .86; exit .14 s. Home instance collapses suggestions on Escape/outside click and remains visible. |
| Browser chrome | `lino/Features/Browser/URLBar/URLBar.swift`, `URLBarButton.swift`, `lino/Features/Browser/State/ToolbarManager.swift` | Visible by default. 38 high; URL field height 30; buttons 30×30, glyph 14 medium, radius 10, group spacing/padding 4. Distinct back/forward/reload, address/copy and menu. Full URL by default. Compact address display relocates into sidebar when top toolbar is hidden. |
| Tabs | `lino/Features/Sidebar/State/SidebarManager.swift`, `Views/{SidebarView,ContainerView}.swift`, `Views/TabList/FavTabsList.swift`; `lino/Features/Tabs/Views/{TabItem,FavTabItem}.swift` | Left default; 260 initial and minimum. Width ceiling max(260,min(480,35% of window width)). Rail content padding horizontal 10; groups spaced 16. Favorite tiles 48 high, 1–3 columns with 10 gap; pinned then divider then normal tabs + New Tab. Rows 34 high, radius 10, favicon 16. Preserve selectable right rail and floating/collapsed state. |
| Spaces & downloads | `lino/Core/Constants/ContainerConstants.swift`, `lino/Features/Sidebar/Views/BottomOption/ContainerSwitcher.swift`, `lino/Features/Sidebar/Views/SidebarView.swift` | Bottom chrome above rail inset 10: downloads, centered space indicators, New Space. Regular indicators 28×28, overflow inactive 12; active/hover state ease .15 s. Private replaces favorites with a labeled status and hides normal space controls. Downloads replaces the sidebar using a slide; at full progress push original rail 12% of its width, scale to .94, opacity .5. |
| Settings | `lino/App/LinoApp.swift`, `lino/Features/Settings/SettingsContentView.swift`, `Components/{SettingsCard,SettingsSection}.swift` | Separate window, default 980×640; rail 204 DIP, items spaced 2 with 10 horizontal rail inset. Five sections in order: General, Spaces, Passwords, Shortcuts, Search. Settings content card inset 6 on top/right/bottom, same radius as browser. Header 28 horizontal, 24 top, title 19 semibold, subtitle 12.5, rule below. Retain selected section. |

The wordmark is `lino/Assets/Catalogs/Assets.xcassets/lino-logo-plain.imageset/Lino Browser Logo.svg` (SHA-256 cfe78174d5a61af2612683b8734bb9ab3320fbbf4755ef7c5fda6307cd90ad07). The desktop icon is separate: `assets/lino-app-icon-1024.png` (73e5e7ce0a30b465cbc84d726dc54be58452958447dfd9fcfb5b29e8c9129e3d).

## Windows acceptance capture matrix (not yet executed here)

Use a fresh disposable profile and local deterministic pages for captures. Record revision, OS/build, WebView2/runtime, scale/DPR, physical client rectangle and theme. Capture the running native app, not XAML/stub rendering. Use a second window size and 150% scale to detect clipping. Keep results separate from references.

1. Light and dark empty home; compare brand mark, search, shortcut section and sidebar empty targets.
2. Navigate two local pages; capture dark active tab with back enabled and cloned page in a separate tab; test back/reload/forward and URL edit.
3. Show launcher over an active page: unfocused, results, keyboard selection, Escape; confirm page state retained.
4. Create and switch two Spaces with different emoji. Populate favorite/pinned/normal tabs; capture both normal and private rails, hidden rail and right rail.
5. Settings in both themes: General plus Spaces; open a second section, close and reopen. Verify focus, scrolling and title bar controls.
6. Capture maximized and restored; check native snap menu, caption hit regions, keyboard navigation, selected vs hovered tab contrast and readable high-DPI icons.

No pixel parity or Windows interaction test is claimed until matching native captures exist.

### Visual rejection from Windows 0.1.2

The user ran all five hands-on workflows successfully, but rejected the visual quality. Treat functionality as an accepted baseline, not evidence of visual parity. Recheck the same browsing page, toolbar menu, Search settings and Bookmarks library after the visual pass.

| Surface | What was observed in Windows | What must change in the next capture |
|---|---|---|
| Browser | Overall structure and palette follow Lino, but uniform boxed borders, fill-heavy empty targets and shallow text hierarchy make the rail and toolbar read as default desktop controls. | Show distinct shell/card surfaces with the original hierarchy and quieter boundaries. At rest retain readable tab labels; hover, selected and drag-over states must be visually distinct without clutter. |
| App menu | White icon gutter and separators under a dark palette, square popup and dense rows with an unrelated blue highlight. | Menu, icons/blank slots, separators, shortcuts and hover read as a single themed surface. Test both mouse and keyboard, and a submenu if available. |
| Search settings | Light system caption and white scrollbar against dark contents; providers appear as an uninterrupted compact text list. | Surface/caption/scrollbar follow the active theme; group headings, names and shortcuts separate visually, with aligned row actions and still-readable inactive labels. |
| Bookmarks library | Dark content beside a white rail with nearly invisible labels, plus an unstyled rectangular search field. | Light and dark windows use coherent title/rail/content contrast. Search and empty view use the same hierarchy and control vocabulary as Settings. |

Capture at rest and on hover in both themes. Verify actual native caption buttons still work and test at the user's normal Windows scaling before asking for the same visual comparison. Cross-compilation does not prove these checks.

### Floating chrome and native caption acceptance

Use a local high-contrast page with a visible click counter and a text field next to the edges under test. Record a short clip at 100% and 150% scale rather than only the end frame.

- With the rail collapsed, reveal it from both edges; with the right rail selected and the toolbar hidden, reveal the floating address bar. Confirm both surfaces appear above the webpage, respond to pointer clicks, and leave the webpage viewport and scroll position unchanged. When the surface closes, its former hit area must belong to the page again. Note the reveal delay and visible settling time.
- From the page text field, open the address bar with Ctrl+L and F6, edit without typing into the page, then press Escape. Return to the page and type and click once; check there is no extra text, click, or command. Open and close the launcher over the same page and repeat the focus check.
- Hover the custom maximize button and separately press Win+Z. Check the Windows 11 Snap Layout menu appears on hover, choose a layout, then restore by button and by dragging the title area. Working maximize alone does not pass this gate. Record window size and scale after restore.

### Downloads rail and contrast follow-up

- In the Windows acceptance screenshot, the title band echoes the entire page title, the toolbar is black against a white document, and rail labels/glyphs are barely distinguishable from the white rail. The native caption, toolbar, page and rail are four separately observable surfaces; verify light and dark chrome independently of the webpage's own colors. In the author's light reference the rail is visibly tinted and the card/toolbar do not abruptly flip themes.
- Use a neutral local document and GitHub (or a local white/dark surrogate), each in both app themes. Verify the current tab and title remain recognizable even when neither hovered nor keyboard-focused, and the white active-row label is applied only against its dark selected surface. Verify keyboard focus, deselection and hover are distinguishable at 100% and 150% scale. A computed contrast check on color tokens is not a substitute for capturing the correctly composed Windows surface.
- Open downloads via the rail button and Ctrl+J. Confirm that it occupies only the rail and that the current tab doesn't close, lose its place or change Space. At left placement the overlay slides in from the left, and from the right on right placement; the rail beneath pushes, scales and dims. With Windows animation effects disabled both paths are immediate. Tab and Shift+Tab must not land in an obscured Spaces control; use the bottom Spaces button or Esc to return. Repeat with a hidden rail, and verify no download panel appears in private browsing.
- Use a slow file served by a local HTTP fixture. Verify pause/resume/cancel and bounded progress/ETA updates even when the menu has focus. For a completed file check the type icon, metadata and Show in File Explorer selecting that exact file without launching it; Copy file path copies only the selected local path. Remove and Clear must confirm and retain files/active transfers. Verify a second Space’s result isolation even when filenames match. Check restart never renders an old active transfer as resumable. SQLite search/isolation and Windows cross-build are testable offline; pointer behavior, focus, materials and motion remain native Windows checks.
