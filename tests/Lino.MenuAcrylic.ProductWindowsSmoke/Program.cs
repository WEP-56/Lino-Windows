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
            finally{app.Shutdown(rc);}
        };
        return app.Run();
    }
    static async Task<int> Run()
    {
        var root=Directory.CreateTempSubdirectory("Lino-ProductMenuFallback-").FullName;
        var database=Path.Combine(root,"legacy-settings.sqlite");
        var fresh=new BrowserSettings{OnboardingComplete=true,Theme="Light",Language="en",RestoreSession=false};
        Need(!fresh.ExperimentalMenuAcrylic,"fresh legacy preference previously defaulted off");
        fresh.ExperimentalMenuAcrylic=true;
        using(var seed=new BrowserStore(database))seed.SaveSettings(fresh);
        using var profile=new BrowserProfile(database);
        Need(profile.Settings.ExperimentalMenuAcrylic&&profile.Store.LoadSettings().ExperimentalMenuAcrylic,
            "actual persisted legacy settings file contains formerly enabled experimental flag");
        var owner=new MainWindow(profile);
        ((TabSurface)owner.FindName("Surface")).ConfigureProfileRoot(Path.Combine(root,"web"));
        owner.Width=Math.Max(owner.MinWidth,Math.Min(860,SystemParameters.WorkArea.Width*.8));
        owner.Height=Math.Max(owner.MinHeight,Math.Min(590,SystemParameters.WorkArea.Height*.8));
        owner.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var action=new MenuItem{Header="Owned action"};
        var parent=new MenuItem{Header="Owned submenu"};
        var child=new MenuItem{Header="Owned child"};
        var disabled=new MenuItem{Header="Disabled",IsEnabled=false};
        parent.Items.Add(child);parent.Items.Add(disabled);
        var menu=new ContextMenu{PlacementTarget=owner,Placement=PlacementMode.Relative,HorizontalOffset=160,VerticalOffset=110,MinWidth=255};
        menu.Items.Add(action);menu.Items.Add(parent);
        int rootClicks=0,childClicks=0;
        action.Click+=(_,_)=>rootClicks++;child.Click+=(_,_)=>childClicks++;
        try
        {
            owner.Show();owner.Activate();await Settle();
            nint main=new WindowInteropHelper(owner).Handle;
            Need(main!=0&&GetForegroundWindow()==main,"actual fixture main window foreground");
            await CheckLegacySettingHidden(owner,profile);
            var baseline=VisibleOwnedWindows();
            Need(baseline.Contains(main),"actual stock main HWND baseline");
            void CheckNoCompanion(params nint[] allowed)
            {
                Need(!OwnedWindows().Any(h=>WindowTitle(h).Contains("Lino native menu material",StringComparison.OrdinalIgnoreCase)),
                    "retired native companion does not exist, including hidden HWNDs");
                Need(VisibleOwnedWindows().Except(baseline).All(allowed.Contains),
                    "only original stock popup HWNDs added to visible fixture windows");
            }
            async Task<nint> Open()
            {
                menu.IsOpen=true;await Settle();menu.UpdateLayout();
                nint hwnd=Handle(menu);
                Need(menu.IsOpen&&hwnd!=main&&hwnd!=0&&(GetWindowLong(hwnd,-20)&0x80000)!=0,
                    "actual stock layered root menu opened as distinct native HWND");
                Need(menu.Background is SolidColorBrush {Color.A:255} face&&
                    menu.TryFindResource("ContextMenuBackground") is SolidColorBrush {Color.A:255} expected&&face.Color==expected.Color,
                    "root retains opaque stock Fluent color with legacy flag enabled");
                CheckNoCompanion(hwnd);
                return hwnd;
            }
            nint native=await Open();
            parent.IsSubmenuOpen=true;await Settle();
            nint childHwnd=Handle(child);
            Need(parent.IsSubmenuOpen&&child.IsVisible&&!disabled.IsEnabled&&childHwnd!=native&&childHwnd!=0&&
                (GetWindowLong(childHwnd,-20)&0x80000)!=0,"genuine stock layered submenu remains distinct and retains disabled state");
            Need(parent.Template.FindName("PART_Popup",parent) is Popup {IsOpen:true,Child:FrameworkElement popupRoot}&&
                parent.TryFindResource("FlyoutBackground") is SolidColorBrush {Color.A:255} submenuFace&&
                Find<Border>(popupRoot).Any(b=>b.Background is SolidColorBrush brush&&brush.Color==submenuFace.Color&&b.ActualWidth>0&&b.ActualHeight>0),
                "actual stock submenu visual retains opaque Fluent surface");
            CheckNoCompanion(native,childHwnd);
            Need(UIElementAutomationPeer.CreatePeerForElement(menu)?.GetAutomationControlType()==AutomationControlType.Menu&&
                UIElementAutomationPeer.CreatePeerForElement(child)?.GetAutomationControlType()==AutomationControlType.MenuItem,
                "original stock menu and submenu automation peers preserved");
            NativeClick(main,childHwnd,ToPixel(child.PointToScreen(new Point(child.ActualWidth*.65,child.ActualHeight*.5))));
            await Settle();
            Need(childClicks==1&&!menu.IsOpen&&!parent.IsSubmenuOpen,"actual submenu command invoked once and dismissed root");
            CheckNoCompanion();

            native=await Open();
            PressEscape(main);await Settle();
            Need(!menu.IsOpen,"actual native Escape closes original stock root");
            CheckNoCompanion();
            native=await Open();
            NativeClick(main,native,ToPixel(action.PointToScreen(new Point(action.ActualWidth*.65,action.ActualHeight*.5))));
            await Settle();
            Need(rootClicks==1&&!menu.IsOpen,"actual native root command invoked once and dismissed");
            CheckNoCompanion();

            // Reapply native dark appearance to ensure the ignored legacy
            // value cannot revive a companion on a subsequent theme change.
            LinoTheme.Apply("Dark");await Settle();
            await Open();menu.IsOpen=false;await Settle();CheckNoCompanion();
            Need(profile.Settings.ExperimentalMenuAcrylic&&profile.Store.LoadSettings().ExperimentalMenuAcrylic,
                "legacy saved flag remains readable for compatibility but has no menu runtime effect");
            Console.WriteLine("PASS retired menu material regression: previously enabled database, no toggle, opaque native root/submenu, real native actions and Escape, no companion HWND or runtime dependency.");
            return 0;
        }
        finally{menu.IsOpen=false;owner.Close();}
    }

    static async Task CheckLegacySettingHidden(MainWindow owner,BrowserProfile profile)
    {
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(async()=>{
            ToolWindow? settings=null;
            try
            {
                settings=Application.Current.Windows.OfType<ToolWindow>().Single(w=>ReferenceEquals(w.Owner,owner));
                settings.Activate();await Settle();
                var boxes=Find<CheckBox>(settings).ToArray();
                Need(boxes.Length>0&&!boxes.Any(c=>AutomationProperties.GetName(c)=="Native Acrylic menus (experimental)"),
                    "actual General settings renders other switches but no misleading retired Acrylic toggle");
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
    static HashSet<nint> OwnedWindows()
    {
        var result=new HashSet<nint>();
        EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out uint pid);if(pid==(uint)Environment.ProcessId)result.Add(h);return true;},0);
        return result;
    }
    static HashSet<nint> VisibleOwnedWindows()=>OwnedWindows().Where(IsWindowVisible).ToHashSet();
    static string WindowTitle(nint h)
    {
        var text=new System.Text.StringBuilder(256);_=GetWindowTextW(h,text,text.Capacity);return text.ToString();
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
    private delegate bool EnumProc(nint window,nint parameter);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool EnumWindows(EnumProc callback,nint p);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowTextW(nint h,System.Text.StringBuilder title,int capacity);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(nint h,int index);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(PointI p);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern uint SendInput(uint count,Input[] input,int size);
}
