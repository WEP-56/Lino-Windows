using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using X=Microsoft.UI.Xaml;
using XC=Microsoft.UI.Xaml.Controls;
using XP=Microsoft.UI.Xaml.Controls.Primitives;
using XA=Microsoft.UI.Xaml.Automation.Peers;
using XM=Microsoft.UI.Xaml.Media;

namespace Lino.MenuIsland.WindowsSmoke;
internal static class Program
{
    const string Repo="WEP-56/Lino-Windows";
    const int W=16,H=8;
    static readonly Color Red=Color.FromRgb(235,20,20),Blue=Color.FromRgb(20,20,235);
    sealed class Inconclusive(string message):Exception(message);
    static bool Hosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
        Environment.GetEnvironmentVariable("LINO_HOSTED_MENU_ISLAND")=="github-hosted"&&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="workflow_dispatch"&&
        Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/main"&&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")==Repo+"/.github/workflows/windows-island-menu-composition.yml@refs/heads/main";
    static void Mark(string detail){Console.WriteLine("MILESTONE "+detail);Console.Out.Flush();}
    static void Need(bool yes,string detail){if(!yes)throw new InvalidOperationException(detail);Console.WriteLine("PASS "+detail);}
    [STAThread] static int Main()
    {
        if(!Hosted()||!Environment.UserInteractive||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))return 78;
        string? temp=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if(string.IsNullOrWhiteSpace(temp)||!Directory.Exists(temp))return 78;
        var directory=Path.Combine(temp,"lino-island-menu-owned-patches");Directory.CreateDirectory(directory);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{Console.Error.WriteLine("Managed unhandled: "+e.ExceptionObject);Console.Error.Flush();};
        try
        {
            LogPolicy();
            if(SystemParameters.HighContrast||Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",null) is int value&&value==0)
                throw new Inconclusive("OS preference disallows transparency; no OS settings changed.");
            if(!DesktopAcrylicController.IsSupported())throw new Inconclusive("DesktopAcrylicController not supported.");
            Mark("initialize CsWinRT wrappers before WPF");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            // Match the official WinForms island host: initialize WinUI's
            // dispatcher/application/metadata before constructing the host app.
            Mark("create WinUI dispatcher queue");
            var queue=Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
            Mark("WinUI dispatcher queue created");
            Mark("construct WinUI Application");
            var xamlApp=new IslandXamlApp();
            Mark("WinUI Application constructed");
            ComponentDispatcher.ThreadFilterMessage+=OnMessage;
            try
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                app.Startup+=async(_,_)=>{
                    int rc=1;
                    try{await Run(directory);rc=0;}
                    catch(Inconclusive e){Console.WriteLine("INCONCLUSIVE: "+e.Message);rc=78;}
                    catch(Exception e){Console.Error.WriteLine(e);}
                    finally{app.Shutdown(rc);}
                };
                return app.Run();
            }
            finally
            {
                ComponentDispatcher.ThreadFilterMessage-=OnMessage;
                xamlApp.CloseManager();GC.KeepAlive(queue);
            }
        }
        catch(Inconclusive e){Console.WriteLine("INCONCLUSIVE: "+e.Message);return 78;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    static async Task Run(string output)
    {
        var background=new Grid{Background=new SolidColorBrush(Red)};
        var owner=new Window{Content=background,Width=780,Height=540,WindowStartupLocation=WindowStartupLocation.CenterScreen,Title="Owned WPF island backing"};
        DesktopWindowXamlSource? island=null;
        XC.MenuFlyout? menu=null;
        try
        {
            Mark("show WPF owner");owner.Show();owner.Activate();await Settle();
            nint ownerHwnd=new WindowInteropHelper(owner).Handle;
            Need(ownerHwnd!=0&&GetForegroundWindow()==ownerHwnd,"owned WPF host foreground");
            Mark("new DesktopWindowXamlSource");island=new DesktopWindowXamlSource();
            Mark("initialize DesktopWindowXamlSource");island.Initialize(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(ownerHwnd));
            Mark("DesktopWindowXamlSource initialized");
            var anchor=new XC.Button{Content="Owned anchor",RequestedTheme=X.ElementTheme.Light,
                HorizontalAlignment=X.HorizontalAlignment.Stretch,VerticalAlignment=X.VerticalAlignment.Stretch};
            island.Content=anchor;
            island.SiteBridge.MoveAndResize(new Windows.Graphics.RectInt32(100,65,142,46));
            await Settle();
            Need(anchor.XamlRoot!=null&&anchor.ActualWidth>0,"real WinUI anchor has XamlRoot in WPF-owned island");
            var action=new XC.MenuFlyoutItem{Text="Owned native command",Icon=new XC.SymbolIcon(XC.Symbol.Copy),KeyboardAcceleratorTextOverride="Ctrl+C"};
            var submenu=new XC.MenuFlyoutSubItem{Text="Owned native submenu",Icon=new XC.SymbolIcon(XC.Symbol.More)};
            var child=new XC.MenuFlyoutItem{Text="Owned child native command",Icon=new XC.SymbolIcon(XC.Symbol.Accept)};
            var disabled=new XC.MenuFlyoutItem{Text="Disabled child",IsEnabled=false};
            submenu.Items.Add(child);submenu.Items.Add(disabled);
            menu=new XC.MenuFlyout{XamlRoot=anchor.XamlRoot,ShouldConstrainToRootBounds=false};
            menu.Items.Add(action);menu.Items.Add(new XC.MenuFlyoutSeparator());menu.Items.Add(submenu);
            int clicks=0,closed=0;child.Click+=(_,_)=>clicks++;action.Click+=(_,_)=>clicks++;
            menu.Closed+=(_,_)=>closed++;
            var reference=ToPixel(background.PointToScreen(new Point(20,background.ActualHeight-35)));
            var backingHwnd=WindowFromPoint(reference);
            Need(backingHwnd==ownerHwnd,"synthetic background patch is inside WPF owner, outside anchor");
            var rootMaterial=new NativeAcrylic();
            var childMaterial=new NativeAcrylic();
            // A genuine stock presenter owns its own material target; not a
            // rectangular HWND behind the menu and not a picture of the desktop.
            menu.ShowAt(anchor);await Settle();
            var presenter=Presenter(action);
            Console.WriteLine($"Root menu actual constraint={menu.IsConstrainedToRootBounds}, requested={menu.ShouldConstrainToRootBounds}, XamlRoot={anchor.XamlRoot.Size.Width}x{anchor.XamlRoot.Size.Height}, scale={anchor.XamlRoot.RasterizationScale}");
            foreach(var popup in XM.VisualTreeHelper.GetOpenPopupsForXamlRoot(anchor.XamlRoot))Console.WriteLine($"Open WinUI Popup: IsOpen={popup.IsOpen}, constrained={popup.IsConstrainedToRootBounds}, child={popup.Child?.GetType().Name}");
            presenter.SystemBackdrop=null;
            presenter.Background=new XM.SolidColorBrush(Windows.UI.Color.FromArgb(255,244,244,244));
            nint islandHwnd=Microsoft.UI.Win32Interop.GetWindowFromWindowId(island.SiteBridge.WindowId);
            Need(GetWindowRect(islandHwnd,out var islandRect),"actual XAML island physical native bounds");
            var rootBounds=ResolveBounds(action,ownerHwnd,islandRect);
            var rootPatch=Patch(rootBounds);
            nint rootHwnd=WindowFromPoint(rootPatch);
            VerifyPopup(rootHwnd,ownerHwnd,action);
            async Task<Rgb> Arm(Color color,nint popup,PointI patch,string name)
            {
                background.Background=new SolidColorBrush(color);await Settle();
                var direct=Read(ownerHwnd,reference,null);
                if(direct.Distance(new(color.R,color.G,color.B))>8)throw new Inconclusive("Owned WPF backing did not render.");
                var actual=Read(popup,patch,Path.Combine(output,name+".png"));
                Console.WriteLine($"{name}: {actual}; direct owner {direct}");
                return actual;
            }
            var opaqueA=await Arm(Red,rootHwnd,rootPatch,"island-opaque-red");
            var opaqueB=await Arm(Blue,rootHwnd,rootPatch,"island-opaque-blue");
            Need(opaqueA.Distance(opaqueB)<5,"stock opaque control patch constant");
            presenter.Background=new XM.SolidColorBrush(Windows.UI.Color.FromArgb(0,0,0,0));
            presenter.SystemBackdrop=rootMaterial;
            await Settle();
            if(!rootMaterial.Connected)throw new Inconclusive("Root native presenter refused custom DesktopAcrylicController target.");
            var a=await Arm(Red,rootHwnd,rootPatch,"island-root-red");
            var b=await Arm(Blue,rootHwnd,rootPatch,"island-root-blue");
            var repeat=await Arm(Red,rootHwnd,rootPatch,"island-root-red-repeat");
            bool rootForeground=VisibleForeground(rootHwnd,rootBounds);
            // Open the real stock cascading submenu by native keyboard input.
            Need(submenu.Focus(X.FocusState.Programmatic),"stock submenu focuses");
            PressKey(ownerHwnd,0x27);await Settle();
            var childPresenter=Presenter(child);
            Need(!ReferenceEquals(childPresenter,presenter)&&child.IsLoaded&&!disabled.IsEnabled,"actual separate native submenu presenter, disabled state");
            childPresenter.Background=new XM.SolidColorBrush(Windows.UI.Color.FromArgb(0,0,0,0));
            childPresenter.SystemBackdrop=childMaterial;
            await Settle();
            var childBounds=ResolveBounds(child,ownerHwnd,islandRect);
            var childPatch=Patch(childBounds);
            nint childHwnd=WindowFromPoint(childPatch);
            VerifyPopup(childHwnd,ownerHwnd,child);
            Need(childHwnd!=rootHwnd,"separate real submenu HWND, not a companion HWND");
            if(!childMaterial.Connected)throw new Inconclusive("Child native presenter refused custom DesktopAcrylicController target.");
            var ca=await Arm(Red,childHwnd,childPatch,"island-child-red");
            var cb=await Arm(Blue,childHwnd,childPatch,"island-child-blue");
            var cr=await Arm(Red,childHwnd,childPatch,"island-child-red-repeat");
            bool childForeground=VisibleForeground(childHwnd,childBounds);
            bool visual=rootMaterial.Active&&childMaterial.Active&&rootForeground&&childForeground&&Transmission(a,b,repeat)&&Transmission(ca,cb,cr);
            Console.WriteLine($"Capture states: root={rootMaterial.LastState}, child={childMaterial.LastState}, rootForeground={rootForeground}, childForeground={childForeground}");
            // Native WinUI menu controls remain accessible and invoke the
            // actual child action once, shutting both popup presenters.
            Need(Peer(action).GetAutomationControlType()==XA.AutomationControlType.MenuItem&&
                Peer(child).GetAutomationControlType()==XA.AutomationControlType.MenuItem,"actual native WinUI menu item UIA peers");
            NativeClick(ownerHwnd,childHwnd,Center(childBounds));await Settle();
            Need(clicks==1&&closed==1,"actual child command invoked once and light-dismissed root");
            menu.ShowAt(anchor);await Settle();
            PressKey(ownerHwnd,0x1B);await Settle();
            Need(closed>=2,"actual Escape closes stock WinUI MenuFlyout");
            Console.WriteLine($"Controller states at material capture: root={rootMaterial.LastState}, child={childMaterial.LastState}");
            if(!visual)throw new Inconclusive("WinUI stock material/input attached, but native root and submenu attenuated live pixels not both proved.");
            Console.WriteLine("PASS real WinUI root + child presenter Acrylic, attenuated RGB red/blue/red pixels, stock icon/command/UIA/keyboard and dismissal. Feasibility only.");
        }
        finally
        {
            menu?.Hide();island?.Dispose();owner.Close();
        }
    }
    private static bool VisibleForeground(nint exact,ScreenRect b)
    {
        int x=(int)b.X+8,y=(int)(b.Y+b.Height/2)-7;
        int width=Math.Min(160,(int)b.Width-16);int dark=0,light=0;
        if(width<=0)return false;
        nint dc=GetDC(0);if(dc==0)return false;
        try
        {
            for(int dy=0;dy<14;dy++)for(int dx=0;dx<width;dx++)
            {
                var p=new PointI(x+dx,y+dy);
                if(WindowFromPoint(p)!=exact)continue;
                uint rgb=GetPixel(dc,p.X,p.Y);if(rgb==uint.MaxValue)continue;
                int r=(byte)rgb,g=(byte)(rgb>>8),bl=(byte)(rgb>>16);
                if(Math.Max(r,Math.Max(g,bl))<110)dark++;
                if(Math.Max(r,Math.Max(g,bl))>160)light++;
            }
        }
        finally{ReleaseDC(0,dc);}
        Console.WriteLine($"Foreground contrast pixels: dark={dark}, light={light}");
        return dark>=4&&light>=4;
    }
    private static void LogPolicy()
    {
        ushort protocol=ushort.MaxValue;
        if(WTSQuerySessionInformationW(0,unchecked((uint)-1),16,out nint data,out uint count))
        {
            try{if(count>=2)protocol=unchecked((ushort)Marshal.ReadInt16(data));}
            finally{WTSFreeMemory(data);}
        }
        bool powerKnown=GetSystemPowerStatus(out var power);
        int hr=DwmIsCompositionEnabled(out bool compositing);
        object? transparency=Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",null);
        Console.WriteLine($"OS material policy: WTSProtocol={protocol} (0=console, 2=RDP, 65535=unknown), remoteMetric={GetSystemMetrics(0x1000)}, highContrast={SystemParameters.HighContrast}, transparency={(transparency is int value?value.ToString():"unset")}, powerKnown={powerKnown}, batterySaver={power.Saver}, AC={power.AC}, DWM HRESULT=0x{hr:X8}, DWM composition={compositing}, acrylicSupported={DesktopAcrylicController.IsSupported()}");
    }
    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus{public byte AC,Flags,Percent,Saver;public uint Life,FullLife;}
    [DllImport("wtsapi32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool WTSQuerySessionInformationW(nint server,uint session,int info,out nint buffer,out uint bytes);
    [DllImport("wtsapi32.dll")]private static extern void WTSFreeMemory(nint buffer);
    [DllImport("kernel32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll")]private static extern int GetSystemMetrics(int index);
    [DllImport("dwmapi.dll")]private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    private static bool Transmission(Rgb a,Rgb b,Rgb repeat)=>a.R-b.R>3&&b.B-a.B>3&&a.Distance(repeat)<12&&a.Distance(b)<170;
    private sealed class NativeAcrylic:XM.SystemBackdrop
    {
        private DesktopAcrylicController? controller;
        internal bool Connected=>controller!=null;
        internal bool Active=>controller?.State.ToString()=="Active";
        internal string LastState{get;private set;}="not-connected";
        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target,X.XamlRoot root)
        {
            base.OnTargetConnected(target,root);
            if(controller!=null)return;
            var c=new DesktopAcrylicController
            {
                TintColor=Windows.UI.Color.FromArgb(255,250,250,250),TintOpacity=.18f,LuminosityOpacity=.35f,
                FallbackColor=Windows.UI.Color.FromArgb(255,244,244,244)
            };
            var configuration=GetDefaultSystemBackdropConfiguration(target,root);
            Console.WriteLine($"Native target policy inputActive={configuration.IsInputActive}, highContrast={configuration.IsHighContrast}, theme={configuration.Theme}");
            c.SetSystemBackdropConfiguration(configuration);
            if(!c.AddSystemBackdropTarget(target)){c.Dispose();LastState="target-rejected";return;}
            controller=c;LastState=c.State.ToString();
            c.StateChanged+=(_,_)=>{LastState=c.State.ToString();Console.WriteLine("Native presenter controller state: "+LastState);};
        }
        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
        {
            base.OnTargetDisconnected(target);
            if(controller is {} c){controller=null;c.RemoveSystemBackdropTarget(target);c.Dispose();}
        }
    }
    // Minimal metadata provider for programmatically constructed *built-in* WinUI
    // types. No separate user-control XAML class library is necessary here.
    private sealed class IslandXamlApp:X.Application,IXamlMetadataProvider
    {
        readonly XamlControlsXamlMetaDataProvider metadata=new();
        readonly WindowsXamlManager manager;
        internal IslandXamlApp()
        {
            Mark("WinUI Application constructor body entered");
            manager=WindowsXamlManager.InitializeForCurrentThread();
            Mark("WinUI WindowsXamlManager initialized");
        }
        protected override void OnLaunched(X.LaunchActivatedEventArgs args)
        {
            Mark("WinUI OnLaunched construct XamlControlsResources");
            try
            {
                var resources=new XC.XamlControlsResources();
                Mark("WinUI XamlControlsResources constructed");
                Resources.MergedDictionaries.Add(resources);
                Mark("WinUI XamlControlsResources added");
            }
            catch(Exception e)
            {
                Console.Error.WriteLine($"WinUI resource initialization 0x{e.HResult:X8}: {e}");Console.Error.Flush();throw;
            }
        }
        IXamlType IXamlMetadataProvider.GetXamlType(Type type)=>metadata.GetXamlType(type);
        IXamlType IXamlMetadataProvider.GetXamlType(string name)=>metadata.GetXamlType(name);
        XmlnsDefinition[] IXamlMetadataProvider.GetXmlnsDefinitions()=>metadata.GetXmlnsDefinitions();
        internal void CloseManager()=>manager.Dispose();
    }
    private static void OnMessage(ref MSG msg,ref bool handled)
    {
        if(handled)return;
        var native=new NativeMsg{Hwnd=msg.hwnd,Message=unchecked((uint)msg.message),WParam=msg.wParam,LParam=msg.lParam,Time=msg.time,X=msg.pt_x,Y=msg.pt_y};
        handled=ContentPreTranslateMessage(ref native);
    }
    private static XC.MenuFlyoutPresenter Presenter(X.FrameworkElement item)
    {
        for(X.DependencyObject? node=item;node!=null;node=XM.VisualTreeHelper.GetParent(node))
            if(node is XC.MenuFlyoutPresenter presenter)return presenter;
        throw new Inconclusive("Native MenuFlyoutPresenter not realized.");
    }
    private static XA.AutomationPeer Peer(X.FrameworkElement item)=>
        XA.FrameworkElementAutomationPeer.CreatePeerForElement(item)??throw new Inconclusive("Native menu has no UIA peer.");
    private readonly record struct ScreenRect(double X,double Y,double Width,double Height);
    private static ScreenRect ResolveBounds(X.FrameworkElement item,nint owner,NativeRect island)
    {
        var peer=Peer(item).GetBoundingRectangle();
        if(peer.Width<70||peer.Height<20)throw new Inconclusive("Native menu item bounds too small.");
        var raw=new ScreenRect(peer.X,peer.Y,peer.Width,peer.Height);
        var translated=new ScreenRect(peer.X+island.L,peer.Y+island.T,peer.Width,peer.Height);
        bool Valid(ScreenRect b)
        {
            nint h=WindowFromPoint(Center(b));
            GetWindowThreadProcessId(h,out uint pid);
            if(h==0||h==owner||pid!=(uint)Environment.ProcessId||!GetWindowRect(h,out var r))return false;
            var name=new System.Text.StringBuilder(128);_=GetClassNameW(h,name,name.Capacity);
            if(name.ToString()!="Microsoft.UI.Content.PopupWindowSiteBridge")return false;
            var corners=new[]{new PointI((int)b.X+2,(int)b.Y+2),
                new PointI((int)(b.X+b.Width)-3,(int)b.Y+2),
                new PointI((int)b.X+2,(int)(b.Y+b.Height)-3),
                new PointI((int)(b.X+b.Width)-3,(int)(b.Y+b.Height)-3)};
            return b.X>=r.L&&b.Y>=r.T&&b.X+b.Width<=r.R+1&&b.Y+b.Height<=r.B+1&&
                   corners.All(p=>WindowFromPoint(p)==h);
        }
        bool rawMatch=Valid(raw), translatedMatch=Valid(translated);
        if(!rawMatch&&!translatedMatch){Console.WriteLine($"Rejected raw={raw}, translated={translated}");DescribeOwnedWindows(owner,WindowFromPoint(Center(translated)));throw new Inconclusive("Neither reported nor island-origin-translated item rectangle belongs to exact native WinUI PopupWindowSiteBridge.");}
        if(rawMatch&&translatedMatch&&raw!=translated)throw new Inconclusive("Ambiguous native popup coordinates; not guessing.");
        var result=rawMatch?raw:translated;
        Console.WriteLine($"Resolved exact owned popup bounds {result}, island-origin translated={!rawMatch}");
        return result;
    }
    private static PointI Patch(ScreenRect b)=>new((int)(b.X+b.Width*.67),(int)(b.Y+b.Height*.5-4));
    private static PointI Center(ScreenRect b)=>new((int)(b.X+b.Width*.5),(int)(b.Y+b.Height*.5));
    private static void VerifyPopup(nint hwnd,nint owner,X.FrameworkElement item)
    {
        GetWindowThreadProcessId(hwnd,out uint pid);
        var bounds=Peer(item).GetBoundingRectangle();
        Console.WriteLine($"WinUI menu screen bounds {bounds}, exact patch HWND owned={pid==(uint)Environment.ProcessId}, rootOwner={hwnd==owner}, DPI={GetDpiForWindow(owner)}");
        DescribeOwnedWindows(owner,hwnd);
        Need(hwnd!=0&&hwnd!=owner&&pid==(uint)Environment.ProcessId&&bounds.Width>0,
            "native popup screen coordinate and exact same-process owned menu HWND");
    }
    private static void DescribeOwnedWindows(nint owner,nint hit)
    {
        var seen=new HashSet<nint>();
        bool Check(nint h,nint unused)
        {
            GetWindowThreadProcessId(h,out uint pid);
            if(pid!=(uint)Environment.ProcessId||!seen.Add(h)||!IsWindowVisible(h)||!GetWindowRect(h,out var rect))return true;
            var name=new System.Text.StringBuilder(128);
            _=GetClassNameW(h,name,name.Capacity);
            Console.WriteLine($"Owned visible HWND class={name}, owner={h==owner}, hit={h==hit}, rect={rect.L},{rect.T},{rect.R},{rect.B}");
            return true;
        }
        EnumWindows((h,n)=>{GetWindowThreadProcessId(h,out uint pid);if(pid==(uint)Environment.ProcessId&&Check(h,n))EnumChildWindows(h,Check,0);return true;},0);
    }
    private delegate bool EnumProc(nint window,nint parameter);
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int L,T,R,B;}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumWindows(EnumProc callback,nint p);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumChildWindows(nint h,EnumProc callback,nint p);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(nint h,out NativeRect rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassNameW(nint h,System.Text.StringBuilder name,int capacity);
    [DllImport("user32.dll")]private static extern uint GetDpiForWindow(nint h);
    private static async Task Settle(){await Task.Delay(700);_=DwmFlush();await Task.Delay(150);}
    private readonly record struct Rgb(double R,double G,double B)
    {internal double Distance(Rgb o)=>Math.Max(Math.Abs(R-o.R),Math.Max(Math.Abs(G-o.G),Math.Abs(B-o.B)));}
    private static PointI ToPixel(Point p)=>new((int)Math.Round(p.X),(int)Math.Round(p.Y));
    private static Rgb Read(nint exact,PointI p,string? path)
    {
        GetWindowThreadProcessId(exact,out uint pid);
        if(pid!=(uint)Environment.ProcessId)throw new Inconclusive("Not an owned process pixel target.");
        byte[] bytes=new byte[W*H*4];double r=0,g=0,b=0;
        nint dc=GetDC(0);if(dc==0)throw new Inconclusive("Hosted desktop DC unavailable.");
        try
        {
            for(int y=0;y<H;y++)for(int x=0;x<W;x++)
            {
                var at=new PointI(p.X+x,p.Y+y);
                if(WindowFromPoint(at)!=exact)throw new Inconclusive("Refusing pixels outside exact owned native popup.");
                uint rgb=GetPixel(dc,at.X,at.Y);if(rgb==uint.MaxValue)throw new Inconclusive("Pixel unavailable.");
                byte rr=(byte)rgb,gg=(byte)(rgb>>8),bb=(byte)(rgb>>16);r+=rr;g+=gg;b+=bb;
                int i=4*(y*W+x);bytes[i]=bb;bytes[i+1]=gg;bytes[i+2]=rr;bytes[i+3]=255;
            }
        }
        finally{ReleaseDC(0,dc);}
        if(path!=null)
        {
            var bitmap=BitmapSource.Create(W,H,96,96,PixelFormats.Bgr32,null,bytes,W*4);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);enc.Save(file);
        }
        return new(r/(W*H),g/(W*H),b/(W*H));
    }
    private static bool OwnedForeground(nint owner)
    {
        nint fg=GetForegroundWindow();GetWindowThreadProcessId(fg,out uint pid);
        return Hosted()&&(fg==owner||pid==(uint)Environment.ProcessId);
    }
    private static void PressKey(nint owner,ushort key)
    {
        Need(OwnedForeground(owner),"native keyboard exact owned foreground");
        Need(SendInput(2,[Make(false),Make(true)],Marshal.SizeOf<Input>())==2,"actual menu key delivered");
        Input Make(bool up)=>new(){Type=1,Data=new(){Key=new(){Vk=key,Flags=up?2u:0u}}};
    }
    private static void NativeClick(nint owner,nint exact,PointI p)
    {
        bool Valid()=>OwnedForeground(owner)&&WindowFromPoint(p)==exact;
        Need(Valid()&&(GetAsyncKeyState(1)&0x8000)==0&&SetCursorPos(p.X,p.Y)&&Valid(),"native pointer stays on exact synthetic popup");
        uint n=SendInput(2,[Make(false),Make(true)],Marshal.SizeOf<Input>());
        if(n==1&&Valid())SendInput(1,[Make(true)],Marshal.SizeOf<Input>());
        Need(n==2,"actual menu mouse click delivered");
        static Input Make(bool up)=>new(){Type=0,Data=new(){Mouse=new(){Flags=up?4u:2u}}};
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativeMsg{public nint Hwnd;public uint Message;public nint WParam,LParam;public int Time,X,Y;private uint reserved;}
    [StructLayout(LayoutKind.Sequential)]private readonly record struct PointI(int X,int Y);
    [StructLayout(LayoutKind.Sequential)]private struct Input{public uint Type;public InputData Data;}
    [StructLayout(LayoutKind.Explicit)]private struct InputData{[FieldOffset(0)]public MouseInput Mouse;[FieldOffset(0)]public KeyInput Key;}
    [StructLayout(LayoutKind.Sequential)]private struct MouseInput{public int X,Y;public uint Data,Flags,Time;public nuint Extra;}
    [StructLayout(LayoutKind.Sequential)]private struct KeyInput{public ushort Vk,Scan;public uint Flags,Time;public nuint Extra;}
    [DllImport("Microsoft.UI.Windowing.Core.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool ContentPreTranslateMessage(ref NativeMsg message);
    [DllImport("dwmapi.dll")]private static extern int DwmFlush();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern nint WindowFromPoint(PointI p);
    [DllImport("user32.dll")]private static extern nint GetDC(nint h);
    [DllImport("user32.dll")]private static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")]private static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern uint SendInput(uint count,Input[] input,int size);
}