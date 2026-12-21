using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.MenuAcrylic.ProductWindowsSmoke;
internal static class Program
{
    static bool Hosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
        Environment.GetEnvironmentVariable("LINO_HOSTED_MENU_ACRYLIC")=="github-hosted"&&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="workflow_dispatch"&&
        Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/main"&&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")=="WEP-56/Lino-Windows/.github/workflows/windows-menu-acrylic.yml@refs/heads/main";
    static void Need(bool yes,string detail){if(!yes)throw new InvalidOperationException(detail);Console.WriteLine("PASS "+detail);}
    [STAThread] static int Main()
    {
        if(!Hosted()||!Environment.UserInteractive)return 78;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        app.Startup+=async(_,_)=>{
            int rc=1;
            try{rc=await Run().WaitAsync(TimeSpan.FromSeconds(90));}
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{ExperimentalMenuAcrylic.Configure(false);app.Shutdown(rc);}
        };
        return app.Run();
    }
    static async Task<int> Run()
    {
        var root=Directory.CreateTempSubdirectory("Lino-ProductMenuAcrylic-").FullName;
        var settings=new BrowserSettings{OnboardingComplete=true,Theme="Light",Language="en",RestoreSession=false};
        Need(!settings.ExperimentalMenuAcrylic,"fresh preference default is OFF");
        using var profile=new BrowserProfile(":memory:",settings);
        var owner=new MainWindow(profile);
        ((TabSurface)owner.FindName("Surface")).ConfigureProfileRoot(Path.Combine(root,"web"));
        owner.Width=Math.Max(owner.MinWidth,Math.Min(860,SystemParameters.WorkArea.Width*.8));
        owner.Height=Math.Max(owner.MinHeight,Math.Min(590,SystemParameters.WorkArea.Height*.8));
        owner.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var action=new MenuItem{Header="Owned action"};
        var parent=new MenuItem{Header="Owned submenu"};
        var child=new MenuItem{Header="Owned child"};
        parent.Items.Add(child);parent.Items.Add(new MenuItem{Header="Disabled",IsEnabled=false});
        var menu=new ContextMenu{PlacementTarget=owner,Placement=PlacementMode.Relative,HorizontalOffset=160,VerticalOffset=110,MinWidth=255};
        menu.Items.Add(action);menu.Items.Add(parent);
        int clicks=0;
        action.Click+=(_,_)=>clicks++;
        try
        {
            owner.Show();owner.Activate();await Settle();
            nint main=new WindowInteropHelper(owner).Handle;
            Need(main!=0&&GetForegroundWindow()==main,"actual fixture main window foreground");
            async Task<nint> Open(bool expected)
            {
                menu.IsOpen=true;await Settle();menu.UpdateLayout();
                nint hwnd=Handle(menu);
                Need(menu.IsOpen&&hwnd!=main&&hwnd!=0,"stock menu opened distinct native HWND");
                if(expected)
                {
                    nint material=ExperimentalMenuAcrylic.RootBackdrop(menu);
                    Need(material!=0&&IsWindow(material)&&menu.Background is SolidColorBrush{Color.A:1},"actual app root material attached after DWM3");
                    CheckBackdrop(material,hwnd);
                }
                else Need(ExperimentalMenuAcrylic.ActiveBackdropCount==0&&menu.Background is SolidColorBrush{Color.A:255},"opaque root fallback with no native companion");
                return hwnd;
            }
            await Open(false);
            Need(!ExperimentalMenuAcrylic.Enabled,"real app startup honors default-off");
            menu.IsOpen=false;await Settle();

            await ToggleSettings(owner,profile,true);
            Need(settings.ExperimentalMenuAcrylic&&profile.Store.LoadSettings().ExperimentalMenuAcrylic&&ExperimentalMenuAcrylic.Enabled,
                "actual General appearance switch saves true and propagates through normal profile");
            if(!ExperimentalMenuAcrylic.NativeEligible)
            {
                await Open(false);menu.IsOpen=false;await Settle();
                await ToggleSettings(owner,profile,false);
                Console.WriteLine("INCONCLUSIVE native material disabled by actual OS/contrast/composition preference; opaque fallback verified.");
                return 78;
            }
            nint native=await Open(true),rootHost=ExperimentalMenuAcrylic.RootBackdrop(menu);
            parent.IsSubmenuOpen=true;await Settle();
            nint childHwnd=Handle(child),childHost=ExperimentalMenuAcrylic.SubmenuBackdrop(menu,parent);
            Need(parent.IsSubmenuOpen&&child.IsVisible&&childHwnd!=native&&childHost!=0&&childHost!=rootHost&&
                IsWindow(rootHost)&&IsWindow(childHost),"genuine stock submenu gets its own distinct native companion");
            CheckBackdrop(childHost,childHwnd);
            Need(UIElementAutomationPeer.CreatePeerForElement(menu)?.GetAutomationControlType()==AutomationControlType.Menu&&
                UIElementAutomationPeer.CreatePeerForElement(child)?.GetAutomationControlType()==AutomationControlType.MenuItem,
                "original stock UI automation menu and submenu peers preserved");
            parent.IsSubmenuOpen=false;await Settle();
            Need(!IsWindow(childHost)&&ExperimentalMenuAcrylic.SubmenuBackdrop(menu,parent)==0,"submenu close retires its own HWND");
            if(!menu.IsOpen){native=await Open(true);rootHost=ExperimentalMenuAcrylic.RootBackdrop(menu);}
            PressEscape(main);await Settle();
            Need(!menu.IsOpen&&!IsWindow(rootHost)&&ExperimentalMenuAcrylic.ActiveBackdropCount==0,"native Escape closes and retires root");
            native=await Open(true);rootHost=ExperimentalMenuAcrylic.RootBackdrop(menu);
            var click=ToPixel(action.PointToScreen(new Point(action.ActualWidth*.65,action.ActualHeight*.5)));
            NativeClick(main,native,click);await Settle();
            Need(clicks==1&&!menu.IsOpen&&!IsWindow(rootHost)&&ExperimentalMenuAcrylic.ActiveBackdropCount==0,"native action hit-tested to original stock menu and retires host");
            await Open(true);rootHost=ExperimentalMenuAcrylic.RootBackdrop(menu);
            owner.Left+=10;await Settle();
            Need(!IsWindow(rootHost)&&ExperimentalMenuAcrylic.ActiveBackdropCount==0&&(!menu.IsOpen||menu.Background is SolidColorBrush{Color.A:255}),
                "owner movement removes companion and restores stock fallback instead of leaving stale geometry");
            menu.IsOpen=false;await Settle();
            await Open(true);rootHost=ExperimentalMenuAcrylic.RootBackdrop(menu);
            // Simulate a contrast/theme notification only; no OS setting writes.
            ExperimentalMenuAcrylic.ThemeChanged(LinoTheme.IsDark,true);await Settle();
            Need(!IsWindow(rootHost)&&ExperimentalMenuAcrylic.ActiveBackdropCount==0&&menu.Background is SolidColorBrush{Color.A:255},
                "contrast policy notification revokes visible companion without changing OS preference");
            menu.IsOpen=false;await Settle();
            ExperimentalMenuAcrylic.ThemeChanged(LinoTheme.IsDark,false);
            await ToggleSettings(owner,profile,false);
            Need(!settings.ExperimentalMenuAcrylic&&!profile.Store.LoadSettings().ExperimentalMenuAcrylic&&!ExperimentalMenuAcrylic.Enabled,
                "actual General appearance switch persists OFF and resets runtime");
            await Open(false);menu.IsOpen=false;
            Console.WriteLine("PASS shipping experimental opt-in, actual native root and submenu HWND/lifecycle. No compositor pixel parity claimed.");
            return 0;
        }
        finally{menu.IsOpen=false;owner.Close();}
    }

    static async Task ToggleSettings(MainWindow owner,BrowserProfile profile,bool value)
    {
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Settings uses a modal ToolWindow; use its actual nested dispatcher loop.
        _=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(async()=>{
            ToolWindow? settings=null;
            try
            {
                settings=Application.Current.Windows.OfType<ToolWindow>().Single(w=>ReferenceEquals(w.Owner,owner));
                settings.Activate();
                var box=Find<CheckBox>(settings).Single(c=>AutomationProperties.GetName(c)=="Native Acrylic menus (experimental)");
                box.BringIntoView();await Settle();
                Need(box.IsVisible&&box.IsChecked!=value,"actual appearance checkbox is visible with previous preference");
                nint hwnd=new WindowInteropHelper(settings).Handle;
                NativeClick(hwnd,hwnd,ToPixel(box.PointToScreen(new Point(box.ActualWidth*.5,box.ActualHeight*.5))));
                await Settle();
                Need(box.IsChecked==value,"actual native checkbox click commits requested value");
                finished.TrySetResult();
            }
            catch(Exception ex){finished.TrySetException(ex);}
            finally{settings?.Close();}
        }));
        LibraryWindows.Settings(owner,profile.Store,profile.Settings,profile.Session.Spaces[0],()=>{});
        await finished.Task;owner.Activate();await Settle();
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static async Task Settle()=>await Task.Delay(400);
    static nint Handle(Visual element)=>(PresentationSource.FromVisual(element) as HwndSource)?.Handle??0;
    static void CheckBackdrop(nint material,nint menu)
    {
        Need((GetWindowLong(menu,-20)&0x80000)!=0&&(GetWindowLong(material,-20)&0x80000)==0&&
            (GetWindowLong(material,-20)&0x08000000)!=0&&GetWindow(menu,2)==material&&
            GetBackdrop(material,38,out int mode,4)>=0&&mode==3,
            "stock layered menu + exact non-layered nonactivating companion with DWM3");
    }
    static PointI ToPixel(Point p)=>new((int)Math.Round(p.X),(int)Math.Round(p.Y));
    static void NativeClick(nint foreground,nint exact,PointI point)
    {
        bool Valid()=>Hosted()&&GetForegroundWindow()==foreground&&WindowFromPoint(point)==exact;
        Need(Valid()&&SetCursorPos(point.X,point.Y)&&Valid()&&(GetAsyncKeyState(1)&0x8000)==0,
            "physical input stays in exact owned fixture HWND");
        uint sent=SendInput(2,[Click(false),Click(true)],Marshal.SizeOf<Input>());
        if(sent==1&&Valid())SendInput(1,[Click(true)],Marshal.SizeOf<Input>());
        Need(sent==2,"actual native click delivered");
        static Input Click(bool up)=>new(){Type=0,Data=new(){Mouse=new(){Flags=up?4u:2u}}};
    }
    static void PressEscape(nint owner)
    {
        Need(Hosted()&&GetForegroundWindow()==owner,"native Escape exact owned foreground");
        Need(SendInput(2,[Key(false),Key(true)],Marshal.SizeOf<Input>())==2,"actual Escape delivered");
        static Input Key(bool up)=>new(){Type=1,Data=new(){Key=new(){Vk=0x1B,Flags=up?2u:0u}}};
    }
    [StructLayout(LayoutKind.Sequential)]readonly record struct PointI(int X,int Y);
    [StructLayout(LayoutKind.Sequential)]struct Input{public uint Type;public InputData Data;}
    [StructLayout(LayoutKind.Explicit)]struct InputData{[FieldOffset(0)]public MouseInput Mouse;[FieldOffset(0)]public KeyInput Key;}
    [StructLayout(LayoutKind.Sequential)]struct MouseInput{public int X,Y;public uint Data,Flags,Time;public nuint Extra;}
    [StructLayout(LayoutKind.Sequential)]struct KeyInput{public ushort Vk,Scan;public uint Flags,Time;public nuint Extra;}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool IsWindow(nint h);
    [DllImport("user32.dll")]static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(nint h,int index);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")]static extern int GetBackdrop(nint h,int attribute,out int value,int size);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(PointI p);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern uint SendInput(uint count,Input[] input,int size);
}
