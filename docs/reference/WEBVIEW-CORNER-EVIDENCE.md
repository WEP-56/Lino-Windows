# WebView workspace corners: native rendering feasibility (2026-12-21)

## Problem

The previous native WebView2 HWND used an eight-DIP GDI window region. It clips content and input correctly, but its binary edge does not match the antialiased WPF Card and independent PageSeam shadow. The owner observed a dotted/thin curve on a real laptop. Do not treat a correct HRGN or a WPF Border over HWND airspace as antialiasing.

## Actual hosted pixel evidence

All samples use the pinned WebView2 SDK 1.0.4402.50 on disposable interactive Windows hosted runners. Each 24×24 crop captures only the foreground fixture's own pixels: a flat red native webpage against a cyan WPF background. No existing browser profile, third-party page, or local machine execution is involved.

| Native architecture | Hosted proof | Measured corner result |
| --- | --- | --- |
| DirectComposition native RootVisualTarget with rounded rectangle clip, HARD vs SOFT | [50735255860 / 156558008116](https://github.com/WEP-56/Lino-Windows/actions/runs/50735255860/job/156558008116) | Both pure red/cyan, **0** partially blended pixels. |
| Same DComp clip with explicit SOFT on parent and browser leaf plus LINEAR bitmap interpolation | [50736189825 / 156560883093](https://github.com/WEP-56/Lino-Windows/actions/runs/50736189825/job/156560883093) | HARD and SOFT each 560 pure red, 16 pure cyan; **0** blended pixels. |
| Windows.UI.Composition desktop target, native browser ContainerVisual, RoundedRectangleGeometry/GeometricClip | [50736189825 / 156560882839](https://github.com/WEP-56/Lino-Windows/actions/runs/50736189825/job/156560882839) | Same binary 560 red/16 cyan in both modes; **0** blended pixels. |
| Native LayerVisual flattening of the browser subtree with the same geometric clip | [50736601561 / 156562153957](https://github.com/WEP-56/Lino-Windows/actions/runs/50736601561/job/156562153957) | Same binary 560 red/16 cyan; **0** blended pixels. The same-run ordinary WPF rounded red Border control produced **12** partially blended pixels and many intermediate RGB values before it was removed. This proves the readback can see AA. |

These were real geometric clips: the native page was cut out, and the cyan background showed through. They were not a flat rectangular page or a failed capture. The hosted compositor's output nevertheless had only the two endpoint colors. The WPF positive control confirms this is not a pixel sampler unable to measure smoothness. This is a negative result on the tested hosted runtime/display path, not a universal guarantee that every local GPU/runtime behaves identically. The tests correctly stopped at the failed AA gate; input, drag, media, DRM and other direct-host parity have **not** been established.

Artifacts named directcomposition-owned-corners contain only owned corner pixel crops; logs include full RGB inventories and an edge matrix. The fixture lives in tests/Lino.DirectComposition.WindowsSmoke and its manual-dispatch workflow is .github/workflows/windows-directcomposition-corners.yml. No experimental backend is enabled in shipping Lino.

## Architecture and preservation boundaries

- HWND hosting handles the ordinary platform input path. Direct visual hosting accepts a true IDCompositionVisual/Windows.UI.Composition visual, but delegates spatial input, focus/accelerators, drag/drop, geometry and lifecycle integration to the app. Lino's existing normal and managed browser lifetimes, named-pipe Agent scope, tab drag, native menu and media are currently tied to the WPF HWND WebView2 path. A migration cannot be called parity merely because a visual displays a page. [Microsoft: windowed vs visual hosting](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/windowed-vs-visual-hosting), [RootVisualTarget](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2compositioncontroller.rootvisualtarget?view=webview2-dotnet-1.0.3800.47).
- The official WPF WebView2CompositionControl can accept WPF clipping, but its projected WPF Image is fed via GraphicsCaptureSession. Microsoft explicitly documents lower possible frame rates and failure to play/display DRM protected media. Turning it into the universal browser surface would knowingly sacrifice supported behavior. Consider only as a separate, explicit experimental renderer with an honest compatibility warning; no user media or drag guarantee. [Microsoft WPF spec](https://github.com/MicrosoftEdge/WebView2Feedback/blob/main/specs/WPF_WebView2CompositionControl.md), [current API remarks](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.wpf.webview2compositioncontrol?view=webview2-dotnet-1.0.4191.47).
- A CompositionMaskBrush is a brush for a SpriteVisual. Its mask is a surface brush and its source is another brush, not a live arbitrary browser ContainerVisual. To mask WebView2's full live visual tree with that route it would be necessary to redirect the subtree into a CompositionVisualSurface or another intermediate surface. That is different from antialiasing the native direct clip, and protected video/overlay compatibility and cost are not documented as preserved. LayerVisual's native flattening already failed the actual edge test above. No supported non-capture mask that takes the existing WebView2 visual tree as a direct source and guarantees media parity was identified. [Microsoft CompositionMaskBrush](https://learn.microsoft.com/uwp/api/windows.ui.composition.compositionmaskbrush), [CompositionVisualSurface](https://learn.microsoft.com/uwp/api/windows.ui.composition.compositionvisualsurface), [LayerVisual](https://learn.microsoft.com/en-us/uwp/api/windows.ui.composition.layervisual?view=winrt-28000).

## Separate official WPF capture renderer: affirmative visual feasibility

The first isolated capture-control probe [50737124005 / 156563774440](https://github.com/WEP-56/Lino-Windows/actions/runs/50737124005/job/156563774440) failed at startup because the plain net10.0-windows target did not supply Microsoft.Windows.SDK.NET 10.0.17763.10. The documented .NET Windows-versioned target (net10.0-windows10.0.17763.0) supplies the required WinRT projection. This adjustment was made only to the isolated fixture, not the production project. [Microsoft's WinRT desktop target guidance](https://learn.microsoft.com/windows/apps/desktop/modernize/winrt-apis-desktop-apps), [WebView2 team acknowledged workaround](https://github.com/MicrosoftEdge/WebView2Feedback/issues/5436).

The actual official WPF WebView2CompositionControl, with UseLayoutRounding=false and WPF rounded geometry, then passed [50737327453 / 156564417295](https://github.com/WEP-56/Lino-Windows/actions/runs/50737327453/job/156564417295) on commit e30589b:

- Red/cyan crop: **12** blended edge pixels, matching the ordinary WPF positive-control RGB inventory.
- White/black crop: **12** blended pixels; after changing native window width: **12**. No fake border or HTML background matching was used.
- Trusted physical click and native keyboard input succeeded.
- Owned unprotected WebM decoded and played. **9/9** physically composited color samples matched the paused same-origin decoded video frame; this proves the capture image was not an empty video placeholder.
- Native unprotected PiP entry/exit and content fullscreen entry/exit succeeded.

This is a real smooth-corner option in an isolated test. The documentation still explicitly warns of protected-content/DRM playback failure and possible lower frame rates; decoded-frame counts do not measure compositor-presented FPS. Full Lino integration (Spaces and managed proxy lifetime, cross-window drag, Agent, accessibility, multiple simultaneous tabs, native menu behavior, actual laptop graphics behavior) is not verified. None of this backend is enabled in shipping Lino. If considered, expose it as an explicit opt-in choice only, with a restart/fallback to the existing native renderer, and do not claim full parity.

## Owner decision: square native workspace (2026-12-21)

The owner chose to remove webpage rounding rather than trade media compatibility and frame rate for capture-based rendering. Lino retains the stock WPF HWND WebView2 control and the independent PageSeam shadow. When the real WebView is visible, Card, PageSeam and Find junction are all square; the custom GDI region and its lifecycle callbacks are removed. The WPF-only Home/error surfaces retain genuinely rendered eight-DIP rounding, subject to fullscreen and high-contrast square fallback. The external native window corners are unaffected.

The production workspace fixture now asserts stock native control identity, no custom HRGN, all four actual outer corner colors and native hit targets, consistent frame and shadow geometry, Find, resize, fullscreen, tab switching and return to WPF-only Home. Hosted validation of this resolution is pending. The isolated composition evidence remains a technical record; neither backend nor optional renderer settings ship.