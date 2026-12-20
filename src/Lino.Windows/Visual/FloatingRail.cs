using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lino.Windows;

public partial class MainWindow
{
    private readonly DispatcherTimer railHover=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(45)};
    private Popup? floatingRail;
    private Grid? floatingRailHost;
    private Border? floatingRailCard;
    private bool railKeyboardMode,railGripDragging,railSuppressEdge;
    private long? enteredRailAt,leftRailAt;
    private double railWidth,railDragStartWidth,railDragPixel,railDragScale=1;
    private IInputElement? beforeRailFocus;
    private bool FloatingRailOpen=>floatingRail?.IsOpen==true;

    private void AttachFloatingRail()
    {
        CaptionSidebarPreview.Content=Glyph("Sidebar",20,"Secondary");
        CaptionSidebarPreview.Click+=(_,_)=>ToggleFloatingRail();
        CaptionSidebarPreview.ToolTip=L("Preview sidebar","临时打开侧栏");
        AutomationProperties.SetName(CaptionSidebarPreview,L("Preview sidebar","临时打开侧栏"));
        railHover.Tick+=(_,_)=>{PollFloatingAddress();PollFloatingRail();};
        ShellGrid.SizeChanged+=(_,_)=>SizeFloatingAddress();
        Activated+=(_,_)=>UpdateRailMonitoring();
        Deactivated+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            // Popup keyboard focus may not have the browser HWND marked active.
            if(!IsActive&&!RailPane.IsKeyboardFocusWithin&&!Toolbar.IsKeyboardFocusWithin&&Mouse.Captured is not System.Windows.Controls.ContextMenu){
                CloseFloatingAddress();CloseFloatingRail();
                UpdateRailMonitoring();
            }
        }));
        StateChanged+=(_,_)=>UpdateRailMonitoring();
        Closed+=(_,_)=>{railHover.Stop();CloseFloatingAddress();CloseFloatingRail();};
    }

    private bool AllowFloatingRail=>ready&&!settings.ShowSidebar&&!fullscreen&&WindowState!=WindowState.Minimized;
    private void UpdateRailMonitoring()
    {
        if(!AllowFloatingRail){enteredRailAt=null;leftRailAt=null;CloseFloatingRail();}
        if(!AllowFloatingAddress){enteredAddressAt=null;leftAddressAt=null;CloseFloatingAddress();}
        if((IsActive&&(AllowFloatingRail||AllowFloatingAddress))||FloatingRailOpen||FloatingAddressOpen)railHover.Start();
        else railHover.Stop();
    }

    private void ToggleFloatingRail()
    {
        if(FloatingRailOpen){CloseFloatingRail(restoreFocus:true);return;}
        if(settings.ShowSidebar){
            var item=TabList.Children.OfType<Button>().FirstOrDefault();
            item?.Focus();
            return;
        }
        OpenFloatingRail(focus:true);
    }

    private bool OpenFloatingRail(bool focus)
    {
        if(!AllowFloatingRail)return false;
        if(FloatingRailOpen){
            if(focus){railKeyboardMode=true;FocusFloatingRail();}
            return true;
        }
        if(ShellGrid.ActualWidth<=0||ShellGrid.ActualHeight<=0)return false;
        CloseFloatingAddress();
        beforeRailFocus=focus?Keyboard.FocusedElement:null;
        railKeyboardMode=focus;leftRailAt=null;enteredRailAt=null;
        railWidth=RailPeekPolicy.Width(settings.SidebarWidth,ShellGrid.ActualWidth);
        floatingRailHost=new Grid();
        KeyboardNavigation.SetTabNavigation(floatingRailHost,KeyboardNavigationMode.Continue);
        var panel=floatingRailHost;
        panel.PreviewKeyDown+=(_,e)=>{
            railKeyboardMode=true;
            if(DispatchShortcut(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers,false))e.Handled=true;
        };
        panel.PreviewMouseDown+=(_,_)=>railKeyboardMode=false;
        panel.Children.Add(CreateFloatingGrip());
        floatingRailCard=new Border{Child=panel};
        floatingRailCard.SetResourceReference(Border.CornerRadiusProperty,"LinoRadiusCard");
        floatingRailCard.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceRaised");
        if(SystemParameters.HighContrast){
            floatingRailCard.BorderThickness=new Thickness(1);
            floatingRailCard.SetResourceReference(Border.BorderBrushProperty,"LinoSeparator");
        }
        floatingRail=new Popup{
            AllowsTransparency=true,StaysOpen=true,PlacementTarget=ShellGrid,Placement=PlacementMode.Custom,
            Child=floatingRailCard,PopupAnimation=PopupAnimation.None,
            CustomPopupPlacementCallback=(size,target,offset)=>[new(new Point(RailPeekPolicy.X(target.Width,size.Width,settings.SidebarRight),RailPeekPolicy.Inset+PopupCaptionInset),PopupPrimaryAxis.None)]
        };
        ShellGrid.Children.Remove(RailPane);
        panel.Children.Insert(0,RailPane);
        RailPane.Visibility=Visibility.Visible;
        SizeFloatingRail();
        floatingRail.IsOpen=true;
        if(LinoMotion.Enabled){
            var movement=new TranslateTransform();
            floatingRailCard.RenderTransform=movement;
            movement.BeginAnimation(TranslateTransform.XProperty,LinoMotion.Tween(settings.SidebarRight?8:-8,0,LinoMotion.Reveal));
            LinoMotion.RevealOpacity(floatingRailCard,.45,LinoMotion.Control);
        }
        UpdateRailMonitoring();
        if(focus)FocusFloatingRail();
        return true;
    }

    private void FocusFloatingRail()=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
        if(!FloatingRailOpen||!railKeyboardMode||downloadsOpen)return;
        var button=RailHeaderLeft.Children.OfType<Button>().FirstOrDefault()??TabList.Children.OfType<Button>().FirstOrDefault();
        button?.Focus();
    }));

    private bool CloseFloatingRail(bool restoreFocus=false)
    {
        if(floatingRail==null)return false;
        // Drops, context menus and links outside the panel resume immediately.
        // Do not leave a fading hit-testable transparent HWND on top of a web page.
        DismissDownloadsRail(moveFocus:false,immediate:true);
        var focus=beforeRailFocus;
        bool wasKeyboardFocus=RailPane.IsKeyboardFocusWithin;
        floatingRail.IsOpen=false;
        floatingRailHost?.Children.Remove(RailPane);
        ShellGrid.Children.Add(RailPane);
        RailPane.Visibility=settings.ShowSidebar&&!fullscreen?Visibility.Visible:Visibility.Collapsed;
        floatingRail.Child=null;floatingRail=null;floatingRailHost=null;floatingRailCard=null;
        railGripDragging=false;railSuppressEdge=true;railKeyboardMode=false;beforeRailFocus=null;leftRailAt=null;enteredRailAt=null;
        if(restoreFocus&&wasKeyboardFocus){
            if(focus is UIElement {IsVisible:true,IsEnabled:true})Keyboard.Focus(focus);
            else if(CaptionSidebarPreview.IsVisible)CaptionSidebarPreview.Focus();
            else if(AddressDisplay.IsVisible)AddressDisplay.Focus();
        }
        return true;
    }

    private void SizeFloatingRail()
    {
        if(floatingRailCard==null)return;
        if(!railGripDragging)railWidth=RailPeekPolicy.Width(settings.SidebarWidth,ShellGrid.ActualWidth);
        floatingRailCard.Width=railWidth;
        floatingRailCard.Height=Math.Max(32,ShellGrid.ActualHeight-PopupCaptionInset-2*RailPeekPolicy.Inset);
    }

    private Thumb CreateFloatingGrip()
    {
        var thumb=new Thumb {
            Width=10,Margin=new Thickness(0,46,0,46),Cursor=Cursors.SizeWE,
            HorizontalAlignment=settings.SidebarRight?HorizontalAlignment.Left:HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Stretch,Focusable=false
        };
        var box=new FrameworkElementFactory(typeof(Border));
        box.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        thumb.Template=new ControlTemplate(typeof(Thumb)){VisualTree=box};
        thumb.DragStarted+=(_,_)=>{
            if(!PeekCursor(out var p))return;
            railGripDragging=true;railDragStartWidth=railWidth;railDragPixel=p.X;railDragScale=VisualTreeHelper.GetDpi(thumb).DpiScaleX;
        };
        thumb.DragDelta+=(_,_)=>{
            if(!railGripDragging||!PeekCursor(out var p))return;
            double delta=(p.X-railDragPixel)/railDragScale;
            railWidth=RailPeekPolicy.Width(railDragStartWidth+(settings.SidebarRight?-delta:delta),ShellGrid.ActualWidth);
            SizeFloatingRail();
        };
        thumb.DragCompleted+=(_,e)=>{
            if(!railGripDragging)return;
            railGripDragging=false;
            if(!e.Canceled){settings.SidebarWidth=railWidth;SaveSettings();}
            SizeFloatingRail();
        };
        return thumb;
    }

    private void PollFloatingRail()
    {
        if(!AllowFloatingRail)return;
        if(!FloatingRailOpen&&(!IsActive||FloatingAddressOpen||launcher?.IsOpen==true||addressPopup?.IsOpen==true||Mouse.Captured!=null||MouseButtonDown())){enteredRailAt=null;return;}
        if(FloatingRailOpen&&(railGripDragging||Mouse.Captured is System.Windows.Controls.ContextMenu or MenuItem)){leftRailAt=null;return;}
        if(!PeekCursor(out var screen))return;
        var native=new PeekPoint{X=(int)screen.X,Y=(int)screen.Y};
        var hwnd=WindowFromPoint(native);
        var root=hwnd==IntPtr.Zero?hwnd:GetAncestor(hwnd,2);
        var popupHwnd=floatingRailCard==null?IntPtr.Zero:(PresentationSource.FromVisual(floatingRailCard) as HwndSource)?.Handle??IntPtr.Zero;
        var point=ShellGrid.PointFromScreen(screen);
        var railPoint=new Point(point.X,point.Y-PopupCaptionInset);
        var now=Environment.TickCount64;
        if(!FloatingRailOpen){
            if(root!=frameHandle||FloatingAddressOwnsTrigger(point)||!RailPeekPolicy.AtEdge(railPoint.X,railPoint.Y,ShellGrid.ActualWidth,ShellGrid.ActualHeight-PopupCaptionInset,settings.SidebarRight)){enteredRailAt=null;railSuppressEdge=false;return;}
            if(railSuppressEdge)return;
            enteredRailAt??=now;
            if(RailPeekPolicy.Elapsed(enteredRailAt,now,RailPeekPolicy.DwellMs))OpenFloatingRail(false);
            return;
        }
        if((root==frameHandle||popupHwnd!=IntPtr.Zero&&root==popupHwnd)&&
            RailPeekPolicy.InReach(railPoint.X,railPoint.Y,ShellGrid.ActualWidth,ShellGrid.ActualHeight-PopupCaptionInset,railWidth,settings.SidebarRight)){leftRailAt=null;return;}
        // A click delivered to the real web surface is never captured. It also
        // dismisses the preview if WPF is still reporting old keyboard focus.
        bool outsideClick=root==frameHandle&&MouseButtonDown();
        if(!outsideClick&&(railKeyboardMode||downloadsOpen)&&RailPane.IsKeyboardFocusWithin){leftRailAt=null;return;}
        leftRailAt??=now;
        if(outsideClick||RailPeekPolicy.Elapsed(leftRailAt,now,RailPeekPolicy.LeaveMs)){
            CloseFloatingRail();
            UpdateRailMonitoring();
        }
    }

    private static bool MouseButtonDown()=>GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0;
    private static bool PeekCursor(out Point point){
        bool ok=GetCursorPos(out var native);point=new Point(native.X,native.Y);return ok;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PeekPoint { public int X,Y; }
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PeekPoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PeekPoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
}
