using System.Windows;
using System.Windows.Controls.Primitives;

namespace Lino.Windows;

/// <summary>Placement for the toolbar menu and the browser-owned address suggestions.</summary>
public static class LinoPopupChrome
{
    // The flyout is a real opaque, rounded WPF surface, not an assumed shadow inset.
    private const double AnchorGap = 5;

    internal static CustomPopupPlacement[] Lead(Size popup,Size target,Point offset) =>
    [
        new(new Point(offset.X,target.Height+AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal),
        new(new Point(offset.X,-popup.Height-AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal)
    ];

    public static CustomPopupPlacement[] Trail(Size popup,Size target,Point offset) =>
    [
        new(new Point(target.Width-popup.Width+offset.X,target.Height+AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal),
        new(new Point(target.Width-popup.Width+offset.X,-popup.Height-AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal)
    ];
}
