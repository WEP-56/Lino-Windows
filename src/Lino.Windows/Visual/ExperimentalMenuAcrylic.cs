using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lino.MenuAcrylic.ProductWindowsSmoke")]

namespace Lino.Windows;

/// <summary>
/// Optional DWM-owned material behind an otherwise untouched stock WPF menu.
/// Never modifies a WPF HWND's style or substitutes a translucent brush for
/// native material; uncertainty always retires to the stock opaque menu.
/// </summary>
internal static class ExperimentalMenuAcrylic
{
    const int Layered=0x80000,Topmost=8,NoActivate=0x08000000,ToolWindow=0x80,Transparent=0x20;
    const uint NoActivatePos=0x10,ShowPos=0x40,NoOwnerZOrder=0x200;
    private static readonly SolidColorBrush HitFace=CreateHitFace();
    private static readonly Dictionary<ContextMenu,Session> Sessions=[];
    private static bool registered,enabled,dark,contrast;
    internal static bool Enabled=>enabled;
    internal static int ActiveBackdropCount=>Sessions.Values.Sum(s=>s.Count);
    internal static nint RootBackdrop(ContextMenu menu)=>Sessions.TryGetValue(menu,out var s)?s.RootHandle:0;
    internal static nint SubmenuBackdrop(ContextMenu menu,MenuItem item)=>Sessions.TryGetValue(menu,out var s)?s.ChildHandle(item):0;
    internal static bool NativeEligible=>CanUseNative();

    private static SolidColorBrush CreateHitFace()
    {
        var brush=new SolidColorBrush(Color.FromArgb(1,0,0,0));brush.Freeze();return brush;
    }
    internal static void Configure(bool value)
    {
        if(Application.Current is not { } app || !app.Dispatcher.CheckAccess())return;
        if(!registered)
        {
            registered=true;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler(MenuOpened),true);
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.ClosedEvent,new RoutedEventHandler(MenuClosed),true);
            EventManager.RegisterClassHandler(typeof(MenuItem),MenuItem.SubmenuOpenedEvent,new RoutedEventHandler(SubmenuOpened),true);
            EventManager.RegisterClassHandler(typeof(MenuItem),MenuItem.SubmenuClosedEvent,new RoutedEventHandler(SubmenuClosed),true);
            SystemParameters.StaticPropertyChanged+=OnSystemParameter;
            SystemEvents.UserPreferenceChanged+=OnUserPreference;
            app.Exit+=(_,_)=>{
                SystemParameters.StaticPropertyChanged-=OnSystemParameter;
                SystemEvents.UserPreferenceChanged-=OnUserPreference;
                RetireAll();enabled=false;
            };
        }
        enabled=value;
        if(!enabled)RetireAll();
    }
    internal static void ThemeChanged(bool isDark,bool highContrast)
    {
        if(dark==isDark&&contrast==highContrast)return;
        RetireAll();dark=isDark;contrast=highContrast;
    }
    private static void OnSystemParameter(object? sender,PropertyChangedEventArgs e)
    {if(e.PropertyName==nameof(SystemParameters.HighContrast))QueueRetireAll();}
    private static void OnUserPreference(object sender,UserPreferenceChangedEventArgs e)=>QueueRetireAll();
    private static void QueueRetireAll()
    {
        if(Application.Current?.Dispatcher is { HasShutdownStarted:false } dispatcher)
            _=dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(RetireAll));
    }
    private static bool CanUseNative()
    {
        if(!enabled||contrast||SystemParameters.HighContrast||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621) ||
            DwmIsCompositionEnabled(out bool composed)<0||!composed)return false;
        try
        {
            // Respect an explicit Windows opt-out without changing policy.
            // DWM selects its own safe material/fallback on power/GPU/session limits.
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency",null) is not int value || value!=0;
        }
        catch(Exception e) when(e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException){return false;}
    }
    private static bool AppOwned(Window owner)
    {
        for(Window? w=owner;w!=null;w=w.Owner)
            if(w is MainWindow)return true;
        return false;
    }
    private static void MenuOpened(object sender,RoutedEventArgs e)
    {
        if(sender is not ContextMenu menu||!ReferenceEquals(e.OriginalSource,menu)||!CanUseNative())return;
        try
        {
            // A rooted WPF menu over the actual application Window only; no
            // standalone ComboBox, floating rail Popup, native OS/WebView menu.
            if(menu.PlacementTarget is not Visual target||Window.GetWindow(target) is not {} owner||!AppOwned(owner)||
                !ReferenceEquals(PresentationSource.FromVisual(target),PresentationSource.FromVisual(owner)))return;
            if(Sessions.TryGetValue(menu,out var prior))prior.Dispose();
            var state=new Session(owner,menu);Sessions[menu]=state;
            _=menu.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async()=>{await Task.Delay(230);state.TryRoot();}));
        }
        catch(Exception ex) when(OptionalFailure(ex)){ }
    }
    private static void MenuClosed(object sender,RoutedEventArgs e)
    {if(sender is ContextMenu menu&&ReferenceEquals(e.OriginalSource,menu)&&Sessions.TryGetValue(menu,out var state))state.Dispose();}
    private static ContextMenu? RootMenu(MenuItem item)
    {
        for(ItemsControl? parent=ItemsControl.ItemsControlFromItemContainer(item);parent!=null;)
        {
            if(parent is ContextMenu root)return root;
            parent=parent is MenuItem m?ItemsControl.ItemsControlFromItemContainer(m):null;
        }
        return null;
    }
    private static void SubmenuOpened(object sender,RoutedEventArgs e)
    {
        if(sender is not MenuItem item||!ReferenceEquals(e.OriginalSource,item)||RootMenu(item) is not {} root||
            !Sessions.TryGetValue(root,out var state))return;
        // Stock Fluent submenu animates its Border.RenderTransform for 167 ms.
        // Keep the opaque face during that animation; measure only settled pixels.
        _=item.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async()=>{await Task.Delay(230);state.TrySubmenu(item);}));
    }
    private static void SubmenuClosed(object sender,RoutedEventArgs e)
    {
        if(sender is not MenuItem item||!ReferenceEquals(e.OriginalSource,item))return;
        // Container roots can detach before this event; the session stores the
        // original ancestry and can retire even after detachment.
        foreach(var session in Sessions.Values.ToArray())session.CloseSubmenu(item);
    }
    private static void RetireAll()
    {foreach(var session in Sessions.Values.ToArray())session.Dispose();}
    private static bool OptionalFailure(Exception e)=>e is COMException or InvalidOperationException or ArgumentException or
        NotSupportedException or DllNotFoundException or EntryPointNotFoundException;

    private sealed class Session:IDisposable
    {
        private readonly Window owner;
        private readonly ContextMenu menu;
        private readonly nint ownerHwnd;
        private Attachment? root;
        private readonly Dictionary<MenuItem,(Attachment Host,MenuItem[] Parents)> children=[];
        private bool disposed;
        internal int Count=>(root==null?0:1)+children.Count;
        internal nint RootHandle=>root?.Handle??0;
        internal nint ChildHandle(MenuItem item)=>children.TryGetValue(item,out var result)?result.Host.Handle:0;

        internal Session(Window owner,ContextMenu menu)
        {
            this.owner=owner;this.menu=menu;ownerHwnd=new WindowInteropHelper(owner).Handle;
            owner.Deactivated+=OwnerChanged;owner.Closed+=OwnerChanged;owner.LocationChanged+=OwnerChanged;owner.SizeChanged+=OwnerSized;
        }
        private void OwnerChanged(object? sender,EventArgs e)=>Dispose();
        private void OwnerSized(object sender,SizeChangedEventArgs e)=>Dispose();
        private bool Ready()=>!disposed&&CanUseNative()&&menu.IsOpen&&ownerHwnd!=0&&GetForegroundWindow()==ownerHwnd;
        internal void TryRoot()
        {
            if(root!=null)return;
            try
            {
                if(!Ready()||PresentationSource.FromVisual(menu) is not HwndSource popup||
                    menu.Background is not SolidColorBrush {Color.A:255} opaque||
                    menu.TryFindResource("DefaultContextMenuStyle") is not Style style||
                    !style.Setters.OfType<Setter>().Any(s=>s.Property==Control.TemplateProperty&&ReferenceEquals(s.Value,menu.Template))||
                    FindFace(menu,opaque.Color) is not {} face)
                {Dispose();return;}
                root=Attachment.Create(ownerHwnd,popup,face,menu,Control.BackgroundProperty,opaque,RequestRetire);
                if(root==null)Dispose();
            }
            catch(Exception ex) when(OptionalFailure(ex)){Dispose();}
        }
        internal void TrySubmenu(MenuItem item)
        {
            try
            {
                if(!Ready()||root==null||!item.IsSubmenuOpen||children.ContainsKey(item)||RootMenu(item)!=menu)return;
                // Real stock submenu popup; no generic layering of other WPF Popups.
                if(item.Template.FindName("PART_Popup",item) is not Popup { IsOpen:true,Child:FrameworkElement childRoot } popup||
                    !popup.AllowsTransparency||PresentationSource.FromVisual(childRoot) is not HwndSource native||
                    native.Handle==root.MenuHwnd||item.TryFindResource("FlyoutBackground") is not SolidColorBrush {Color.A:255} opaque||
                    FindFace(childRoot,opaque.Color) is not {} face)return;
                var parents=new List<MenuItem>();
                for(ItemsControl? p=ItemsControl.ItemsControlFromItemContainer(item);p is MenuItem m;p=ItemsControl.ItemsControlFromItemContainer(m))parents.Add(m);
                // A descendant must never float independently of an unbacked
                // intermediate submenu; leave that branch opaque instead.
                if(parents.Any(p=>!children.ContainsKey(p)))return;
                var attached=Attachment.Create(ownerHwnd,native,face,face,Border.BackgroundProperty,opaque,RequestRetire);
                if(attached!=null) children.Add(item,(attached,parents.ToArray()));
            }
            catch(Exception ex) when(OptionalFailure(ex)){CloseSubmenu(item);}
        }
        internal void CloseSubmenu(MenuItem item)
        {
            foreach(var pair in children.Where(p=>ReferenceEquals(p.Key,item)||p.Value.Parents.Contains(item)).ToArray())
            {children.Remove(pair.Key);pair.Value.Host.Dispose();}
        }
        private void RequestRetire()
        {
            // A native window message cannot safely dispose its own HwndSource
            // synchronously, but hiding every owned companion is immediate.
            root?.Hide();
            foreach(var child in children.Values)child.Host.Hide();
            if(!disposed)_=menu.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(Dispose));
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            if(Sessions.GetValueOrDefault(menu)==this)Sessions.Remove(menu);
            owner.Deactivated-=OwnerChanged;owner.Closed-=OwnerChanged;owner.LocationChanged-=OwnerChanged;owner.SizeChanged-=OwnerSized;
            foreach(var child in children.Values.Reverse())child.Host.Dispose();
            children.Clear();root?.Dispose();root=null;
        }
    }

    private static Border? FindFace(DependencyObject node,Color color)
    {
        Border? best=node is Border { Background:SolidColorBrush fill,ActualWidth:>0,ActualHeight:>0 } b&&fill.Color==color?b:null;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var candidate=FindFace(VisualTreeHelper.GetChild(node,i),color);
            if(candidate!=null&&(best==null||candidate.ActualWidth*candidate.ActualHeight>best.ActualWidth*best.ActualHeight))best=candidate;
        }
        return best;
    }

    private sealed class Attachment:IDisposable
    {
        private HwndSource? nativeBackdrop;
        private readonly HwndSource popup;
        private readonly DependencyObject surface;
        private readonly DependencyProperty background;
        private readonly Brush opaque;
        private readonly RectI popupRect,faceRect;
        private readonly FrameworkElement face;
        private readonly Action retire;
        private bool retired;
        internal nint Handle=>nativeBackdrop?.Handle??0;
        internal nint MenuHwnd=>popup.IsDisposed?0:popup.Handle;
        private Attachment(HwndSource nativeBackdrop,HwndSource popup,DependencyObject surface,DependencyProperty background,
            Brush opaque,RectI popupRect,FrameworkElement face,RectI faceRect,Action retire)
        {
            this.nativeBackdrop=nativeBackdrop;this.popup=popup;this.surface=surface;this.background=background;
            this.opaque=opaque;this.popupRect=popupRect;this.face=face;this.faceRect=faceRect;this.retire=retire;
            popup.AddHook(OnPopupMessage);
            face.LayoutUpdated+=OnFaceLayout;
        }

        internal static Attachment? Create(nint owner,HwndSource popup,FrameworkElement face,DependencyObject surface,
            DependencyProperty background,Brush opaque,Action retire)
        {
            if(!CanUseNative()||popup.IsDisposed||popup.Handle==0||GetForegroundWindow()!=owner||
                (GetWindowLong(popup.Handle,-20)&Layered)==0||GetAncestor(popup.Handle,3)!=GetAncestor(owner,3)||
                !GetWindowRect(popup.Handle,out var popupRect))return null;
            var a=face.PointToScreen(new Point());var b=face.PointToScreen(new Point(face.ActualWidth,face.ActualHeight));
            var bounds=new RectI((int)Math.Round(a.X),(int)Math.Round(a.Y),(int)Math.Round(b.X),(int)Math.Round(b.Y));
            if(bounds.Width<16||bounds.Height<16||bounds.Width>8192||bounds.Height>8192||
                bounds.Left<popupRect.Left||bounds.Top<popupRect.Top||bounds.Right>popupRect.Right||bounds.Bottom>popupRect.Bottom)return null;
            HwndSource? companion=null;
            Attachment? result=null;
            try
            {
                var p=new HwndSourceParameters("Lino native menu material",bounds.Width,bounds.Height)
                {PositionX=bounds.Left,PositionY=bounds.Top,WindowStyle=unchecked((int)0x80000000),
                    ExtendedWindowStyle=Topmost|NoActivate|ToolWindow|Transparent,ParentWindow=owner,UsesPerPixelOpacity=false};
                companion=new HwndSource(p);
                companion.AddHook(BackdropMessage);companion.SizeToContent=SizeToContent.Manual;
                companion.RootVisual=new Border{Background=Brushes.Transparent,IsHitTestVisible=false};
                if(companion.CompositionTarget is not {} target)return null;
                target.BackgroundColor=Colors.Transparent;
                int transient=3,smallCorner=3,mode=dark?1:0;
                var glass=new Margins(-1,-1,-1,-1);
                if((GetWindowLong(companion.Handle,-20)&(Layered|NoActivate))!=NoActivate||
                    DwmSetWindowAttribute(companion.Handle,20,ref mode,4)<0||
                    DwmSetWindowAttribute(companion.Handle,38,ref transient,4)<0||
                    DwmExtendFrameIntoClientArea(companion.Handle,ref glass)<0||
                    GetBackdrop(companion.Handle,38,out int actual,4)<0||actual!=3)return null;
                _=DwmSetWindowAttribute(companion.Handle,33,ref smallCorner,4);
                if(!SetWindowPos(companion.Handle,popup.Handle,bounds.Left,bounds.Top,bounds.Width,bounds.Height,
                    NoActivatePos|ShowPos|NoOwnerZOrder)||GetWindow(popup.Handle,2)!=companion.Handle||
                    !GetWindowRect(companion.Handle,out var observed)||observed!=bounds||GetForegroundWindow()!=owner)return null;
                result=new Attachment(companion,popup,surface,background,opaque,popupRect,face,bounds,retire);companion=null;
                // SetCurrentValue retains the stock DynamicResource/template
                // expression. This alpha-one brush is INPUT ONLY above DWM3.
                surface.SetCurrentValue(background,HitFace);
                return result;
            }
            catch(Exception ex) when(OptionalFailure(ex)){result?.Dispose();return null;}
            finally{companion?.Dispose();}
        }
        private static nint BackdropMessage(nint hwnd,int message,nint w,nint l,ref bool handled)
        {
            if(message==0x84){handled=true;return -1;} // HTTRANSPARENT
            if(message==0x21){handled=true;return 4;} // MA_NOACTIVATEANDEAT
            return 0;
        }
        private void OnFaceLayout(object? sender,EventArgs e)
        {
            if(nativeBackdrop==null||retired)return;
            try
            {
                var a=face.PointToScreen(new Point());var b=face.PointToScreen(new Point(face.ActualWidth,face.ActualHeight));
                var current=new RectI((int)Math.Round(a.X),(int)Math.Round(a.Y),(int)Math.Round(b.X),(int)Math.Round(b.Y));
                if(current==faceRect&&face.IsVisible)return;
            }
            catch(Exception ex) when(OptionalFailure(ex)){ }
            retired=true;Hide();retire();
        }
        private nint OnPopupMessage(nint hwnd,int message,nint w,nint l,ref bool handled)
        {
            if(nativeBackdrop==null||retired)return 0;
            bool invalid=message is 0x0082 or 0x02E0 or 0x031E or 0x001A || (message==0x0018&&w==0);
            if(message==0x0046&&l!=0)
            {
                var position=Marshal.PtrToStructure<WindowPos>(l);
                invalid|=(position.Flags&0x80)!=0 ||
                    ((position.Flags&2)==0&&(position.X!=popupRect.Left||position.Y!=popupRect.Top)) ||
                    ((position.Flags&1)==0&&(position.Width!=popupRect.Width||position.Height!=popupRect.Height));
            }
            if(message==0x0047)
                invalid|=!GetWindowRect(hwnd,out var rect)||rect!=popupRect||GetWindow(hwnd,2)!=nativeBackdrop.Handle;
            if(invalid){retired=true;Hide();retire();}
            return 0;
        }
        internal void Hide(){if(nativeBackdrop is {IsDisposed:false} native)_=ShowWindow(native.Handle,0);}
        public void Dispose()
        {
            if(nativeBackdrop is not {} doomed)return;
            nativeBackdrop=null;retired=true;face.LayoutUpdated-=OnFaceLayout;
            try
            {
                surface.SetCurrentValue(background,opaque);
                surface.InvalidateProperty(background);
            }
            finally
            {
                if(!popup.IsDisposed)popup.RemoveHook(OnPopupMessage);
                if(!doomed.IsDisposed){_=ShowWindow(doomed.Handle,0);doomed.RemoveHook(BackdropMessage);doomed.Dispose();}
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct RectI(int Left,int Top,int Right,int Bottom)
    {internal int Width=>Right-Left;internal int Height=>Bottom-Top;}
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Margins(int Left,int Right,int Top,int Bottom);
    [StructLayout(LayoutKind.Sequential)] private struct WindowPos{public nint Hwnd,After;public int X,Y,Width,Height;public uint Flags;}
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint h,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] private static extern int GetBackdrop(nint h,int attribute,out int value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint h,ref Margins margins);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(nint h,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool ShowWindow(nint h,int command);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll")]private static extern nint GetAncestor(nint h,uint mode);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]private static extern int GetWindowLong(nint h,int index);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(nint h,out RectI rect);
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
}
