# Lino Windows: reference-driven design pass

0.1.3 is not the visual acceptance baseline. The owner supplied five macOS references showing the browser, Space editor, Agent settings, anchored proxy chooser, and nested proxy form. Use each to learn the system, not just to patch the controls visible in an image. The references are not a list of Windows features to copy; only real implemented features get controls.

## What makes the original feel coherent

- **Surfaces, not wireframes.** The rail and page are separated by fill and inset depth, the omnibox reads as a shallow recess, and floating panels lift away from the surface beneath. Do not outline every card or input. Retain outlines where they communicate focus, drag targets, system high contrast, or are needed for a raised surface edge. Section separators are quiet and infrequent.
- **A repeatable geometry.** Rounded small actions and inputs, medium rows, and progressively larger rounded panels. Rows align labels and supporting text at the leading edge, and align actions at the trailing edge. Use rhythm and whitespace to group before adding a line. Keep legible type and color at Windows display scaling. Keep familiar right-hand Windows caption controls, drag and Snap.
- **An anchored hierarchy.** Settings is calm when nothing is selected; it should not look like a custom app around a stock list. The Space form has a heading, context, ordered rows and a stable footer. Anchored menus and nested choices look related and preserve position. Errors, empty lists, dialogs, and library pages use the same rules as the obvious landing surfaces.
- **Motion confirms the action.** Use quick feedback on hover, focus, and press; gently reveal attached menus, floating controls, launcher suggestions and section changes. Use shared durations/easing, not one-off storyboards. Don't move the page HWND or clickable region during playback, dragging or keyboard entry. Reduced motion stays usable and high contrast remains system-driven. A static palette match does not establish motion fidelity.

## Acceptance coverage

Compare the actual native Windows window in light and dark, at rest and interacting: browser rail and address bar, Home and launcher, anchored toolbar and tab menus with a child menu, Settings including a settings/control row, Space editor, proxy chooser/editor, Library, Downloads, and the onboarding/empty/error states. Record separately what is verified by code/compiled fixtures and what needs Windows captures. Do not send another build for visual review until the shared treatment is integrated across the product and the previously accepted five workflows are regression-checked where possible.
