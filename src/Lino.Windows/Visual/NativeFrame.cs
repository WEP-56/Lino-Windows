using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Lino.Windows;

public partial class MainWindow
{
    private const int NcCalcSize=0x0083, NcHitTest=0x0084, NcMouseMove=0x00A0, NcMouseLeave=0x02A2;
    private const int HitCaption=2, HitMaxButton=9;
    private const uint MonitorNearest=2, PositionFrameChanged=0x20, PositionNoZOrder=0x04, PositionNoActivate=0x10;
    private const double CaptionBand = 40, CaptionControlReserve = 158;
    private static readonly WindowChrome FrameChrome = MakeFrameChrome();
    private double PopupCaptionInset => fullscreen ? 0 : Math.Max(0,CaptionBand-ShellGrid.Margin.Top);
    private static string? sharedAppearance;
    private IntPtr frameHandle;
    private NativeRect restoreFrame;
    private bool restoreFrameValid, videoFullscreen;

    private static WindowChrome MakeFrameChrome()
    {
        var chrome=new WindowChrome {
            CaptionHeight=CaptionBand-6,
            ResizeBorderThickness=new Thickness(6),
            // Zero glass disables the standard caption buttons. Lino draws its
            // own three controls, while the native hit-test supplies Snap.
            GlassFrameThickness=new Thickness(0),
            CornerRadius=new CornerRadius(8),
            UseAeroCaptionButtons=false
        };
        chrome.Freeze();
        return chrome;
    }

    private void BindFrame()
    {
        CaptionMark.Data=Mark.Data;
        CaptionLabel.Text=temporarySpaceWindow?L("Temporary Space","临时空间"):L("Private","隐私浏览");
        CaptionPrivateBadge.Visibility=privateMode?Visibility.Visible:Visibility.Collapsed;
        SetCaptionName(CaptionMinimizeButton,L("Minimize","最小化"));
        SetCaptionName(CaptionCloseButton,L("Close window","关闭窗口"));
        CaptionMinimizeButton.Click+=(_,_)=>SystemCommands.MinimizeWindow(this);
        CaptionCloseButton.Click+=(_,_)=>SystemCommands.CloseWindow(this);
        CaptionMaximizeButton.Click+=(_,_)=> {
            if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        };
        StateChanged+=(_,_)=>UpdateCaptionState();
        Deactivated+=(_,_)=>CaptionMaximizeButton.Tag=null;
        UpdateCaptionState();
    }

    private void InitNativeFrame()
    {
        frameHandle=new WindowInteropHelper(this).Handle;
        InstallFrameChrome();
        ApplyTheme();
    }

    private void InstallFrameChrome()
    {
        WindowChrome.SetWindowChrome(this,FrameChrome);
        if (HwndSource.FromHwnd(frameHandle) is not { } source) return;
        // HwndSource invokes the most recently added hook first. WindowChrome
        // otherwise answers HTCLIENT over the maximize button before our hook.
        source.RemoveHook(FrameMessage);
        source.AddHook(FrameMessage);
    }

    private static void SetCaptionName(Button b,string label)
    {
        AutomationProperties.SetName(b,label);
        b.ToolTip=label;
    }
    private void UpdateCaptionState()
    {
        bool maximized=WindowState==WindowState.Maximized;
        CaptionMaximizeGlyph.Text=maximized?"\uE923":"\uE922";
        SetCaptionName(CaptionMaximizeButton,maximized?L("Restore down","向下还原"):L("Maximize","最大化"));
    }

    private IntPtr FrameMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam,ref bool handled)
    {
        if(message==0x031E || message==0x02E0) // DWM composition or monitor DPI changed
            Dispatcher.BeginInvoke(new Action(()=>{ if(ready)ApplyFrameAppearance(IsDarkTheme()); }));
        if(fullscreen)return IntPtr.Zero;
        if(message==NcCalcSize && IsZoomed(hwnd) && lparam!=IntPtr.Zero && TryMonitor(hwnd,out var monitor)){
            // NCCALCSIZE starts with a RECT in both forms. Restrict the custom
            // client area to the current monitor work area, in physical pixels.
            // This removes the out-of-bounds resize margins of a maximized HWND
            // without rewriting WPF's min-size limits or the user's restore bounds.
            Marshal.StructureToPtr(monitor.Work,lparam,false);
            handled=true;
            return IntPtr.Zero;
        }
        if(message==NcHitTest&&CaptionMaximizeButton.IsLoaded&&CaptionMaximizeButton.ActualWidth>0){
            long packed=lparam.ToInt64();
            var screen=new Point(unchecked((short)packed),unchecked((short)(packed>>16)));
            if(ContainsScreen(CaptionMaximizeButton,screen)){
                // Returning HTMAXBUTTON allows Windows 11 to supply its own
                // Snap Layouts popup and native mouse maximize/restore.
                handled=true;
                return new IntPtr(HitMaxButton);
            }
            CaptionMaximizeButton.Tag=null;
            if(WindowState==WindowState.Maximized&&ContainsScreen(CaptionDragRegion,screen)
                && !IsCaptionClientAt(screen)){
                handled=true;
                return new IntPtr(HitCaption);
            }
        }else if(message==NcMouseMove && wparam.ToInt64()==HitMaxButton && CaptionMaximizeButton.Tag==null){
            CaptionMaximizeButton.Tag="SnapHover";
            var tracking=new MouseTracking{Size=Marshal.SizeOf<MouseTracking>(),Flags=0x12,Window=hwnd};
            TrackMouseEvent(ref tracking);
        }else if(message==NcMouseLeave)CaptionMaximizeButton.Tag=null;
        return IntPtr.Zero;
    }

    // Same inherited client marker WindowChrome uses in restored windows.
    // Hit-test this window's visual tree only (the floating Popup owns another HWND).
    private bool IsCaptionClientAt(Point screen) =>
        InputHitTest(PointFromScreen(screen)) is { } hit && WindowChrome.GetIsHitTestVisibleInChrome(hit);

    private static bool ContainsScreen(FrameworkElement element,Point physical)
    {
        if(!element.IsVisible || PresentationSource.FromVisual(element)==null)return false;
        var translated=element.PointFromScreen(physical);
        return new Rect(new Point(),element.RenderSize).Contains(translated);
    }

    private void RefreshContentFullscreen(string tabId)
    {
        // Re-read the live, selected renderer on the dispatcher; the callback payload
        // can be stale after a navigation, close, explicit exit or tab switch.
        if(!ready || Active?.Id.ToString()!=tabId || !Surface.TryReadSelectedContentFullscreen(tabId,out var contentFullscreen))return;
        if(contentFullscreen)SetFrameFullscreen(true,contentOwned:true);
        else if(videoFullscreen)SetFrameFullscreen(false,contentOwned:true);
    }

    private void ToggleFullScreen() => SetFrameFullscreen(!fullscreen,contentOwned:false,exitDocument:fullscreen);

    private void SetFrameFullscreen(bool enter,bool contentOwned,bool exitDocument=false)
    {
        if(frameHandle==IntPtr.Zero || enter==fullscreen)return;
        DismissDownloadsRail(moveFocus:false,immediate:true);
        CloseLauncher();
        if (enter)
        {
            if(!TryMonitor(frameHandle,out var monitor))return;
            priorState=WindowState;
            WindowState=WindowState.Normal;
            restoreFrameValid=GetWindowRect(frameHandle,out restoreFrame);
            fullscreen=true;
            videoFullscreen=contentOwned;
            WindowCaption.Visibility=Visibility.Collapsed;
            WindowChrome.SetWindowChrome(this,null);
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            ApplyFrameBounds(monitor.Bounds);
        }
        else
        {
            if(exitDocument && shownTab is { } id)_=Surface.ExitContentFullscreenAsync(id.ToString());
            WindowStyle=WindowStyle.SingleBorderWindow;
            ResizeMode=ResizeMode.CanResize;
            fullscreen=false;
            videoFullscreen=false;
            InstallFrameChrome();
            if(restoreFrameValid)ApplyFrameBounds(restoreFrame);
            WindowCaption.Visibility=Visibility.Visible;
            WindowState=priorState;
        }
        SetPageInsets();
        ApplyFrameAppearance(IsDarkTheme());
        ClampRail();
        Render();
    }
    private void ApplyFrameBounds(NativeRect r)=>SetWindowPos(frameHandle,IntPtr.Zero,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,PositionFrameChanged|PositionNoZOrder|PositionNoActivate);
    private void SetPageInsets()
    {
        // At small widths leave the address field usable rather than clipping it
        // into the real caption targets. The normal layout uses one shared band.
        bool railShown=settings.ShowSidebar&&!fullscreen;
        bool railOnRight=railShown&&settings.SidebarRight;
        double width=ActualWidth>0?ActualWidth:Width;
        bool stacked=DockedAddressVisible && width-(railShown?RailColumn.Width.Value:0)<426;
        ShellGrid.Margin=new Thickness(0,stacked?CaptionBand:0,0,0);
        bool overlay=PopupCaptionInset>0;
        Splitter.Margin=new Thickness(0,PopupCaptionInset,0,0);
        ToolbarDock.Margin=new Thickness(0,0,!stacked&&!railOnRight?CaptionControlReserve:0,0);
        UpdateAddressCapsuleInsets();
        double cardTop=fullscreen?0:DockedAddressVisible?CaptionBand:PopupCaptionInset;
        // A narrow material gutter and separate shadow differentiate the workspace.
        // Keep the actual native WebView2 surface rectangular.
        double inset=fullscreen||SystemParameters.HighContrast?0:5;
        Card.Margin=new Thickness(inset,cardTop+inset,inset,inset);
        PageSeam.Visibility=fullscreen||SystemParameters.HighContrast?Visibility.Collapsed:Visibility.Visible;
        ApplyBrowserMaterial(force:false);
        bool rightNeedsLowerHeader=overlay&&railOnRight&&!DockedAddressVisible;
        Rail.Margin=new Thickness(8,rightNeedsLowerHeader?CaptionBand:0,8,8);
        RailHeader.Margin=new Thickness(0,0,overlay&&railOnRight&&DockedAddressVisible?CaptionControlReserve:0,0);
        CaptionIdentity.Visibility=!fullscreen&&(stacked||!DockedAddressVisible&&(!railShown||railOnRight))?Visibility.Visible:Visibility.Collapsed;
        SizeFloatingRail();
    }

    private static bool IsDarkTheme()=>LinoTheme.IsDark;

    private void ApplyTheme()
    {
        if(!privateMode)sharedAppearance=settings.Theme;
        LinoTheme.Apply(sharedAppearance??settings.Theme);
        ApplyFrameAppearance(LinoTheme.IsDark);
    }
    private void ApplyFrameAppearance(bool dark)
    {
        if(frameHandle==IntPtr.Zero)return;
        int value=dark&&!SystemParameters.HighContrast?1:0;
        DwmSetWindowAttribute(frameHandle,20,ref value,4); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int corner=fullscreen?1:2;
        DwmSetWindowAttribute(frameHandle,33,ref corner,4); // DWMWA_WINDOW_CORNER_PREFERENCE

        // WPF automatic caption/glass stays disabled. Only explicit DWM
        // material extension exposes the shell backdrop.

        Color color;
        if (TryFindResource("LinoSurfaceWindow") is SolidColorBrush { Color.A:255 } role)
        {
            color=role.Color;
            BrowserFrame.SetResourceReference(Panel.BackgroundProperty,"LinoSurfaceWindow");
            SetResourceReference(BackgroundProperty,"LinoSurfaceWindow");
        }
        else
        {
            // Preserve contrast even if a theme supplies a transparent or
            // missing resource. Follow Lino's resolved mode, not wallpaper.
            color=SystemParameters.HighContrast?SystemColors.WindowColor:
                dark?Color.FromRgb(32,32,32):Color.FromRgb(243,243,243);
            var fallback=new SolidColorBrush(color);
            fallback.Freeze();
            BrowserFrame.Background=fallback;
            SetCurrentValue(BackgroundProperty,fallback);
        }
        if (HwndSource.FromHwnd(frameHandle)?.CompositionTarget is { } target)
            target.BackgroundColor=color;
        double inset=fullscreen||SystemParameters.HighContrast?0:5;
        double cardTop=fullscreen?0:DockedAddressVisible?CaptionBand:PopupCaptionInset;
        Card.Margin=new Thickness(inset,cardTop+inset,inset,inset);
        PageSeam.Visibility=fullscreen||SystemParameters.HighContrast?Visibility.Collapsed:Visibility.Visible;
        ApplyBrowserMaterial(force:true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorDetails { public int Size; public NativeRect Bounds,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking { public int Size; public uint Flags; public IntPtr Window; public uint HoverTime; }
    private static bool TryMonitor(IntPtr hwnd,out MonitorDetails info){
        info=new MonitorDetails{Size=Marshal.SizeOf<MonitorDetails>()};
        var monitor=MonitorFromWindow(hwnd,MonitorNearest);
        return monitor!=IntPtr.Zero&&GetMonitorInfo(monitor,ref info);
    }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorDetails info);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool TrackMouseEvent(ref MouseTracking t);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
}
