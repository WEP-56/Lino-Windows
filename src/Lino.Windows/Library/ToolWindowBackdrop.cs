using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lino.Windows;

// All native-caption auxiliary windows can expose the system's own material;
// opaque content surfaces remain opaque, including any tools with their own cards.
internal sealed class ToolWindowBackdrop(Window window)
{
    private HwndSource? source;

    internal static void Attach(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty,"LinoSurfaceWindow");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)) return;
        var material=new ToolWindowBackdrop(window);
        window.SourceInitialized+=material.Start;
    }

    private void Start(object? sender,EventArgs e)
    {
        window.SourceInitialized-=Start;
        source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        if (source is null) return;
        source.AddHook(OnWindowMessage);
        SystemParameters.StaticPropertyChanged+=OnSystemPreferenceChanged;
        window.Closed+=OnClosed;
        Refresh();
    }

    private void OnSystemPreferenceChanged(object? sender,PropertyChangedEventArgs e)
    {
        if (e.PropertyName==nameof(SystemParameters.HighContrast)) QueueRefresh();
    }

    private void QueueRefresh()=>window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(Refresh));

    private IntPtr OnWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if (message==0x031E) QueueRefresh(); // composition status changed
        return IntPtr.Zero;
    }

    private void OnClosed(object? sender,EventArgs e)
    {
        SystemParameters.StaticPropertyChanged-=OnSystemPreferenceChanged;
        if (source is { IsDisposed:false } hwnd) hwnd.RemoveHook(OnWindowMessage);
        source=null;
    }

    private void Refresh()
    {
        if (source is not { IsDisposed:false, CompositionTarget:{ } target } hwnd) return;
        if (!SystemParameters.HighContrast && DwmIsCompositionEnabled(out bool composed)>=0 && composed)
        {
            int mica=2;
            // Native caption, no WebView HWND: an entire client sheet is safe.
            // DWM selects the opaque fallback when system transparency is off.
            var full=new Margins { Left=-1,Right=-1,Top=-1,Bottom=-1 };
            if (DwmSetWindowAttribute(hwnd.Handle,38,ref mica,sizeof(int))>=0 &&
                DwmExtendFrameIntoClientArea(hwnd.Handle,ref full)>=0)
            {
                target.BackgroundColor=Colors.Transparent;
                window.Background=Brushes.Transparent;
                return;
            }
        }
        window.SetResourceReference(Control.BackgroundProperty,"LinoSurfaceWindow");
        target.BackgroundColor=window.Background is SolidColorBrush fallback?fallback.Color:SystemColors.WindowColor;
        int none=1;
        var zero=new Margins();
        DwmSetWindowAttribute(hwnd.Handle,38,ref none,sizeof(int));
        DwmExtendFrameIntoClientArea(hwnd.Handle,ref zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left,Right,Top,Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
}
