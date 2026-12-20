using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lino.Windows;

// Native-caption tool windows only. The bounded left-rail extension never
// touches the custom browser frame or any WebView2 surface.
internal sealed class ToolWindowBackdrop(Window window, Grid layout)
{
    private const int SystemBackdropType = 38;
    private const int BackdropNone = 1, BackdropMica = 2;
    private const int DwmCompositionChanged = 0x031E;
    private HwndSource? source;
    private int appliedRailPixels = -1;

    internal static void Attach(Window window, Grid layout)
    {
        window.SetResourceReference(Control.BackgroundProperty, "LinoSurfaceWindow");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;
        var material = new ToolWindowBackdrop(window, layout);
        window.SourceInitialized += material.Start;
    }

    private void Start(object? sender, EventArgs e)
    {
        window.SourceInitialized -= Start;
        source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        if (source is null) return;
        source.AddHook(OnWindowMessage);
        layout.SizeChanged += OnSizeChanged;
        window.DpiChanged += OnDpiChanged;
        SystemParameters.StaticPropertyChanged += OnSystemPreferenceChanged;
        window.Closed += OnClosed;
        Refresh();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Refresh();
    private void OnDpiChanged(object sender, DpiChangedEventArgs e) => QueueRefresh();
    private void OnSystemPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) QueueRefresh();
    }

    private void QueueRefresh() =>
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Refresh(force: true)));

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == DwmCompositionChanged) QueueRefresh();
        return IntPtr.Zero;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemPreferenceChanged;
        window.DpiChanged -= OnDpiChanged;
        layout.SizeChanged -= OnSizeChanged;
        if (source is { IsDisposed: false } hwnd) hwnd.RemoveHook(OnWindowMessage);
        source = null;
    }

    private void Refresh(bool force = false)
    {
        if (source is not { IsDisposed: false, CompositionTarget: { } target } hwnd) return;
        int left = SystemParameters.HighContrast ? 0 :
            (int)Math.Ceiling(layout.ColumnDefinitions[0].Width.Value * VisualTreeHelper.GetDpi(window).DpiScaleX);
        if (!force && left == appliedRailPixels) return;
        if (left > 0 && DwmIsCompositionEnabled(out bool composited) >= 0 && composited)
        {
            int mica = BackdropMica;
            var margins = new Margins { Left = left };
            // Only expose the compositor if it accepted both requests. DWM
            // supplies the native material fallback when transparency is off.
            if (DwmSetWindowAttribute(hwnd.Handle, SystemBackdropType, ref mica, sizeof(int)) >= 0 &&
                DwmExtendFrameIntoClientArea(hwnd.Handle, ref margins) >= 0)
            {
                appliedRailPixels = left;
                target.BackgroundColor = Colors.Transparent;
                window.Background = Brushes.Transparent;
                return;
            }
        }
        appliedRailPixels = 0;
        window.SetResourceReference(Control.BackgroundProperty, "LinoSurfaceWindow");
        target.BackgroundColor = window.Background is SolidColorBrush fill ? fill.Color : SystemColors.WindowColor;
        int none = BackdropNone;
        var zero = new Margins();
        DwmSetWindowAttribute(hwnd.Handle, SystemBackdropType, ref none, sizeof(int));
        DwmExtendFrameIntoClientArea(hwnd.Handle, ref zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
