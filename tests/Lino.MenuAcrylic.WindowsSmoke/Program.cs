using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Lino.MenuAcrylic.WindowsSmoke;

// Isolated feasibility experiment only. No production code, no private browser
// profile, no external desktop capture, no OS style or transparency mutation.
internal static class Program
{
    const string Repo="WEP-56/Lino-Windows";
    const int Layered=0x00080000,Topmost=8,NoActivate=0x08000000,ToolWindow=0x80,Transparent=0x20;
    const uint NoActivatePos=0x10,ShowPos=0x40,NoOwnerZOrder=0x200;
    const int PatchWidth=16,PatchHeight=8;
    static readonly Color Red=Color.FromRgb(235,20,20), Blue=Color.FromRgb(20,20,235);
    static readonly SolidColorBrush Face=new(Color.FromRgb(240,240,240));
    sealed class Inconclusive(string message):Exception(message);
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    static bool Hosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
        Environment.GetEnvironmentVariable("LINO_HOSTED_MENU_ACRYLIC")=="github-hosted" &&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="workflow_dispatch" &&
        Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/main" &&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")==Repo+"/.github/workflows/windows-menu-acrylic.yml@refs/heads/main";
    static bool Eligible(bool composition,bool highContrast,bool optOut)=>composition&&!highContrast&&!optOut;
    static bool OptOut()=>Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",null) is int value && value==0;

    [STAThread] static int Main()
    {
        if(!Hosted()||!Environment.UserInteractive||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {Console.WriteLine("INCONCLUSIVE: only the exact disposable host can run this compositor probe.");return 78;}
        string? temp=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if(string.IsNullOrWhiteSpace(temp)||!Directory.Exists(temp))return 78;
        string output=Path.Combine(temp,"lino-menu-owned-patches");Directory.CreateDirectory(output);
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.Light;
#pragma warning restore WPF0001
        app.Startup+=async(_,_)=>{
            int result=1;
            try{await Run(output);result=0;}
            catch(Inconclusive e){Console.WriteLine("INCONCLUSIVE: "+e.Message);result=78;}
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{app.Shutdown(result);}
        };
        return app.Run();
    }

    static async Task Run(string output)
    {
        Need(!Eligible(true,true,false)&&!Eligible(true,false,true)&&!Eligible(false,false,false),
            "High contrast, explicit OS opt-out and compositor-off gates must refuse Acrylic.");
        var canvas=new Grid{Background=new SolidColorBrush(Red)};
        var owner=new Window{Title="Owned desktop acrylic fixture",Content=canvas,Width=720,Height=510,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=false,ShowInTaskbar=false};
        var action=new MenuItem{Header="Owned action"};
        var second=new MenuItem{Header="Owned submenu"};
        var child=new MenuItem{Header="Owned child"};
        var disabled=new MenuItem{Header="Disabled child",IsEnabled=false};
        second.Items.Add(child);second.Items.Add(disabled);
        var menu=new ContextMenu{PlacementTarget=canvas,Placement=PlacementMode.Relative,
            HorizontalOffset=140,VerticalOffset=100,MinWidth=310,Background=Face};
        menu.Items.Add(action);menu.Items.Add(new Separator());menu.Items.Add(second);
        int calls=0,underlying=0;
        action.Click+=(_,_)=>calls++;
        canvas.MouseDown+=(_,_)=>underlying++;
        Companion? companion=null;
        nint ownerHandle=0;
        try
        {
            owner.Show();owner.Activate();await Settle();
            ownerHandle=new WindowInteropHelper(owner).Handle;
            RequireOwnedForeground(ownerHandle);
            var outside=ToPixel(canvas.PointToScreen(new Point(30,canvas.ActualHeight-30)));
            if(WindowFromPoint(outside)!=ownerHandle)throw new Inconclusive("Owner reference patch not visible.");
            Need(SetCursorPos(outside.X,outside.Y),"Move only onto owned fixture.");
            menu.IsOpen=true;await Settle();menu.UpdateLayout();
            var rootHwnd=MenuHandle(menu);
            CheckMenu(ownerHandle,rootHwnd,menu);
            Need(menu.Background is SolidColorBrush {Color.A:255},"Stock fallback must start opaque.");
            var fallback=menu.Background;
            var face=FindFace(menu,Face.Color);
            if(face==null)throw new Inconclusive("Could not identify stock Fluent face bounds.");
            var faceRect=PixelBounds(face);
            RequireContained(WindowRect(rootHwnd),faceRect,"Stock face must be inside its exact layered HWND.");
            if(!Eligible(DwmIsCompositionEnabled(out bool composed)>=0&&composed,SystemParameters.HighContrast,OptOut()))
            {
                Need(menu.Background is SolidColorBrush{Color.A:255}&&companion==null,"OS opt-out keeps native opaque menu.");
                throw new Inconclusive("Actual OS opt-out, contrast or composition policy; left stock menu opaque.");
            }
            var sample=ToPixel(action.PointToScreen(new Point(action.ActualWidth*.58,action.ActualHeight*.5-4)));
            var patch=new RectI(sample.X,sample.Y,sample.X+PatchWidth,sample.Y+PatchHeight);
            RequireContained(faceRect,patch,"Sample must be fully inside owned popup face.");
            async Task<Pixels> Arm(Color color,string name)
            {
                canvas.Background=new SolidColorBrush(color);
                await Settle();
                RequireOwnedForeground(ownerHandle);
                var reference=ReadPatch(ownerHandle,new RectI(outside.X,outside.Y,outside.X+PatchWidth,outside.Y+PatchHeight),null);
                if(reference.Mean.Distance(new Rgb(color.R,color.G,color.B))>8)
                    throw new Inconclusive("Synthetic background did not visibly render in owned reference patch.");
                var result=ReadPatch(rootHwnd,patch,Path.Combine(output,name+".png"));
                Console.WriteLine($"{name}: {result.Mean}; owner reference {reference.Mean}");
                return result;
            }
            var opaqueRed=await Arm(Red,"opaque-red");
            var opaqueBlue=await Arm(Blue,"opaque-blue");
            if(opaqueRed.Mean.Distance(opaqueBlue.Mean)>5)
                throw new Inconclusive("Opaque control was not stable; the selected patch cannot prove Acrylic.");
            companion=Companion.TryCreate(owner,menu,rootHwnd,faceRect,fallback);
            if(companion==null)throw new Inconclusive("Non-layered companion did not obtain the exact DWM3 backdrop and Z-order; stock face retained.");
            await Settle();
            CheckMenu(ownerHandle,rootHwnd,menu);
            ValidateCompanion(companion.Handle,rootHwnd,faceRect);
            // Alpha=1 is ONLY the layered menu's hit-test surface. It cannot be
            // an Acrylic substitute: require DWM3 and actual composited response
            // attenuated relative to direct alpha transparency below.
            Need(menu.Background is SolidColorBrush{Color.A:1},"Menu hit-test surface enabled only behind a real backdrop HWND.");
            var a=await Arm(Red,"acrylic-red");
            var b=await Arm(Blue,"acrylic-blue");
            var again=await Arm(Red,"acrylic-red-repeat");
            bool visual=a.Mean.R-b.Mean.R>3&&b.Mean.B-a.Mean.B>3&&
                a.Mean.Distance(again.Mean)<12&&a.Mean.Distance(b.Mean)<170;
            // Native stock behavior must remain intact even if the host
            // compositor cannot prove actual material pixels.
            second.IsSubmenuOpen=true;await Settle();
            Need(second.IsSubmenuOpen&&child.IsVisible&&!disabled.IsEnabled&&MenuHandle(child)!=rootHwnd,
                "Stock submenu opens as its own HWND; disabled state retained.");
            Need(UIElementAutomationPeer.CreatePeerForElement(menu)?.GetAutomationControlType()==AutomationControlType.Menu&&
                 UIElementAutomationPeer.CreatePeerForElement(child)?.GetAutomationControlType()==AutomationControlType.MenuItem,
                "Stock menu and submenu retain native automation peers.");
            Need(MenuHandle(child)!=companion.Handle,"Backdrop never serves as submenu input HWND.");
            child.Focus();
            PressEscape(ownerHandle);
            await Settle();
            if(menu.IsOpen)PressEscape(ownerHandle);
            await Settle();
            Need(!menu.IsOpen&&!second.IsSubmenuOpen&&companion.IsDisposed&&menu.Background==fallback,
                 "Escape closes stock menu/submenu, destroys companion and restores opaque fallback.");
            companion.Dispose();companion=null;
            async Task<(nint Hwnd,RectI Face)> Reopen()
            {
                menu.IsOpen=true;await Settle();menu.UpdateLayout();
                nint h=MenuHandle(menu);CheckMenu(ownerHandle,h,menu);
                var f=FindFace(menu,Face.Color)??throw new Inconclusive("Stock face missing on reopen.");
                var r=PixelBounds(f);
                companion=Companion.TryCreate(owner,menu,h,r,fallback)??throw new Inconclusive("Companion did not attach on reopen.");
                await Settle();ValidateCompanion(companion.Handle,h,r);
                return(h,r);
            }
            var opened=await Reopen();
            var click=ToPixel(action.PointToScreen(new Point(action.ActualWidth*.60,action.ActualHeight*.55)));
            Need(WindowFromPoint(click)==opened.Hwnd,"Transparent-looking blank item area is still its original layered input HWND.");
            OwnedClick(ownerHandle,opened.Hwnd,click);
            await Settle();
            Need(calls==1&&underlying==0&&!menu.IsOpen&&companion!.IsDisposed,
                "Native menu action invoked once; zero click-through into the backing UI; backdrop retired.");
            companion.Dispose();companion=null;
            await Reopen();
            OwnedClick(ownerHandle,ownerHandle,outside);
            await Settle();
            Need(!menu.IsOpen&&companion!.IsDisposed&&menu.Background==fallback,"Native outside click dismisses and restores stock face; no lingering backdrop.");
            Console.WriteLine("PASS actual HWND ordering, stock automation/submenu/Escape, menu hit-test/one action/no click-through and outside dismissal/cleanup.");
            if(!visual)throw new Inconclusive("DWM3 HWND present, but owned red/blue/red pixels did not prove attenuated live Acrylic on this host.");
            Console.WriteLine("PASS actual DWM3 compositor response to live underlying colors, attenuated vs direct transparency and stable red repeat. Feasibility only; product remains unchanged.");
        }
        finally{companion?.Dispose();menu.IsOpen=false;owner.Close();}
    }

    static async Task Settle(){await Task.Delay(450);_ = DwmFlush();await Task.Delay(150);}
    static nint MenuHandle(Visual item)=> (PresentationSource.FromVisual(item) as HwndSource)?.Handle??throw new Inconclusive("Menu has no HWND.");
    static void RequireOwnedForeground(nint owner)
    {
        if(GetForegroundWindow()!=owner)throw new Inconclusive("Owned fixture is not the exact foreground window.");
    }
    static void CheckMenu(nint owner,nint hwnd,ContextMenu menu)
    {
        RequireOwnedForeground(owner);
        Need(menu.IsOpen&&hwnd!=owner&&IsWindow(hwnd)&&(GetWindowLong(hwnd,-20)&Layered)!=0&&GetAncestor(hwnd,3)==owner,
            "Native menu HWND must remain layered, open and owned.");
        var stock=menu.TryFindResource("DefaultContextMenuStyle") as Style;
        Need(stock?.Setters.OfType<Setter>().Any(s=>s.Property==Control.TemplateProperty&&ReferenceEquals(s.Value,menu.Template))==true,
            "Stock Fluent ContextMenu template was replaced.");
    }
    static Border? FindFace(DependencyObject node,Color color)
    {
        Border? best=node is Border {Background:SolidColorBrush fill,ActualWidth:>0,ActualHeight:>0} border&&fill.Color==color?border:null;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var candidate=FindFace(VisualTreeHelper.GetChild(node,i),color);
            if(candidate!=null&&(best==null||candidate.ActualWidth*candidate.ActualHeight>best.ActualWidth*best.ActualHeight))best=candidate;
        }
        return best;
    }
    static RectI PixelBounds(FrameworkElement element)
    {
        var a=ToPixel(element.PointToScreen(new Point(0,0)));
        var b=ToPixel(element.PointToScreen(new Point(element.ActualWidth,element.ActualHeight)));
        return new(a.X,a.Y,b.X,b.Y);
    }
    static PointI ToPixel(Point p)=>new((int)Math.Round(p.X),(int)Math.Round(p.Y));
    static RectI WindowRect(nint hwnd)=>GetWindowRect(hwnd,out var r)?r:throw new Inconclusive("Unable to read owned window rect.");
    static void RequireContained(RectI outer,RectI inner,string message)=>Need(inner.Left>=outer.Left&&inner.Top>=outer.Top&&inner.Right<=outer.Right&&inner.Bottom<=outer.Bottom&&inner.Right>inner.Left&&inner.Bottom>inner.Top,message);
    static void ValidateCompanion(nint handle,nint menu,RectI rect)
    {
        Need(IsWindow(handle)&& (GetWindowLong(handle,-20)&Layered)==0 && (GetWindowLong(handle,-20)&NoActivate)!=0 &&
            GetWindow(menu,2)==handle && WindowRect(handle)==rect,
            "Companion must be non-layered/noactivate, exactly behind stock menu and match face rect.");
        Need(GetBackdrop(handle,38,out int mode,4)>=0&&mode==3,"DWM transient backdrop is not the documented Desktop Acrylic type.");
    }
    sealed class Companion:IDisposable
    {
        readonly Window owner;readonly ContextMenu menu;readonly Brush fallback;
        HwndSource? source;
        public bool IsDisposed=>source==null;
        public nint Handle=>source?.Handle??0;
        Companion(Window owner,ContextMenu menu,Brush fallback,HwndSource source)
        {this.owner=owner;this.menu=menu;this.fallback=fallback;this.source=source;menu.Closed+=Closed;owner.Closed+=ClosedOwner;}
        static nint Hook(nint hwnd,int message,nint w,nint l,ref bool handled)
        {
            if(message==0x84){handled=true;return -1;} // HTTRANSPARENT, same-thread underlying owner only
            if(message==0x21){handled=true;return 4;} // MA_NOACTIVATEANDEAT, never activate
            return 0;
        }
        public static Companion? TryCreate(Window owner,ContextMenu menu,nint nativeMenu,RectI face,Brush fallback)
        {
            if(!Hosted()||!Eligible(DwmIsCompositionEnabled(out bool composed)>=0&&composed,SystemParameters.HighContrast,OptOut()))return null;
            HwndSource? source=null;
            try
            {
                var p=new HwndSourceParameters("Lino owned acrylic-only backdrop",face.Width,face.Height)
                {PositionX=face.Left,PositionY=face.Top,WindowStyle=unchecked((int)0x80000000),
                    ExtendedWindowStyle=Topmost|NoActivate|ToolWindow|Transparent,ParentWindow=new WindowInteropHelper(owner).Handle,
                    UsesPerPixelOpacity=false};
                source=new HwndSource(p);
                source.AddHook(Hook);source.SizeToContent=SizeToContent.Manual;
                source.RootVisual=new Border{Background=Brushes.Transparent,IsHitTestVisible=false};
                if(source.CompositionTarget is not {} target)return null;
                target.BackgroundColor=Colors.Transparent;
                int transient=3,corner=3,dark=0;
                var full=new Margins(-1,-1,-1,-1);
                if(DwmSetWindowAttribute(source.Handle,38,ref transient,4)<0 ||
                    DwmExtendFrameIntoClientArea(source.Handle,ref full)<0)return null;
                _=DwmSetWindowAttribute(source.Handle,33,ref corner,4);
                _=DwmSetWindowAttribute(source.Handle,20,ref dark,4);
                if(!SetWindowPos(source.Handle,nativeMenu,face.Left,face.Top,face.Width,face.Height,
                    NoActivatePos|ShowPos|NoOwnerZOrder)||GetWindow(nativeMenu,2)!=source.Handle||WindowRect(source.Handle)!=face)
                    return null;
                var result=new Companion(owner,menu,fallback,source);source=null;
                menu.Background=new SolidColorBrush(Color.FromArgb(1,0,0,0));
                return result;
            }
            finally{source?.Dispose();}
        }
        void Closed(object sender,RoutedEventArgs args)=>Dispose();
        void ClosedOwner(object? sender,EventArgs args)=>Dispose();
        public void Dispose()
        {
            if(source is null)return;
            var doomed=source;source=null;
            menu.Background=fallback;menu.Closed-=Closed;owner.Closed-=ClosedOwner;
            doomed.RemoveHook(Hook);doomed.Dispose();
        }
    }

    static void PressEscape(nint owner)
    {
        RequireOwnedForeground(owner);
        Need(SendInput(2,[Key(false),Key(true)],Marshal.SizeOf<Input>())==2,"Native Escape input failed.");
        static Input Key(bool up)=>new(){Type=1,Data=new(){Key=new(){Vk=0x1B,Flags=up?2u:0u}}};
    }
    static void OwnedClick(nint owner,nint target,PointI p)
    {
        bool Safe()=>Hosted()&&GetForegroundWindow()==owner&&WindowFromPoint(p)==target;
        Need(Safe()&&(GetAsyncKeyState(1)&0x8000)==0&&SetCursorPos(p.X,p.Y)&&Safe(),"Native click must stay on exact owned HWND.");
        uint sent=SendInput(2,[Mouse(false),Mouse(true)],Marshal.SizeOf<Input>());
        if(sent==1&&Safe())SendInput(1,[Mouse(true)],Marshal.SizeOf<Input>());
        Need(sent==2,"Native click input failed.");
        static Input Mouse(bool up)=>new(){Type=0,Data=new(){Mouse=new(){Flags=up?4u:2u}}};
    }
    readonly record struct Rgb(double R,double G,double B)
    {public double Distance(Rgb other)=>Math.Max(Math.Abs(R-other.R),Math.Max(Math.Abs(G-other.G),Math.Abs(B-other.B)));}
    sealed record Pixels(Rgb Mean);
    static Pixels ReadPatch(nint exact,RectI r,string? image)
    {
        int w=r.Width,h=r.Height;
        RequireContained(WindowRect(exact),r,"Patch escaped exact owner.");
        byte[] bytes=new byte[w*h*4];double rr=0,gg=0,bb=0;
        nint dc=GetDC(0);if(dc==0)throw new Inconclusive("Desktop compositor DC unavailable.");
        try
        {
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
            {
                PointI p=new(r.Left+x,r.Top+y);
                if(WindowFromPoint(p)!=exact)throw new Inconclusive("Refusing any patch pixel not hit-tested to the exact owned HWND.");
                uint rgb=GetPixel(dc,p.X,p.Y);
                if(rgb==uint.MaxValue)throw new Inconclusive("Hosted compositor unavailable.");
                byte red=(byte)rgb,green=(byte)(rgb>>8),blue=(byte)(rgb>>16);
                rr+=red;gg+=green;bb+=blue;int i=(y*w+x)*4;
                bytes[i]=blue;bytes[i+1]=green;bytes[i+2]=red;bytes[i+3]=255;
            }
        }
        finally{ReleaseDC(0,dc);}
        if(image!=null)
        {
            var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,bytes,w*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(image);encoder.Save(file);
        }
        return new(new(rr/(w*h),gg/(w*h),bb/(w*h)));
    }
    [StructLayout(LayoutKind.Sequential)] readonly record struct PointI(int X,int Y);
    [StructLayout(LayoutKind.Sequential)] readonly record struct RectI(int Left,int Top,int Right,int Bottom)
    {public int Width=>Right-Left;public int Height=>Bottom-Top;}
    [StructLayout(LayoutKind.Sequential)] readonly record struct Margins(int Left,int Right,int Top,int Bottom);
    [StructLayout(LayoutKind.Sequential)] struct Input{public uint Type;public InputData Data;}
    [StructLayout(LayoutKind.Explicit)] struct InputData
    {[FieldOffset(0)]public MouseInput Mouse;[FieldOffset(0)]public KeyInput Key;}
    [StructLayout(LayoutKind.Sequential)] struct MouseInput{public int X,Y;public uint Data,Flags,Time;public nuint Extra;}
    [StructLayout(LayoutKind.Sequential)] struct KeyInput{public ushort Vk,Scan;public uint Flags,Time;public nuint Extra;}
    [DllImport("dwmapi.dll")] static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint h,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] static extern int GetBackdrop(nint h,int attribute,out int value,int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(nint h,ref Margins margins);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]static extern bool SetWindowPos(nint h,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint h,uint mode);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(nint h,int index);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]static extern bool GetWindowRect(nint h,out RectI rect);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(PointI p);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count,Input[] input,int size);
}
