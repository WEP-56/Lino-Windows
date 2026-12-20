using System.Windows;
using System.Windows.Controls.Primitives;

namespace Lino.Windows;

/// <summary>Placement for the toolbar menu and the browser-owned address suggestions.</summary>
public static class LinoPopupChrome
{
    // The address suggestion overlay may include its own outer insets. The
    // stock Fluent context menu starts at the popup edge, without those insets.
    private const double ShadowInset = 20;
    private const double TopInset = 14;
    private const double BottomInset = 22;
    private const double AnchorGap = 5;

    internal static CustomPopupPlacement[] Lead(Size popup,Size target,Point offset) =>
    [
        new(new Point(-ShadowInset+offset.X,target.Height+AnchorGap-TopInset+offset.Y),PopupPrimaryAxis.Horizontal),
        new(new Point(-ShadowInset+offset.X,-popup.Height+BottomInset-AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal)
    ];

    public static CustomPopupPlacement[] Trail(Size popup,Size target,Point offset) =>
    [
        new(new Point(target.Width-popup.Width+offset.X,target.Height+AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal),
        new(new Point(target.Width-popup.Width+offset.X,-popup.Height-AnchorGap+offset.Y),PopupPrimaryAxis.Horizontal)
    ];
}
