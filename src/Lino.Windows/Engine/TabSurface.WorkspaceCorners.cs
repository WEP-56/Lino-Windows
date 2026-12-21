using System.Windows;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    // Opt in only from the actual framed browser workspace, not unrelated
    // native WebView2 probe windows or standalone engine clients.
    public static readonly DependencyProperty WorkspaceCornerRadiusProperty=DependencyProperty.Register(
        nameof(WorkspaceCornerRadius),typeof(double),typeof(TabSurface),
        new PropertyMetadata(0d,WorkspaceCornersChanged),value=>value is double r && double.IsFinite(r)&&r>=0&&r<=32);
    public double WorkspaceCornerRadius
    {
        get=>(double)GetValue(WorkspaceCornerRadiusProperty);
        set=>SetValue(WorkspaceCornerRadiusProperty,value);
    }
    public static readonly DependencyProperty WorkspaceSquareTopProperty=DependencyProperty.Register(
        nameof(WorkspaceSquareTop),typeof(bool),typeof(TabSurface),new PropertyMetadata(false,WorkspaceCornersChanged));
    public bool WorkspaceSquareTop
    {
        get=>(bool)GetValue(WorkspaceSquareTopProperty);
        set=>SetValue(WorkspaceSquareTopProperty,value);
    }

    private static void WorkspaceCornersChanged(DependencyObject sender,DependencyPropertyChangedEventArgs e)
    {
        var surface=(TabSurface)sender;
        foreach(var page in surface.pages.Values)surface.ApplyWorkspaceCorners(page);
    }

    private void ApplyWorkspaceCorners(Page page)=>page.View.SetWorkspaceCorners(WorkspaceCornerRadius,WorkspaceSquareTop);
}
