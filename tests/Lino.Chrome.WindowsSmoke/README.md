# Windows chrome acceptance

From a Windows 11 interactive desktop with the project's .NET SDK:

```powershell
dotnet run -c Release --project tests/Lino.Chrome.WindowsSmoke
```

It opens the production Lino WPF shell with an in-memory private session and synthetic empty window. It does not launch an existing browser, change default apps, access the network or inject desktop-wide input. It tests the native drag/resize hit codes, caption button order and accessibility actions, maximize work-area geometry, F11 fullscreen and exit in both restored and maximized states, and final close. Light → Dark → Light resolves the real WPF shell and address-bar brushes at each step and checks 4.5:1 normal-text contrast. It prints pass/fail assertions; a cross-build does not count as a Windows run.

Physical input and screenshot checks, on the actual app:

1. Drag the empty title strip and double-click it to maximize/restore. Right-click the strip or press Alt+Space to check the real system menu. Drag each edge and corner. Confirm min/max/close do not drag the window.
2. Windows 11 with Snap Layouts enabled: hover maximize and select a snap layout, then repeat via Win+Z. Do not count the HTMAXBUTTON probe as confirmation of the visible flyout. At narrow width, ensure content, title drag region and controls don't collide.
3. Drag the window to a differently scaled monitor (100% → 150%/200%) or change Windows scale using Settings. Check that controls remain aligned, hit targets remain correct and maximize respects the taskbar position. Repeat with sidebar left and right.
4. F11 from a restored and a maximized window: visible edge-to-edge page, no leftover caption/rail padding, F11 restores the former placement. Repeat by entering/exiting site HTML fullscreen via a trusted local fixture.
5. Use Windows Snipping Tool to capture the app rectangle only (not other windows or desktop content) in light/dark, launcher over a loaded neutral page, and maximized with Snap menu. Record Windows version, DPI and commit. Use a clean fixture profile with no personal tabs, URLs or credentials.


### Real HTML fullscreen

```powershell
dotnet run -c Release --project tests/Lino.Chrome.WindowsSmoke -- --content-fullscreen
```

This optional interactive check opens one loopback fixture in the production shell's temporary private profile. Click the on-page **Enter page fullscreen** button as prompted; no test grants or synthesizes browser user activation. It checks that F11 exits both fullscreen layers, that a page leaving fullscreen does not dismiss F11's independently opened window, and that switching away exits the departing document without leaving the next tab full-screen. The F11 command is sent through the scope-local WPF routed test helper, not injected into the desktop; physical keys and window appearance still need Windows review.

The fixed document-exit script also has an offline DOM-double check:
```text
node tests/Lino.Chrome.WindowsSmoke/fullscreen-script.check.mjs
```

### Find in page

```powershell
dotnet run -c Release --project tests/Lino.Chrome.WindowsSmoke -- --find-in-page
```

The fixture loads loopback text in the production shell and opens the same Find command as Ctrl+F. It checks live matches without Enter, the Up/Down and Enter commands, no-match/empty states and Escape. The mode uses actual WebView2 matching and simulated, scope-local WPF key events; it does not verify physical keyboard delivery or screen-reader behavior.
