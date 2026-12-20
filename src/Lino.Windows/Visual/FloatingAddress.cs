using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lino.Windows;

public partial class MainWindow
{
    private Popup? floatingAddress;
    private Grid? floatingAddressHost;
    private (Guid Space,Guid Tab)? addressEditingTarget;
    private IInputElement? beforeFloatingAddressFocus;
    private long? enteredAddressAt,leftAddressAt;
    private bool suppressAddressEdge;

    private bool FloatingAddressOpen=>floatingAddress?.IsOpen==true;
    private bool DockedAddressVisible=>!fullscreen&&Active!=null&&settings.ShowToolbar;
    private bool AllowFloatingAddress=>AddressPeekPolicy.IsAvailable(
        Active!=null,settings.ShowToolbar,settings.SidebarRight,fullscreen,ready&&WindowState!=WindowState.Minimized);

    private void UpdateAddressHost()
    {
        if(!AllowFloatingAddress)CloseFloatingAddress();
        ToolbarDock.Visibility=DockedAddressVisible?Visibility.Visible:Visibility.Collapsed;
        Toolbar.Visibility=DockedAddressVisible||FloatingAddressOpen?Visibility.Visible:Visibility.Collapsed;
        SizeFloatingAddress();
    }

    private bool OpenFloatingAddress(bool edit)
    {
        if(!AllowFloatingAddress||Active is not {} tab||ShellGrid.ActualWidth<100)return false;
        if(FloatingAddressOpen)
        {
            if(edit)BeginInlineAddressEdit();
            return true;
        }
        CloseFloatingRail();
        enteredAddressAt=null;leftAddressAt=null;
        beforeFloatingAddressFocus=edit?Keyboard.FocusedElement:null;
        floatingAddressHost=new Grid{Width=ShellGrid.ActualWidth};
        floatingAddressHost.PreviewKeyDown+=(_,e)=>{
            if(DispatchShortcut(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers,false))e.Handled=true;
        };
        ToolbarDock.Children.Remove(Toolbar);
        floatingAddressHost.Children.Add(Toolbar);
        UpdateAddressCapsuleInsets();
        Toolbar.SetResourceReference(Border.CornerRadiusProperty,"LinoRadiusCard");
        Toolbar.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceRaised");
        Toolbar.Visibility=Visibility.Visible;
        floatingAddress=new Popup{
            StaysOpen=true,AllowsTransparency=true,PlacementTarget=ShellGrid,Placement=PlacementMode.Custom,
            PopupAnimation=PopupAnimation.None,Child=floatingAddressHost,
            CustomPopupPlacementCallback=(_,_,_)=>[new(new Point(0,PopupCaptionInset),PopupPrimaryAxis.None)]
        };
        floatingAddress.IsOpen=true;
        if(LinoMotion.Enabled){
            var shift=new TranslateTransform();
            floatingAddressHost.RenderTransform=shift;
            shift.BeginAnimation(TranslateTransform.YProperty,LinoMotion.Tween(-7,0,LinoMotion.Reveal));
            LinoMotion.RevealOpacity(floatingAddressHost,.55,LinoMotion.Control);
        }
        if(edit){
            var expected=tab.Id;
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(FloatingAddressOpen&&Active?.Id==expected)BeginInlineAddressEdit();
            }));
        }
        UpdateRailMonitoring();
        return true;
    }

    private void SizeFloatingAddress()
    {
        if(floatingAddressHost!=null)floatingAddressHost.Width=Math.Max(100,ShellGrid.ActualWidth);
    }

    private bool CloseFloatingAddress(bool restoreFocus=false)
    {
        if(floatingAddress is not {} popup)return false;
        var previousFocus=beforeFloatingAddressFocus;
        bool wasFocused=Toolbar.IsKeyboardFocusWithin;
        floatingAddress=null;
        EndAddressEdit();
        popup.IsOpen=false;
        floatingAddressHost?.Children.Remove(Toolbar);
        popup.Child=null;floatingAddressHost=null;beforeFloatingAddressFocus=null;
        ToolbarDock.Children.Add(Toolbar);
        UpdateAddressCapsuleInsets();
        Toolbar.CornerRadius=new CornerRadius(0);
        Toolbar.Background=Brushes.Transparent;
        Toolbar.Visibility=DockedAddressVisible?Visibility.Visible:Visibility.Collapsed;
        suppressAddressEdge=true;enteredAddressAt=null;leftAddressAt=null;
        if(restoreFocus&&wasFocused){
            if(previousFocus is UIElement { IsVisible:true, IsEnabled:true })Keyboard.Focus(previousFocus);
            else Surface.FocusSelectedPage();
        }
        return true;
    }

    private bool HandleFloatingAddressEscape()
    {
        if(!FloatingAddressOpen)return false;
        if(AddressEdit.IsVisible){EndAddressEdit();AddressDisplay.Focus();return true;}
        return CloseFloatingAddress(restoreFocus:true);
    }

    private bool FloatingAddressOwnsTrigger(Point relative)
        =>AllowFloatingAddress&&!suppressAddressEdge&&AddressPeekPolicy.AtTop(
            relative.X,relative.Y-PopupCaptionInset,ShellGrid.ActualWidth,ShellGrid.ActualHeight-PopupCaptionInset);

    private void PollFloatingAddress()
    {
        if(!AllowFloatingAddress){if(FloatingAddressOpen)CloseFloatingAddress();return;}
        if(!FloatingAddressOpen&&(!IsActive||FloatingRailOpen||launcher?.IsOpen==true||addressPopup?.IsOpen==true||
            Mouse.Captured!=null||MouseButtonDown())){enteredAddressAt=null;return;}
        if(FloatingAddressOpen&&Mouse.Captured is System.Windows.Controls.ContextMenu or MenuItem){leftAddressAt=null;return;}
        if(!PeekCursor(out var screen))return;
        var point=ShellGrid.PointFromScreen(screen);
        point.Y-=PopupCaptionInset;
        var hwnd=WindowFromPoint(new PeekPoint{X=(int)screen.X,Y=(int)screen.Y});
        var root=hwnd==IntPtr.Zero?hwnd:GetAncestor(hwnd,2);
        var popupHwnd=(PresentationSource.FromVisual(Toolbar) as HwndSource)?.Handle??IntPtr.Zero;
        var now=Environment.TickCount64;
        if(!FloatingAddressOpen){
            if(root!=frameHandle||!AddressPeekPolicy.AtTop(point.X,point.Y,ShellGrid.ActualWidth,ShellGrid.ActualHeight-PopupCaptionInset)){
                enteredAddressAt=null;suppressAddressEdge=false;return;
            }
            if(suppressAddressEdge)return;
            enteredAddressAt??=now;
            if(RailPeekPolicy.Elapsed(enteredAddressAt,now,AddressPeekPolicy.DwellMs))OpenFloatingAddress(false);
            return;
        }
        if((root==frameHandle||popupHwnd!=IntPtr.Zero&&root==popupHwnd)&&AddressPeekPolicy.InReach(
                point.X,point.Y,ShellGrid.ActualWidth,ShellGrid.ActualHeight-PopupCaptionInset)){
            leftAddressAt=null;return;
        }
        bool outsideClick=root==frameHandle&&MouseButtonDown();
        if(!outsideClick&&Toolbar.IsKeyboardFocusWithin){
            leftAddressAt=null;return;
        }
        leftAddressAt??=now;
        if(outsideClick||RailPeekPolicy.Elapsed(leftAddressAt,now,AddressPeekPolicy.LeaveMs)){
            CloseFloatingAddress();
            UpdateRailMonitoring();
        }
    }

    private void BeginInlineAddressEdit()
    {
        if(Active is not {} current||!Toolbar.IsVisible)return;
        CloseAddressSuggestions();
        addressEditingTarget=(Space.Id,current.Id);
        AddressEdit.Text=LocalDetails(current).Url;
        AddressDisplay.Visibility=AddressCopy.Visibility=Visibility.Collapsed;AddressEdit.Visibility=Visibility.Visible;
        AddressEdit.Focus();Keyboard.Focus(AddressEdit);AddressEdit.SelectAll();
    }

    private bool SubmitInlineAddress(string text)
    {
        if(addressEditingTarget is not {} target||Active?.Id!=target.Tab||Space.Id!=target.Space){EndAddressEdit();return false;}
        var uri=Lino.Core.AddressBar.Resolve(text,settings,Space);
        if(uri==null)return false;
        EndAddressEdit();
        Surface.Navigate(uri.AbsoluteUri);
        return true;
    }
}
