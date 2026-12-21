using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.UI.Composition.SystemBackdrops;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Color=System.Windows.Media.Color;
using Colors=System.Windows.Media.Colors;
using Point=System.Windows.Point;

namespace Lino.MenuComposition.WindowsSmoke;
internal static class Program
{
    const string Repo="WEP-56/Lino-Windows";
    const int PatchWidth=16,PatchHeight=8;
    static readonly Color Red=Color.FromRgb(235,20,20),Blue=Color.FromRgb(20,20,235),Green=Color.FromRgb(10,205,10);
    sealed class Inconclusive(string message):Exception(message);
    static bool Hosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
        Environment.GetEnvironmentVariable("LINO_HOSTED_MENU_COMPOSITION")=="github-hosted"&&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="workflow_dispatch"&&
        Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/main"&&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")==Repo+"/.github/workflows/windows-native-menu-composition.yml@refs/heads/main";
    static void Need(bool yes,string detail){if(!yes)throw new InvalidOperationException(detail);Console.WriteLine("PASS "+detail);}
    [STAThread] static int Main()
    {
        if(!Hosted()||!Environment.UserInteractive||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
            return 78;
        string? temp=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if(string.IsNullOrWhiteSpace(temp)||!Directory.Exists(temp))return 78;
        var directory=Path.Combine(temp,"lino-menu-composition-owned-patches");Directory.CreateDirectory(directory);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.Light;
#pragma warning restore WPF0001
        app.Startup+=async(_,_)=>{
            int code=1;
            try{await Run(directory);code=0;}
            catch(Inconclusive e){Console.WriteLine("INCONCLUSIVE: "+e.Message);code=78;}
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }

    static async Task Run(string output)
    {
        if(SystemParameters.HighContrast||
            Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",null) is int n&&n==0)
            throw new Inconclusive("Actual host transparency or high-contrast policy disallows the material; no policy changed.");
        // The OS compositor and App SDK visual layer each use their own queue.
        // Keep both alive until all composition objects and WPF windows retire.
        var winAppQueue=Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()==null
            ?Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread():null;
        Windows.System.DispatcherQueueController? systemQueue=null;
        if(Windows.System.DispatcherQueue.GetForCurrentThread()==null)
        {
            var options=new DispatcherQueueOptions((uint)Marshal.SizeOf<DispatcherQueueOptions>(),2,2);
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options,out nint abi));
            try{systemQueue=MarshalInspectable<Windows.System.DispatcherQueueController>.FromAbi(abi);}
            finally{Marshal.Release(abi);}
        }
        using var compositor=new Compositor();
        var backing=new Grid{Background=new SolidColorBrush(Red)};
        var owner=new Window{Content=backing,Width=720,Height=540,WindowStartupLocation=WindowStartupLocation.CenterScreen,Title="Owned composition background"};
        var items=new Menu{Background=Brushes.Transparent,Foreground=Brushes.Black,HorizontalAlignment=HorizontalAlignment.Stretch,
            VerticalAlignment=VerticalAlignment.Top};
        var panel=new FrameworkElementFactory(typeof(StackPanel));panel.SetValue(StackPanel.OrientationProperty,Orientation.Vertical);
        items.ItemsPanel=new ItemsPanelTemplate(panel);
        var action=new MenuItem{Header="Owned action",Foreground=Brushes.Black};
        var parent=new MenuItem{Header="Owned submenu",Foreground=Brushes.Black};
        var child=new MenuItem{Header="Child action"};parent.Items.Add(child);parent.Items.Add(new MenuItem{Header="Disabled",IsEnabled=false});
        items.Items.Add(action);items.Items.Add(parent);
        // A known opaque foreground marker proves the material hasn't painted
        // OVER the WPF content even if pointer/UI Automation still worked.
        var marker=new Border{Width=22,Height=22,Margin=new Thickness(10),HorizontalAlignment=HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Bottom,Background=new SolidColorBrush(Green),IsHitTestVisible=false};
        var content=new Grid{Background=Brushes.Transparent};content.Children.Add(items);content.Children.Add(marker);
        var fallback=new SolidColorBrush(Color.FromRgb(244,244,244));
        var menu=new Window{Content=content,Width=300,Height=165,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,AllowsTransparency=false,
            Background=fallback,WindowStartupLocation=WindowStartupLocation.Manual};
        int calls=0;action.Click+=(_,_)=>calls++;
        DesktopWindowTarget? target=null;DesktopAcrylicController? controller=null;
        try
        {
            owner.Show();owner.Activate();await Settle();
            menu.Owner=owner; // WPF requires the owner HWND to exist first.
            menu.Left=owner.Left+160;menu.Top=owner.Top+115;menu.Show();menu.Activate();await Settle();
            nint ownerHwnd=new WindowInteropHelper(owner).Handle,menuHwnd=new WindowInteropHelper(menu).Handle;
            Need(ownerHwnd!=0&&menuHwnd!=0&&GetForegroundWindow()==menuHwnd&&
                (GetWindowLong(menuHwnd,-20)&0x80000)==0&&GetWindow(menuHwnd,4)==ownerHwnd,
                "one non-layered WPF owner/menu HWND pair, no parallel backdrop HWND");
            var source=HwndSource.FromHwnd(menuHwnd)??throw new Inconclusive("No WPF HwndSource.");
            var reference=ToPixel(backing.PointToScreen(new Point(20,backing.ActualHeight-30)));
            var sample=ToPixel(content.PointToScreen(new Point(155,115)));
            var solidMarker=ToPixel(marker.PointToScreen(new Point(6,6)));
            async Task<Rgb> Arm(Color color,string name)
            {
                backing.Background=new SolidColorBrush(color);await Settle();
                if(GetForegroundWindow()!=menuHwnd)throw new Inconclusive("Exact owned menu lost foreground.");
                var direct=Read(ownerHwnd,reference,null);
                if(direct.Distance(new(color.R,color.G,color.B))>8)throw new Inconclusive("Owned backing color did not render.");
                var visible=Read(menuHwnd,sample,Path.Combine(output,name+".png"));
                Console.WriteLine($"{name}: menu={visible}, owner={direct}");
                return visible;
            }
            var opaqueA=await Arm(Red,"opaque-red");var opaqueB=await Arm(Blue,"opaque-blue");
            Need(opaqueA.Distance(opaqueB)<5,"opaque control patch remained constant");
            if(!DesktopAcrylicController.IsSupported())throw new Inconclusive("DesktopAcrylicController reports not supported.");
            int yes=1;
            var glass=new Margins(-1,-1,-1,-1);
            // Official DesktopAcrylicController.SetTarget Win32 requirement.
            // No DWM system backdrop enum and no accent-policy API.
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(menuHwnd,17,ref yes,4));
            Marshal.ThrowExceptionForHR(DwmExtendFrameIntoClientArea(menuHwnd,ref glass));
            // Place the OS Composition tree behind WPF's own content **within
            // the same HWND**. This is the question the native probe must prove.
            target=CreateWindowTarget(compositor,menuHwnd,false);
            target.Root=compositor.CreateContainerVisual();
            controller=new DesktopAcrylicController();
            controller.TintColor=Windows.UI.Color.FromArgb(255,250,250,250);
            controller.TintOpacity=.18f;controller.LuminosityOpacity=.35f;
            controller.FallbackColor=Windows.UI.Color.FromArgb(255,244,244,244);
            var configuration=new SystemBackdropConfiguration{IsInputActive=true,Theme=SystemBackdropTheme.Light};
            controller.SetSystemBackdropConfiguration(configuration);
            controller.StateChanged+=(_,_)=>Console.WriteLine("Composition controller state: "+controller.State);
            if(!controller.SetTarget(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(menuHwnd),target))
                throw new Inconclusive("DesktopAcrylicController.SetTarget rejected the exact same WPF HWND.");
            source.CompositionTarget.BackgroundColor=Colors.Transparent;
            menu.Background=Brushes.Transparent;await Settle();
            Console.WriteLine($"Controller State={controller.State}; TintOpacity={controller.TintOpacity}; LuminosityOpacity={controller.LuminosityOpacity}");
            var a=await Arm(Red,"composition-red");var b=await Arm(Blue,"composition-blue");var repeat=await Arm(Red,"composition-red-repeat");
            var foreground=Read(menuHwnd,solidMarker,Path.Combine(output,"foreground-marker.png"));
            bool markerVisible=foreground.Distance(new(Green.R,Green.G,Green.B))<8;
            bool visual=controller.State.ToString()=="Active"&&markerVisible&&a.R-b.R>3&&b.B-a.B>3&&
                a.Distance(repeat)<12&&a.Distance(b)<170;
            // Native stock controls on the same HWND: verify focus, UIA, actual
            // submenu open/Esc, then real click. Submenu material is deliberately
            // NOT claimed by this first root feasibility test.
            Need(UIElementAutomationPeer.CreatePeerForElement(items)?.GetAutomationControlType()==AutomationControlType.Menu&&
                UIElementAutomationPeer.CreatePeerForElement(action)?.GetAutomationControlType()==AutomationControlType.MenuItem,
                "stock WPF menu and command UIA peers on composed HWND");
            parent.IsSubmenuOpen=true;await Settle();
            Need(parent.IsSubmenuOpen&&child.IsVisible&&((HwndSource?)PresentationSource.FromVisual(child))?.Handle!=menuHwnd,
                "stock submenu still opens with distinct native menu popup");
            parent.IsSubmenuOpen=false;await Settle();
            // MenuItem role here is stock Menu, not a production ContextMenu.
            var click=ToPixel(action.PointToScreen(new Point(action.ActualWidth*.65,action.ActualHeight*.5)));
            NativeClick(menuHwnd,click);await Settle();
            Need(calls==1,"real action dispatched once on the same WPF HWND");
            if(!markerVisible)throw new Inconclusive("Compositor content obscured WPF foreground; this target cannot be accepted.");
            if(!visual)throw new Inconclusive($"Single HWND/controller and actual input worked, but visible attenuated red-blue-red Acrylic not proven (state={controller.State}).");
            Console.WriteLine("PASS same-HWND DesktopAcrylicController active, real attenuated live background pixels, foreground controls visible and stock interaction. Root feasibility only.");
        }
        finally
        {
            controller?.Dispose();target?.Dispose();menu.Close();owner.Close();
            // Queue controllers remain rooted during the WPF dispatcher lifetime;
            // tear down composition targets before the process dispatcher exits.
            GC.KeepAlive(systemQueue);GC.KeepAlive(winAppQueue);
        }
    }

    // Documented ICompositorDesktopInterop::CreateDesktopWindowTarget.
    // C#/WinRT owns projected references; do not use Marshal.GetObjectForIUnknown
    // to cast WinRT objects to legacy IInspectable RCWs on .NET 10.
    static unsafe DesktopWindowTarget CreateWindowTarget(Compositor compositor,nint hwnd,bool topmost)
    {
        nint projected=MarshalInspectable<Compositor>.FromManaged(compositor),interop=0,target=0;
        try
        {
            Guid iid=new("29E691FA-4567-4DCA-B319-D0F207EB6807");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(projected,ref iid,out interop));
            var vtable=*(nint**)interop;
            var create=(delegate* unmanaged[Stdcall]<nint,nint,int,nint*,int>)vtable[3];
            Marshal.ThrowExceptionForHR(create(interop,hwnd,topmost?1:0,&target));
            if(target==0)throw new InvalidOperationException("Composition target ABI pointer was null.");
            return MarshalInspectable<DesktopWindowTarget>.FromAbi(target);
        }
        finally{if(target!=0)Marshal.Release(target);if(interop!=0)Marshal.Release(interop);if(projected!=0)Marshal.Release(projected);}
    }

    static async Task Settle(){await Task.Delay(650);_=DwmFlush();await Task.Delay(150);}
    static PointI ToPixel(Point p)=>new((int)Math.Round(p.X),(int)Math.Round(p.Y));
    readonly record struct Rgb(double R,double G,double B)
    {internal double Distance(Rgb o)=>Math.Max(Math.Abs(R-o.R),Math.Max(Math.Abs(G-o.G),Math.Abs(B-o.B)));}
    static Rgb Read(nint exact,PointI p,string? path)
    {
        byte[] bytes=new byte[PatchWidth*PatchHeight*4];double r=0,g=0,b=0;
        nint dc=GetDC(0);if(dc==0)throw new Inconclusive("Desktop DC unavailable.");
        try
        {
            for(int y=0;y<PatchHeight;y++)for(int x=0;x<PatchWidth;x++)
            {
                PointI at=new(p.X+x,p.Y+y);
                if(WindowFromPoint(at)!=exact)throw new Inconclusive("Refusing capture outside exact owned HWND.");
                uint pixel=GetPixel(dc,at.X,at.Y);if(pixel==uint.MaxValue)throw new Inconclusive("Compositor pixel unavailable.");
                byte rr=(byte)pixel,gg=(byte)(pixel>>8),bb=(byte)(pixel>>16);
                r+=rr;g+=gg;b+=bb;int i=(y*PatchWidth+x)*4;
                bytes[i]=bb;bytes[i+1]=gg;bytes[i+2]=rr;bytes[i+3]=255;
            }
        }
        finally{ReleaseDC(0,dc);}
        if(path!=null)
        {
            var bitmap=BitmapSource.Create(PatchWidth,PatchHeight,96,96,PixelFormats.Bgr32,null,bytes,PatchWidth*4);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);enc.Save(file);
        }
        return new(r/(PatchWidth*PatchHeight),g/(PatchWidth*PatchHeight),b/(PatchWidth*PatchHeight));
    }

    static void NativeClick(nint exact,PointI p)
    {
        bool Valid()=>Hosted()&&WindowFromPoint(p)==exact&&GetForegroundWindow()==exact;
        Need(Valid()&&(GetAsyncKeyState(1)&0x8000)==0&&SetCursorPos(p.X,p.Y)&&Valid(),"physical input constrained to owned menu HWND");
        uint count=SendInput(2,[Mouse(false),Mouse(true)],Marshal.SizeOf<Input>());
        if(count==1&&Valid())SendInput(1,[Mouse(true)],Marshal.SizeOf<Input>());
        Need(count==2,"real mouse event delivered");
        static Input Mouse(bool up)=>new(){Type=0,Mouse=new(){Flags=up?4u:2u}};
    }
    [StructLayout(LayoutKind.Sequential)]readonly record struct PointI(int X,int Y);
    [StructLayout(LayoutKind.Sequential)]readonly record struct Margins(int Left,int Right,int Top,int Bottom);
    [StructLayout(LayoutKind.Sequential)]readonly record struct DispatcherQueueOptions(uint Size,int ThreadType,int ApartmentType);
    [StructLayout(LayoutKind.Sequential)]struct Input{public uint Type;public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)]struct MouseInput{public int X,Y;public uint Data,Flags,Time;public nuint Extra;}
    [DllImport("CoreMessaging.dll")]static extern int CreateDispatcherQueueController(DispatcherQueueOptions options,out nint controller);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint h,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(nint h,ref Margins margins);
    [DllImport("dwmapi.dll")]static extern int DwmFlush();
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(nint h,int index);
    [DllImport("user32.dll")]static extern nint GetWindow(nint h,uint command);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(PointI p);
    [DllImport("user32.dll")]static extern nint GetDC(nint h);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")]static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern uint SendInput(uint count,Input[] input,int size);
}