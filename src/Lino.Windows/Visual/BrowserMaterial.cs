using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Lino.Windows;

public partial class MainWindow
{
    private bool? lastMaterialRequest;

    private bool CanUseBrowserMaterial()=>!fullscreen&&!SystemParameters.HighContrast&&
        OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)&&
        DwmIsCompositionEnabled(out bool composed)>=0&&composed;

    private void ApplyBrowserMaterial(bool force)
    {
        if(frameHandle==IntPtr.Zero||HwndSource.FromHwnd(frameHandle)?.CompositionTarget is not {} target)return;
        bool requested=CanUseBrowserMaterial();
        if(!force&&lastMaterialRequest==requested)return;
        lastMaterialRequest=requested;
        // The custom frame's WPF WindowChrome and DWM agree on whole-client
        // glass. No separate partial margin calculation or custom region.
        // WPF Gallery uses this full-frame model; our WebView and PageSeam
        // remain separate opaque content and unchanged.
        if(!fullscreen)SetBrowserFrameChrome(requested);
        if(requested)
        {
            int mica=2; // DWMSBT_MAINWINDOW: standard Windows Mica, softer than Mica Alt.
            var full=new MaterialMargins{Left=-1,Right=-1,Top=-1,Bottom=-1};
            if(DwmSetWindowAttribute(frameHandle,38,ref mica,sizeof(int))>=0&&
                DwmExtendFrameIntoClientArea(frameHandle,ref full)>=0)
            {
                target.BackgroundColor=Colors.Transparent;
                BrowserFrame.Background=Brushes.Transparent;
                Background=Brushes.Transparent;
                return; // DWM itself follows the user's transparency policy.
            }
        }
        // Keep opaque fallback if OS/composition/backdrop request is
        // unsupported, in fullscreen, or using high contrast.
        if(!fullscreen)SetBrowserFrameChrome(material:false);
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            int none=1;
            var zero=new MaterialMargins();
            DwmSetWindowAttribute(frameHandle,38,ref none,sizeof(int));
            DwmExtendFrameIntoClientArea(frameHandle,ref zero);
        }
        if(TryFindResource("LinoSurfaceWindow") is SolidColorBrush {Color.A:255} role)
        {
            BrowserFrame.SetResourceReference(Panel.BackgroundProperty,"LinoSurfaceWindow");
            SetResourceReference(BackgroundProperty,"LinoSurfaceWindow");
            target.BackgroundColor=role.Color;
        }
        else
        {
            var color=SystemParameters.HighContrast?SystemColors.WindowColor:
                IsDarkTheme()?Color.FromRgb(32,32,32):Color.FromRgb(243,243,243);
            var fallback=new SolidColorBrush(color);fallback.Freeze();
            BrowserFrame.Background=fallback;
            SetCurrentValue(BackgroundProperty,fallback);
            target.BackgroundColor=color;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MaterialMargins { public int Left,Right,Top,Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref MaterialMargins margins);
}
