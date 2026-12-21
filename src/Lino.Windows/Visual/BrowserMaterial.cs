using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lino.Windows;

public partial class MainWindow
{
    private (int Left,int Right,int Top,int Bottom,bool Solid)? lastMaterial;
    private void ApplyBrowserMaterial(bool force)
    {
        if (frameHandle==IntPtr.Zero ||
            HwndSource.FromHwnd(frameHandle)?.CompositionTarget is not { } target) return;
        var dpi=VisualTreeHelper.GetDpi(this);
        bool solid=fullscreen||SystemParameters.HighContrast||
            !OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        double rail=EffectiveSidebar&&!fullscreen ? RailColumn.Width.Value+GutterColumn.Width.Value : 0;
        var entry=(Left:(int)Math.Ceiling((Card.Margin.Left+(settings.SidebarRight?0:rail))*dpi.DpiScaleX),
            Right:(int)Math.Ceiling((Card.Margin.Right+(settings.SidebarRight?rail:0))*dpi.DpiScaleX),
            Top:(int)Math.Ceiling((ShellGrid.Margin.Top+Card.Margin.Top)*dpi.DpiScaleY),
            Bottom:(int)Math.Ceiling(Card.Margin.Bottom*dpi.DpiScaleY),Solid:solid);
        if (!force && lastMaterial==entry) return;
        lastMaterial=entry;
        // Only the exposed chrome and narrow workspace gutter are glass. Keep
        // WindowChrome's native hit testing / single caption owner unchanged.
        if (!solid && DwmIsCompositionEnabled(out bool composed)>=0 && composed)
        {
            int mica=2;
            var margins=new MaterialMargins { Left=entry.Left, Right=entry.Right, Top=entry.Top, Bottom=entry.Bottom };
            if (DwmSetWindowAttribute(frameHandle,38,ref mica,sizeof(int))>=0 &&
                DwmExtendFrameIntoClientArea(frameHandle,ref margins)>=0)
            {
                target.BackgroundColor=Colors.Transparent;
                BrowserFrame.Background=Brushes.Transparent;
                Background=Brushes.Transparent;
                return;
            }
        }
        BrowserFrame.SetResourceReference(Panel.BackgroundProperty,"LinoSurfaceWindow");
        SetResourceReference(BackgroundProperty,"LinoSurfaceWindow");
        target.BackgroundColor=Background is SolidColorBrush fill ? fill.Color : SystemColors.WindowColor;
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            int none=1;
            var zero=new MaterialMargins();
            DwmSetWindowAttribute(frameHandle,38,ref none,sizeof(int));
            DwmExtendFrameIntoClientArea(frameHandle,ref zero);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MaterialMargins { public int Left,Right,Top,Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref MaterialMargins margins);
}
