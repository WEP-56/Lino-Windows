# Windows native menu material

Lino uses the stock .NET Fluent WPF ContextMenu and MenuItem templates. Root
menus and stock submenus share an opaque light/dark flyout surface and edge.
Selection, keyboard navigation, scrolling, anchoring, accessibility, and
disabled-item handling stay with WPF. High contrast removes Lino's surface
aliases so the stock system theme supplies its own brushes.

## Why this is an opaque fallback, not Acrylic

The stock WPF ContextMenu constructs a private
[Popup with AllowsTransparency enabled](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/ContextMenu.cs).
This uses WPF's per-pixel transparent HWND path; its
[HwndSource documentation](https://learn.microsoft.com/dotnet/api/system.windows.interop.hwndsource.usesperpixelopacity)
notes that the system no longer draws that source's non-client area. Submenus
also use stock popup templates.

Windows 11's supported transient backdrop flag,
[DWMSBT_TRANSIENTWINDOW](https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type),
describes DWM's Desktop Acrylic material. It is not evidence that setting the
flag on a layered WPF menu displays Acrylic. WinUI 3 independently offers
[DesktopAcrylicBackdrop on transient UI](https://learn.microsoft.com/windows/apps/windows-app-sdk/system-backdrop-controller).
That API is not the stock WPF menu's backdrop API.

We therefore do not change the Popup HWND's extended styles, call undocumented
composition APIs, or make its face transparent. The opaque native Fluent fallback
is intentional; Explorer-equivalent blurred menu pixels are not claimed.
The Windows native chrome fixture checks stock template identity, actual popup
and submenu separation, opaque theme surface, readable foreground contrast and
Escape handling. It does not establish visual Acrylic parity.
