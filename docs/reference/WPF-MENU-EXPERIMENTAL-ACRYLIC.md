# Retired experimental menu Acrylic (historical)

The optional dual-HWND menu material experiment from v0.1.14 has been **removed**. The user's physical Windows 11 laptop showed only a brighter opaque menu, not live transparency. The settings switch and production companion-window class are removed; the former serialized preference is retained only as an ignored compatibility field. Existing settings databases with that value enabled do not activate anything.

Lino-owned WPF ContextMenus and their original native submenus use the stock Fluent opaque raised surface, native keyboard/focus, accessibility and dismissal. The existing contrast/theme resource handling is retained. WebView2/webpage and operating-system menus are unchanged.

The historical native companion probe had verified input and cleanup, but hosted RGB patches stayed constant. New isolated single-composition and genuine WinUI MenuFlyout probes also did **not** establish actual underlying transmission. See [single-composition feasibility](WPF-MENU-SINGLE-COMPOSITION.md). No fake transparent brush, companion window, screen capture, new WinUI runtime dependency or claim of real menu transparency is shipped.

The manual hosted workflow `windows-menu-acrylic.yml` now tests the stock fallback against an actual old enabled settings database: no experimental settings switch, opaque native root and submenu, no companion HWND, real input/actions/Escape and UIA semantics. Historical compositor probe source is retained only as a technical reference, not a production feature or success criterion.
