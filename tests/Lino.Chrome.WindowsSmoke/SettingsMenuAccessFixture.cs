using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    static async Task RunSettingsMenuAccessAsync()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var settings=new BrowserSettings{OnboardingComplete=true,AgentEnabled=false,Language="en",Theme="System",
            ShowSidebar=true,ShowToolbar=true,SidebarRight=false,ShowFullAddress=false};
        var fixtureProxy=SavedProxyProfiles.Create("Menu fixture proxy","http://menu-proxy.invalid:8443",[]);
        settings.SavedProxies=[fixtureProxy];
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
                    AssertMenuGroups(popup!,label,expectPage:!label.StartsWith("Home",StringComparison.Ordinal),expectPreview:!settings.ShowSidebar,showFullAddress:settings.ShowFullAddress);
                    var entry=popup!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Settings"));
                    Check(entry.IsEnabled&&entry.InputGestureText.StartsWith("Ctrl+",StringComparison.Ordinal)&&
                        (entry.InputGestureText.EndsWith(',')||entry.InputGestureText.EndsWith("Comma",StringComparison.Ordinal)),
                        label+": one enabled Settings item retains Ctrl+, hint");
                    if(invoke) VerifySettingsDialog(window,()=>entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),label,
                        dialog=>VerifyProxySettings(dialog,fixtureProxy));
                }
                finally {popup!.IsOpen=false;}
            }

            Check(!Find<Border>(window,"Toolbar").IsVisible,"Home has no docked address toolbar");
            await MenuSettings(MenuIn(rail,"Home"),"Home");
            settings.ShowFullAddress=true;Layout();
            await MenuSettings(MenuIn(rail,"Home full URL"),"Home full URL");

            // Seed only the logical selection, like the existing floating-address
            // chrome fixture. Never open a renderer or contact a website.
            var session=(BrowserSession)typeof(MainWindow).GetField("session",members)!.GetValue(window)!;
            var cursor=(WindowSessions.View)typeof(MainWindow).GetField("cursor",members)!.GetValue(window)!;
            var windows=(WindowSessions)profileType.GetProperty("Windows",members)!.GetValue(profile)!;
            var space=session.Spaces.Single(s=>s.Id==cursor.SpaceId);
            var tab=new TabState{Url="about:blank",Title="Menu fixture tab"};
            space.Tabs.Add(tab);windows.Select(cursor,space.Id,tab.Id);
            Layout();
            Check(rail.Children.Count==0&&Find<StackPanel>(window,"CaptionSidebarToggleSlot").Children.Count==1,"docked address keeps the toggle in the fixed caption with no redundant rail action");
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

    private static void AssertMenuGroups(ContextMenu menu,string label,bool expectPage,bool expectPreview,bool showFullAddress)
    {
        static IEnumerable<MenuItem> Items(ItemsControl root)
        {
            foreach(var item in root.Items.OfType<MenuItem>())
            {
                yield return item;
                foreach(var nested in Items(item))yield return nested;
            }
        }
        var all=Items(menu).ToArray();
        MenuItem Root(string name)=>menu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,name));
        void InGroup(MenuItem parent,string name)
        {
            var item=parent.Items.OfType<MenuItem>().Single(child=>Equals(child.Header,name));
            if(!item.IsEnabled||item.Visibility!=Visibility.Visible||all.Count(child=>Equals(child.Header,name))!=1)
                throw new InvalidOperationException($"{label}: missing, disabled or duplicated native {name} menu entry.");
        }
        var browser=Root("Browser");var view=Root("View");
        foreach(string name in new[]{"New Tab","New Window","New Private Window","New Temporary Space in a window",
                    "Reopen closed tab","History","Bookmarks","Downloads"})InGroup(browser,name);
        foreach(string name in new[]{"Toggle sidebar","Toggle toolbar",showFullAddress?"Hide Full URL":"Show Full URL","Full screen"})InGroup(view,name);
        Check(view.Items.OfType<MenuItem>().Any(i=>Equals(i.Header,"Preview sidebar"))==expectPreview,
            label+": floating-sidebar preview retains its existing conditional entry");
        Check(all.Count(item=>Equals(item.Header,"Proxy for this Space…"))==1 &&
            all.Count(item=>Equals(item.Header,"Passwords"))==1 &&
            all.Count(item=>Equals(item.Header,"Extensions"))==1,
            label+": proxy, password and extension operations retained without duplication");
        var proxy=Root("Proxy for this Space\u2026");
        Check(proxy.InputGestureText=="System",label+": current proxy route displayed on root menu");
        foreach(string choice in new[]{"Use system proxy settings","Menu fixture proxy","Manual endpoint\u2026"})
        {
            InGroup(proxy,choice);
            var row=proxy.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,choice));
            Check(row.IsCheckable&&row.IsChecked==(choice=="Use system proxy settings"),label+": actual checked current route and alternatives: "+choice);
        }
        InGroup(proxy,"Manage proxy nodes\u2026");
        InGroup(proxy,"Privacy and connection settings\u2026");
        if(expectPage)
        {
            InGroup(Root("Page"),"Find in page");
            Root("Copy URL");
            var zoom=menu.Items.OfType<MenuItem>().Single(item=>item.Header is StackPanel panel &&
                panel.Children.OfType<TextBlock>().Any(text=>text.Text.EndsWith("%",StringComparison.Ordinal)));
            var controls=(StackPanel)zoom.Header;
            Check(zoom.StaysOpenOnClick&&controls.Children.OfType<Button>().Count()==3,
                 label+": compact native page-zoom controls available");
        }
        else Check(!all.Any(item=>Equals(item.Header,"Page")||Equals(item.Header,"Copy URL")),
            label+": page-only operations not shown on Home");
        Check(menu.Items.OfType<MenuItem>().Count()<=11,
            label+": More menu remains compact rather than flattening every leaf");
    }

    private static void VerifyProxySettings(Window dialog,SavedProxyProfile fixtureProxy)
    {
        var rail=(StackPanel)dialog.GetType().GetField("Rail",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(dialog)!;
        var sections=rail.Children.OfType<Button>().ToArray();
        string[] order=["General","Spaces","Proxies","Passwords","Shortcuts","Search","Extensions","Agent"];
        Check(sections.Select(button=>button.Tag?.ToString()).SequenceEqual(order),
            "Settings sidebar follows the six upstream sections, then Windows-specific sections");
        var proxySection=sections.Single(button=>Equals(button.Tag,"Proxies"));
        int childCount=dialog.OwnedWindows.Cast<Window>().Count(window=>window.IsVisible);
        proxySection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();
        ProxySubscriptionImportFixture.AssertCatalog(dialog,[(fixtureProxy.Name,fixtureProxy.Endpoint)]);
        CaptureFixtureClient(dialog,"proxy-nodes.png");
        Check(dialog.OwnedWindows.Cast<Window>().Count(window=>window.IsVisible)==childCount,
            "Selecting Proxies exposes node catalog in the actual Settings page, not an intermediate modal");
        Button ButtonId(string id)=>MenuVisualTree(dialog).OfType<Button>()
            .Single(button=>AutomationProperties.GetAutomationId(button)==id);
        void Click(string id)
        {
            var button=ButtonId(id);
            Check(button.IsVisible&&button.IsEnabled,"Proxy pane "+id+" is visible and enabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.UpdateLayout();
        }
        Click("ProxyPaneChains");
        CaptureFixtureClient(dialog,"proxy-chains.png");
        Check(MenuVisualTree(dialog).OfType<Button>().Any(button=>AutomationProperties.GetName(button)=="Manage HTTP pairs"),
            "Chains pane retains the real HTTP-pair entry");
        Click("ProxyPaneBypass");
        CaptureFixtureClient(dialog,"proxy-bypass.png");
        Check(MenuVisualTree(dialog).OfType<Button>().Any(button=>AutomationProperties.GetName(button)=="Space privacy and connection settings"),
            "Bypass pane reaches real per-Space exceptions without granting a global bypass");
        Click("ProxyPaneNodes");
        ProxySubscriptionImportFixture.AssertCatalog(dialog,[(fixtureProxy.Name,fixtureProxy.Endpoint)]);
        var handle=dialog.Dispatcher.InvokeAsync(()=>{
            var editor=dialog.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
            try {
                var cancel=MenuVisualTree(editor).OfType<Button>().Single(button=>AutomationProperties.GetAutomationId(button)=="ProxyImportCancel");
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(editor.IsVisible)editor.Close();}
        },DispatcherPriority.Background);
        try {ProxySubscriptionImportFixture.ClickCatalogCommand(dialog,"ProxyCatalogImport");}
        finally {if(handle.Status==DispatcherOperationStatus.Pending)handle.Abort();}
        handle.Task.GetAwaiter().GetResult();
        ProxySubscriptionImportFixture.AssertCatalog(dialog,[(fixtureProxy.Name,fixtureProxy.Endpoint)]);
        Check(dialog.OwnedWindows.Cast<Window>().Count(window=>window.IsVisible)==childCount,
            "Actual inline import entry opens child editor and cancels without changing the node list");
    }

    // Optional evidence captures only the fixture-owned WPF client visual, not
    // the desktop, any other process, or the DWM-composited nonclient material.
    private static void CaptureFixtureClient(Window dialog,string name)
    {
        string? requested=Environment.GetEnvironmentVariable("LINO_UX_FIXTURE_CAPTURE_DIR");
        if(string.IsNullOrWhiteSpace(requested))return;
        string dir=Path.GetFullPath(requested);
        if(!Directory.Exists(dir))throw new DirectoryNotFoundException("Create a disposable capture directory before running the fixture.");
        if(dialog.Content is not FrameworkElement content||content.ActualWidth<=0||content.ActualHeight<=0)
            throw new InvalidOperationException("Fixture-owned settings visual has no arranged client content.");
        var dpi=VisualTreeHelper.GetDpi(content);
        var width=(int)Math.Ceiling(content.ActualWidth*dpi.DpiScaleX);
        var height=(int)Math.Ceiling(content.ActualHeight*dpi.DpiScaleY);
        var bitmap=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path=Path.Combine(dir,name);
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        encoder.Save(file);
        Console.WriteLine($"PASS captured self-owned Settings client {name} ({width}x{height})");
    }

    private static IEnumerable<DependencyObject> MenuVisualTree(DependencyObject node)
    {
        yield return node;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in MenuVisualTree(VisualTreeHelper.GetChild(node,i)))yield return child;
    }

    private static void VerifySettingsDialog(MainWindow owner,Action open,string label,Action<Window>? inspect=null)
    {
        bool observed=false;Exception? error=null;
        var scheduled=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==owner&&w.GetType().Name=="ToolWindow");
            try
            {
                observed=dialog is {IsVisible:true}&&dialog.Title.StartsWith("Settings",StringComparison.Ordinal);
                if(!observed)throw new InvalidOperationException("Owned Settings tool window not visible.");
                inspect?.Invoke(dialog!);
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
