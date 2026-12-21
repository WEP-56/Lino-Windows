using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    static async Task RunSettingsMenuAccessAsync()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var settings=new BrowserSettings{OnboardingComplete=true,AgentEnabled=false,Language="en",Theme="System",
            ShowSidebar=true,ShowToolbar=true,SidebarRight=false};
        var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",true)!;
        using var profile=(IDisposable)profileType.GetConstructor(members,null,[typeof(string),typeof(BrowserSettings)],null)!
            .Invoke([":memory:",settings]);
        var window=(MainWindow)typeof(MainWindow).GetConstructor(members,null,[profileType],null)!.Invoke([profile]);
        window.Width=Math.Min(900,SystemParameters.WorkArea.Width*.9);
        window.Height=Math.Min(590,SystemParameters.WorkArea.Height*.9);
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            nint hwnd=new WindowInteropHelper(window).Handle;
            var rail=Find<StackPanel>(window,"RailHeaderRight");
            var toolbar=Find<StackPanel>(window,"ToolbarActions");
            var railLeft=Find<StackPanel>(window,"RailHeaderLeft");
            var nav=Find<StackPanel>(window,"NavButtons");

            object? Call(string method,params object?[] args)=>typeof(MainWindow).GetMethod(method,members|BindingFlags.DeclaredOnly)!.Invoke(window,args);
            void Layout()
            {
                Call("ApplyPreferences");Call("Render");window.UpdateLayout();
            }
            Button MenuIn(Panel expected,string label,bool verifyClient=true)
            {
                var buttons=rail.Children.OfType<Button>().Concat(toolbar.Children.OfType<Button>())
                    .Concat(railLeft.Children.OfType<Button>()).Concat(nav.Children.OfType<Button>()).ToArray();
                Check(buttons.All(b=>AutomationProperties.GetName(b)!="Settings"),label+": standalone settings gear absent");
                var visible=buttons.Where(b=>b.IsVisible&&AutomationProperties.GetName(b)=="Browser menu").ToArray();
                Check(visible.Length==1&&expected.Children.Contains(visible[0])&&visible[0].IsEnabled,label+": exactly one reachable Browser menu");
                if(verifyClient)
                    Check(Hit(hwnd,Center(visible[0]))==1,label+": actual menu remains a native client hit target");
                return visible[0];
            }
            async Task MenuSettings(Button button,string label,bool invoke=false)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextMenu? popup=null;
                await Until(()=>(popup=PresentationSource.CurrentSources.Cast<PresentationSource>()
                    .Select(source=>source.RootVisual).OfType<Visual>().SelectMany(MenuVisualTree).OfType<ContextMenu>()
                    .SingleOrDefault(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,button)))!=null,label+": native Browser menu opens");
                try
                {
                    var entry=popup!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Settings"));
                    Check(entry.IsEnabled&&entry.InputGestureText.StartsWith("Ctrl+",StringComparison.Ordinal)&&
                        (entry.InputGestureText.EndsWith(',')||entry.InputGestureText.EndsWith("Comma",StringComparison.Ordinal)),
                        label+": one enabled Settings item retains Ctrl+, hint");
                    if(invoke) VerifySettingsDialog(window,()=>entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),label);
                }
                finally {popup!.IsOpen=false;}
            }

            Check(!Find<Border>(window,"Toolbar").IsVisible,"Home has no docked address toolbar");
            await MenuSettings(MenuIn(rail,"Home"),"Home");

            // Seed only the logical selection, like the existing floating-address
            // chrome fixture. Never open a renderer or contact a website.
            var session=(BrowserSession)typeof(MainWindow).GetField("session",members)!.GetValue(window)!;
            var cursor=(WindowSessions.View)typeof(MainWindow).GetField("cursor",members)!.GetValue(window)!;
            var windows=(WindowSessions)profileType.GetProperty("Windows",members)!.GetValue(profile)!;
            var space=session.Spaces.Single(s=>s.Id==cursor.SpaceId);
            var tab=new TabState{Url="about:blank",Title="Menu fixture tab"};
            space.Tabs.Add(tab);windows.Select(cursor,space.Id,tab.Id);
            Layout();
            Check(rail.Children.Count==0,"docked address leaves no redundant right-hand rail action");
            await MenuSettings(MenuIn(toolbar,"Docked toolbar, left sidebar"),"Docked toolbar, left sidebar",invoke:true);

            settings.SidebarRight=true;Layout();
            await MenuSettings(MenuIn(toolbar,"Docked toolbar, right sidebar"),"Docked toolbar, right sidebar");
            settings.ShowToolbar=false;Layout();
            Check(!Find<Border>(window,"Toolbar").IsVisible,"hidden toolbar does not retain a second visible menu");
            await MenuSettings(MenuIn(rail,"Hidden toolbar, right sidebar"),"Hidden toolbar, right sidebar");
            settings.SidebarRight=false;Layout();
            await MenuSettings(MenuIn(rail,"Hidden toolbar, left sidebar"),"Hidden toolbar, left sidebar");

            settings.ShowToolbar=true;settings.ShowSidebar=false;Layout();
            await MenuSettings(MenuIn(toolbar,"Hidden sidebar"),"Hidden sidebar");
            settings.ShowToolbar=false;Layout();
            Check(Find<Button>(window,"CaptionSidebarPreview").IsVisible,"both hidden: caption preview remains available");
            Check(Call("OpenFloatingRail",true) is true,"both hidden: existing rail preview opens");
            await Until(()=>rail.IsVisible,"both hidden: floating sidebar visible");
            await MenuSettings(MenuIn(rail,"Floating sidebar",verifyClient:false),"Floating sidebar");
            Call("CloseFloatingRail",false);

            settings.SidebarRight=true;Layout();
            Check(Call("OpenFloatingAddress",true) is true,"both hidden: right-side floating address opens");
            await Until(()=>toolbar.IsVisible,"floating address toolbar visible");
            await MenuSettings(MenuIn(toolbar,"Floating address bar",verifyClient:false),"Floating address bar");
            Call("CloseFloatingAddress",false);

            settings.ShowToolbar=true;settings.ShowSidebar=true;Layout();
            Call("ToggleFullScreen");
            await Until(()=>!Find<Border>(window,"Toolbar").IsVisible&&!rail.IsVisible,"fullscreen hides existing chrome");
            VerifySettingsDialog(window,()=>Check(Call("HandleShortcut",Key.OemComma,ModifierKeys.Control) is true,
                "fullscreen Ctrl+, routes to the unchanged Settings command"),"Fullscreen shortcut");
            Call("ToggleFullScreen");
            await Until(()=>Find<Border>(window,"Toolbar").IsVisible,"fullscreen exit restores docked chrome");
            MenuIn(toolbar,"Fullscreen exit");
        }
        finally {window.Close();}
    }

    private static IEnumerable<DependencyObject> MenuVisualTree(DependencyObject node)
    {
        yield return node;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in MenuVisualTree(VisualTreeHelper.GetChild(node,i)))yield return child;
    }

    private static void VerifySettingsDialog(MainWindow owner,Action open,string label)
    {
        bool observed=false;Exception? error=null;
        var scheduled=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==owner&&w.GetType().Name=="ToolWindow");
            try
            {
                observed=dialog is {IsVisible:true}&&dialog.Title.StartsWith("Settings",StringComparison.Ordinal);
                if(!observed)throw new InvalidOperationException("Owned Settings tool window not visible.");
            }
            catch(Exception ex){error=ex;}
            finally{dialog?.Close();}
        }));
        try {open();}
        finally{if(scheduled.Status==DispatcherOperationStatus.Pending)scheduled.Abort();}
        if(error!=null)throw error;
        Check(observed&&scheduled.Status==DispatcherOperationStatus.Completed,label+": actual Settings dialog opened and closed in fixture");
    }
}
