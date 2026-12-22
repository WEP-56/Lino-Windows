using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is not ([] or ["--workspace-corners"] or ["--content-fullscreen"] or ["--find-in-page"] or ["--agent-find"] or ["--agent-find",_] or ["--agent-page"] or ["--agent-page",_] or [PasswordPolicySwitch] or ["--favorites-tree"] or ["--settings-menu"] or ["--proxy-catalog"] or ["--address-layout"] or ["--new-tab"]))
        {
            Console.Error.WriteLine("Expected no arguments, --workspace-corners, --content-fullscreen, --find-in-page, --agent-find [path to lino-agent.exe], --agent-page [path to lino-agent.exe], --password-policy, --favorites-tree, --settings-menu, --proxy-catalog, or --address-layout.");
            return 2;
        }

        if(args is ["--workspace-corners"] && (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || !Environment.UserInteractive))return 78;
        bool agentFind=args.FirstOrDefault()=="--agent-find";
        bool agentPage=args.FirstOrDefault()=="--agent-page";

        if (!AppContext.TryGetSwitch("Switch.System.Windows.Appearance.DisableFluentThemeWindowBackdrop",out var disabled) || !disabled)
            throw new InvalidOperationException("The test host must use the production Fluent backdrop switch.");

        // Load the shipping resources but not App.OnStartup: don't acquire the normal
        // browser activation channel or touch any existing session with this fixture.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001 // Mirror App.xaml without running the production App.OnStartup.
        app.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        });
        app.Startup += async (_, _) =>
        {
            MainWindow? window = null;
            IDisposable? fixtureProfile = null;
            string? fixtureDirectory = null;
            int rc = 0;
            bool closed = false;
            try
            {
                if(args is ["--favorites-tree"]) {
                    await RunFavoritesTreeAsync().WaitAsync(TimeSpan.FromSeconds(45));
                    return;
                }
                if(args is ["--settings-menu"]) {
                    await RunSettingsMenuAccessAsync().WaitAsync(TimeSpan.FromSeconds(45));
                    return;
                }
                if(args is [PasswordPolicySwitch]) {
                    await RunPasswordPolicyAsync().WaitAsync(TimeSpan.FromSeconds(155));
                    return;
                }
                // The private constructor uses an in-memory session and a unique temp profile.
                // Use it with no site open; layout tests require no sites, microphones, or media.
                if(args is ["--new-tab"]) { (window,fixtureProfile,fixtureDirectory)=CreateNewTabFixtureWindow(); } else if(agentFind || agentPage) {
                    (window,fixtureProfile,fixtureDirectory)=CreateAgentFixtureWindow();
                } else window = (MainWindow)typeof(MainWindow).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance, null,
                    [typeof(BrowserSettings), typeof(IReadOnlyDictionary<string,string>)], null)!
                    .Invoke([new BrowserSettings { OnboardingComplete = true, Theme = "Light", ShowSidebar = false }, null]);
                window.Width = Math.Max(window.MinWidth, Math.Min(860, SystemParameters.WorkArea.Width * .8));
                window.Height = Math.Max(window.MinHeight, Math.Min(590, SystemParameters.WorkArea.Height * .8));
                window.Closed += (_,_) => closed = true;
                window.Show();
                if (args.Length==0) await Run(window).WaitAsync(TimeSpan.FromSeconds(30));
                else if(args is ["--proxy-catalog"])await ProxySubscriptionImportFixture.RunAsync(window).WaitAsync(TimeSpan.FromSeconds(60));
                else if(args is ["--new-tab"]) { await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle); await VerifyLaunchers(window,HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!).WaitAsync(TimeSpan.FromSeconds(45)); }
                else if(args is ["--address-layout"])
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var addressSource=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!;
                    await VerifyFloatingAddress(window,addressSource).WaitAsync(TimeSpan.FromSeconds(35));
                }
                else if(agentFind)await RunAgentFind(window,args.ElementAtOrDefault(1)).WaitAsync(TimeSpan.FromSeconds(210));
                else if(agentPage)await RunAgentPage(window,args.ElementAtOrDefault(1)).WaitAsync(TimeSpan.FromSeconds(240));
                else if(args[0]=="--workspace-corners")await RunWorkspaceCorners(window).WaitAsync(TimeSpan.FromSeconds(130));
                else if(args[0]=="--find-in-page")await RunFind(window).WaitAsync(TimeSpan.FromSeconds(35));
                else await RunContentFullscreen(window).WaitAsync(TimeSpan.FromMinutes(5));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); rc = 1; }
            finally {
                if (!closed && window?.IsLoaded == true) window.Close();
                fixtureProfile?.Dispose();
                if(fixtureDirectory!=null) {
                    try { System.IO.Directory.Delete(fixtureDirectory,recursive:true); }
                    catch(System.IO.IOException) { /* WebView2 may still own the isolated temp directory. */ }
                    catch(UnauthorizedAccessException) { }
                }
                app.Shutdown(rc);
            }
        };
        return app.Run();
    }

    static async Task RunFind(MainWindow window)
    {
        using var fixture=new ContentFullscreenFixture();
        var surface=Find<TabSurface>(window,"Surface");
        var bar=Find<Border>(window,"FindBar");
        var input=Find<TextBox>(window,"FindText");
        var actions=Find<StackPanel>(window,"FindActions");
        var count=actions.Children.OfType<TextBlock>().Single();
        var buttons=actions.Children.OfType<Button>().ToArray();
        var source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!;
        var methods=BindingFlags.NonPublic|BindingFlags.Instance;
        bool ready=false;
        surface.PageChanged+=p=> { if(p.Title=="Find fixture ready" && !p.IsLoading && p.Error==null)ready=true; };
        // These are the same application entry handlers as external open and Ctrl+F/menu.
        typeof(MainWindow).GetMethod("OpenExternalAddress",methods)!.Invoke(window,[fixture.Origin+"/find-in-page"]);
        await Until(()=>ready,"local Find text loaded in the production shell");
        typeof(MainWindow).GetMethod("OpenFind",methods)!.Invoke(window,null);
        await Until(()=>bar.IsVisible&&input.IsKeyboardFocused,"opening Find focuses the native editor");
        input.Text="FIND-LINO";
        await Until(()=>count.Text=="1 / 2"&&buttons[0].IsEnabled&&buttons[1].IsEnabled,
            "typing without Enter highlights matches and enables both controls");
        KeyDown(input,source,Key.Down);
        await Until(()=>count.Text=="2 / 2","Down advances a match from the Find input");
        KeyDown(input,source,Key.Up);
        await Until(()=>count.Text=="1 / 2","Up selects the previous match");
        KeyDown(input,source,Key.Enter);
        await Until(()=>count.Text=="2 / 2","Enter advances the active match");
        input.Text="not present anywhere";
        await Until(()=>(count.Text is "No matches" or "无匹配")&&!buttons[0].IsEnabled&&!buttons[1].IsEnabled,
            "unmatched input disables navigation and reports no matches");
        input.Clear();
        Check(count.Text==""&&!buttons[0].IsEnabled&&!buttons[1].IsEnabled,"clearing input clears local find status");
        KeyDown(input,source,Key.Escape);
        await Until(()=>!bar.IsVisible,"Escape closes the real Find bar");
    }

    static async Task RunContentFullscreen(MainWindow window)
    {
        using var fixture = new ContentFullscreenFixture();
        var surface = Find<TabSurface>(window,"Surface");
        var caption = Find<FrameworkElement>(window,"WindowCaption");
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!;
        var open = typeof(MainWindow).GetMethod("OpenExternalAddress",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var observed=new Dictionary<string,TabPageState>();
        surface.PageChanged+=p=>observed[p.TabId]=p;
        async Task Observe(Func<bool> ok,string label)
        {
            var deadline = DateTime.UtcNow.AddSeconds(55);
            while(!ok() && !observed.Values.Any(p=>p.Error!=null) && DateTime.UtcNow<deadline)
                await Task.Delay(50);
            Check(ok(),label + (observed.Values.FirstOrDefault(p=>p.Error!=null)?.Error is {} error ? ": "+error : ""));
        }
        bool State(string title) => observed.Values.Any(v=>v.Title==title&&!v.IsLoading&&v.Error==null);
        const string entered = "Fullscreen fixture entered", exited = "Fullscreen fixture exited";
        open.Invoke(window,[fixture.Origin+"/fullscreen"]);
        await Observe(()=>State("Fullscreen fixture ready"),"local fullscreen fixture loaded on the production shell");

        Console.WriteLine("Click Enter page fullscreen. A real click is needed for browser fullscreen permission.");
        await Observe(()=>State(entered)&&!caption.IsVisible,"page fullscreen took ownership of the native frame");
        KeyDown(window,source,Key.F11);
        await Observe(()=>State(exited)&&caption.IsVisible,"F11 exits both the document and frame");
        await Task.Delay(350);
        Check(caption.IsVisible,"a queued event did not undo the explicit F11 exit");

        KeyDown(window,source,Key.F11);
        await Observe(()=>!caption.IsVisible,"F11 opens independent frame-only fullscreen");
        Console.WriteLine("Click Enter page fullscreen again, then click Leave page fullscreen.");
        await Observe(()=>State(entered),"document entered inside the user-owned fullscreen window");
        await Observe(()=>State(exited),"document exited independently");
        Check(!caption.IsVisible,"page exit did not dismiss user-owned fullscreen");
        KeyDown(window,source,Key.F11);
        await Observe(()=>caption.IsVisible,"F11 restores the frame-only fullscreen window");

        Console.WriteLine("Click Enter page fullscreen one more time; the fixture will then open a second local tab.");
        await Observe(()=>State(entered)&&!caption.IsVisible,"page regained fullscreen ownership");
        open.Invoke(window,[fixture.Origin+"/next"]);
        await Observe(()=>State("Fullscreen fixture next tab")&&State(exited)&&caption.IsVisible,
            "switching tabs restores native chrome and exits the departing document");
    }

    static async Task Run(MainWindow window)
    {
        var caption = Find<FrameworkElement>(window, "WindowCaption");
        var drag = Find<FrameworkElement>(window, "CaptionDragRegion");
        var minimize = Find<Button>(window, "CaptionMinimizeButton");
        var maximize = Find<Button>(window, "CaptionMaximizeButton");
        var close = Find<Button>(window, "CaptionCloseButton");
        var viewport = Find<FrameworkElement>(window, "Viewport");
        var hwnd = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("Lino window has no HWND source.");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        VerifyFrameMaterial(window,false,"initial post-layout material (before manual theme or resize)");
        if (SystemParameters.HighContrast)
        {
            await VerifyTheme(window,"System");
            Console.WriteLine("SKIP standard Light/Dark comparison: system contrast theme is enabled.");
        }
        else
        {
            var light=await VerifyTheme(window,"Light");
            var dark=await VerifyTheme(window,"Dark");
            var restored=await VerifyTheme(window,"Light");
            Check(Luma(light.Background)>Luma(dark.Background) && Luma(dark.Text)>Luma(light.Text) && light==restored,
                "Fluent switches real surfaces and ink in both directions, including back to Light");
            await VerifyTheme(window,"System");
            await VerifyTheme(window,"Light");
        }
        await VerifyFloatingRail(window,source);
        await VerifyFloatingAddress(window,source);
        await VerifyLaunchers(window,source);
        await MenuChromeFixture.Verify(window);
        ToolWindowSmokeFixture.Run(window);
        await ProxySubscriptionImportFixture.RunAsync(window);
        await MediaPinSmokeFixture.Run();
        var normal = new Rect(window.Left, window.Top, window.Width, window.Height);
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        int tolerance = Math.Max(3, (int)Math.Ceiling(8 * scale));
        RectI win = WindowBounds(hwnd);
        var targets=CaptionTargets(window);
        Check(caption.IsVisible && targets.Min.Y < viewport.PointToScreen(default).Y,
            "content viewport does not consume the title controls in normal mode");
        double bandY=targets.Min.Y;
        double from=Math.Max(drag.PointToScreen(default).X,win.Left+12*scale);
        double to=targets.Bounds.Left-12*scale;
        bool foundRunway=false;
        for(double x=from; x+8*scale<to; x+=4*scale)
        {
            if(Hit(hwnd,new Point(x,bandY))!=2 || Hit(hwnd,new Point(x+8*scale,bandY))!=2)continue;
            foundRunway=true;break;
        }
        Check(foundRunway,"an exposed title-band runway returns native HTCAPTION");
        Check(Hit(hwnd, new Point(win.Left + 2, (win.Bottom + win.Top) / 2)) == 10,
            "left frame is native HTLEFT");
        Check(targets.Min.X < targets.Max.X && targets.Max.X < targets.Close.X &&
            targets.Close.X > win.Left + (win.Right-win.Left) * .75,
            "Windows caption buttons are ordered at top right");
        Check(Hit(hwnd,targets.Min)==1&&Hit(hwnd,targets.Close)==1,
            "custom minimize and close are actual client targets, not title drag");
        int maximizeHit=Hit(hwnd,targets.Max);
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            Check(maximizeHit == 9,"Windows 11 maximize hit is native HTMAXBUTTON");
        if (maximizeHit == 9)
            Console.WriteLine("PASS HTMAXBUTTON is available to Windows Snap (flyout still needs visual check)");
        else if (maximizeHit == 1)
            Console.WriteLine("MANUAL maximize is client-area: check Win+Z and hover Snap separately");
        else
            throw new InvalidOperationException("Maximize center became a title/resize hit: " + maximizeHit);

        Invoke(minimize);
        await Until(() => window.WindowState == WindowState.Minimized, "caption minimize changes actual window state");
        Sys(hwnd, 0xF120);
        await Until(() => window.WindowState == WindowState.Normal, "native restore from minimize");
        VerifyFrameMaterial(window,false,"restored after minimize");
        Invoke(maximize);
        await Until(() => window.WindowState == WindowState.Maximized, "caption maximize changes actual window state");
        VerifyFrameMaterial(window,false,"maximized");
        var monitor = Monitor(hwnd);
        win = VisibleBounds(hwnd);
        Check(Near(win,monitor.Work,tolerance), "maximized visible frame uses monitor work area");
        targets=CaptionTargets(window);
        Check(caption.IsVisible && targets.Close.Y < viewport.PointToScreen(default).Y &&
              Hit(hwnd,targets.Close)==1,
            "maximized content does not cover or consume caption buttons");

        KeyDown(window,source,Key.F11);
        await Until(() => !caption.IsVisible, "F11 hides title chrome for fullscreen");
        VerifyFrameMaterial(window,true,"fullscreen");
        var fullscreenFrame = VisibleBounds(hwnd);
        Check(Near(fullscreenFrame,Monitor(hwnd).Display,tolerance),
            "fullscreen uses entire monitor, not work area");
        var fullscreenTop = viewport.PointToScreen(default);
        Check(Math.Abs(fullscreenTop.X-fullscreenFrame.Left) <= tolerance &&
              Math.Abs(fullscreenTop.Y-fullscreenFrame.Top) <= tolerance,
            "fullscreen viewport regains monitor-edge insets");
        KeyDown(window,source,Key.F11);
        await Until(() => caption.IsVisible && window.WindowState == WindowState.Maximized,
            "fullscreen exit restores previous maximized state and caption");
        VerifyFrameMaterial(window,false,"fullscreen to maximized");
        Check(Near(VisibleBounds(hwnd),Monitor(hwnd).Work,tolerance),
            "fullscreen exit restores monitor work-area bounds");
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            Check(Hit(hwnd,CaptionTargets(window).Max)==9,"fullscreen exit preserves the native maximize hit target");

        Sys(hwnd,0xF120);
        await Until(() => window.WindowState == WindowState.Normal, "native restore returns to normal");
        VerifyFrameMaterial(window,false,"restore normal");
        Check(Math.Abs(window.Width-normal.Width) <= 2 && Math.Abs(window.Height-normal.Height) <= 2,
            "restored window recovers previous size");
        KeyDown(window,source,Key.F11);
        await Until(() => !caption.IsVisible,"F11 can enter from restored state");
        VerifyFrameMaterial(window,true,"fullscreen from normal");
        KeyDown(window,source,Key.F11);
        await Until(() => caption.IsVisible && window.WindowState == WindowState.Normal,
            "F11 preserves normal state across round trip");
        VerifyFrameMaterial(window,false,"fullscreen to normal");
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            Check(Hit(hwnd,CaptionTargets(window).Max)==9,"normal fullscreen round trip preserves the native maximize hit target");

        bool closed = false;
        window.Closed += (_,_) => closed = true;
        Invoke(close);
        await Until(() => closed, "caption close closes the actual WPF window");
    }

    static async Task VerifyFloatingRail(MainWindow window,HwndSource source)
    {
        const BindingFlags internals=BindingFlags.NonPublic|BindingFlags.Instance;
        var settings=(BrowserSettings)typeof(MainWindow).GetField("settings",internals)!.GetValue(window)!;
        var preview=Find<Button>(window,"CaptionSidebarPreview");
        var pane=Find<Grid>(window,"RailPane");
        var shell=Find<Grid>(window,"ShellGrid");
        var viewport=Find<FrameworkElement>(window,"Viewport");
        var origin=viewport.PointToScreen(default);
        var viewportSize=viewport.RenderSize;
        Check(!pane.IsVisible&&preview.IsVisible,"a collapsed Home has a keyboard-accessible preview without a docked sidebar");
        Check(Hit(source.Handle,Center(preview))==1,"sidebar preview button is genuinely clickable, not a caption drag target");
        Invoke(preview);
        await Until(()=>pane.IsVisible&&pane.Parent!=shell,"caption preview mounts the real sidebar over Home");
        Check(PresentationSource.FromVisual(pane)!=source,"preview has separate HWND airspace from the web surface");
        Check(!settings.ShowSidebar&&viewport.RenderSize==viewportSize&&viewport.PointToScreen(default)==origin,
            "preview leaves saved pin state and viewport geometry unchanged");
        Check(pane.PointToScreen(default).X<origin.X+viewportSize.Width/2,"preview uses the left edge by default");
        KeyDown(window,source,Key.Escape);
        await Until(()=>!pane.IsVisible&&pane.Parent==shell,"Escape returns the same unpinned rail to its dock host");

        settings.SidebarRight=true;
        typeof(MainWindow).GetMethod("ApplyPreferences",internals)!.Invoke(window,null);
        Invoke(preview);
        await Until(()=>pane.IsVisible&&pane.Parent!=shell,"same sidebar opens at the configured opposite edge");
        var scale=VisualTreeHelper.GetDpi(window).DpiScaleX;
        Check(pane.PointToScreen(default).X+pane.ActualWidth*scale>origin.X+viewportSize.Width*scale-35*scale,
            "mirrored popup reaches the right side of the viewport");
        var header=Find<StackPanel>(window,"RailHeaderLeft");
        Invoke(header.Children.OfType<Button>().First());
        await Until(()=>pane.IsVisible&&pane.Parent==shell&&settings.ShowSidebar,"pin action moves the live popup pane back into the dock");
        Check(viewport.RenderSize.Width<viewportSize.Width-100,"docking, unlike preview, resizes the content");
        VerifyFrameMaterial(window,false,"right sidebar dock after actual layout");
        var originalWidth=settings.SidebarWidth;
        double beforeRail=pane.ActualWidth;
        settings.SidebarWidth=originalWidth+30;
        typeof(MainWindow).GetMethod("ApplyPreferences",internals)!.Invoke(window,null);
        await Until(()=>Math.Abs(pane.ActualWidth-beforeRail)>1,"sidebar resize changes actual arranged native material geometry");
        VerifyFrameMaterial(window,false,"sidebar resized at same main window width");
        settings.SidebarWidth=originalWidth;
        settings.SidebarRight=false;settings.ShowSidebar=false;
        typeof(MainWindow).GetMethod("ApplyPreferences",internals)!.Invoke(window,null);
        typeof(MainWindow).GetMethod("Render",internals | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null)!.Invoke(window,null);
    }

    static async Task VerifyFloatingAddress(MainWindow w,HwndSource source)
    {
        // Seed a synthetic current-tab record without starting a renderer or
        // contacting a website. All tested operations use the same real controls.
        const BindingFlags internals=BindingFlags.NonPublic|BindingFlags.Instance;
        object Field(string name)=>typeof(MainWindow).GetField(name,internals)!.GetValue(w)!;
        object? Call(string name,params object[] args)=>typeof(MainWindow).GetMethod(name,internals | BindingFlags.DeclaredOnly)!.Invoke(w,args);
        var session=(BrowserSession)Field("session");
        var cursor=(WindowSessions.View)Field("cursor");
        var profile=Field("profile");
        var windows=(WindowSessions)profile.GetType().GetProperty("Windows",internals)!.GetValue(profile)!;
        var space=session.Spaces.Single(s=>s.Id==cursor.SpaceId);
        var a=new TabState { Title="Fixture address A",Url="https://example.invalid/a?q=1" };
        var b=new TabState { Title="Fixture address B",Url="https://example.invalid/b?q=2" };
        space.Tabs.AddRange([a,b]);
        windows.Select(cursor,space.Id,a.Id);
        var settings=(BrowserSettings)Field("settings");
        settings.ShowToolbar=false;settings.SidebarRight=true;
        Call("ApplyPreferences");Call("Render");w.UpdateLayout();
        var toolbar=Find<Border>(w,"Toolbar");
        var dock=Find<Grid>(w,"ToolbarDock");
        var editor=Find<TextBox>(w,"AddressEdit");
        var viewport=Find<FrameworkElement>(w,"Viewport");
        var origin=viewport.PointToScreen(default);var size=viewport.RenderSize;
        Check(!toolbar.IsVisible,"right-sidebar toolbar preference really hides the normal address bar");
        Call("EditAddress");
        await Until(()=>toolbar.IsVisible&&editor.IsVisible&&toolbar.Parent!=dock,"focus-address command opens the existing editor inside the floating bar");
        Check(PresentationSource.FromVisual(toolbar)!=source,"floating address controls have a separate native HWND");
        Check(editor.Text==a.Url&&editor.SelectionLength==a.Url.Length,"current full address is selected for keyboard replacement");
        Check(viewport.RenderSize==size&&viewport.PointToScreen(default)==origin,"temporary address reveal does not resize or move the webpage");
        Check(Math.Abs(toolbar.PointToScreen(default).Y-origin.Y)<12*VisualTreeHelper.GetDpi(w).DpiScaleY,
            "temporary address bar is aligned to the top of browser content");
        Check(Call("SubmitInlineAddress","javascript:foo") is false&&editor.IsVisible,"invalid address stays in the editor");
        windows.Select(cursor,space.Id,b.Id);
        Check(Call("SubmitInlineAddress","https://example.invalid/not-sent") is false&&!editor.IsVisible,
            "a stale editor cannot submit its text into a different selected tab");
        KeyDown(w,source,Key.Escape);
        await Until(()=>!toolbar.IsVisible&&toolbar.Parent==dock,"Escape returns the same toolbar to its hidden dock");
        settings.SidebarRight=false;Call("ApplyPreferences");Call("Render");
        Check(Call("OpenFloatingAddress",true) is false,"hidden toolbar with left sidebar keeps the existing compact URL path");
        settings.ShowToolbar=true;Call("ApplyPreferences");Call("Render");
        Check(toolbar.IsVisible&&toolbar.Parent==dock,"restoring visibility uses the original address controls in the permanent dock");
        w.UpdateLayout();
        var display=Find<Button>(w,"AddressDisplay");
        var copy=Find<Button>(w,"AddressCopy");
        var well=Find<Border>(w,"AddressWell");
        var commandGroup=Find<Grid>(w,"AddressCommandGroup");
        var command=Find<StackPanel>(w,"ToolbarActions").Children.OfType<Button>().Single();
        var capsuleWidth=well.ActualWidth;
        Check(capsuleWidth>80&&capsuleWidth<=621&&well.CornerRadius==new CornerRadius(16),
            "docked address keeps a usable width and a capped capsule shape");
        var dpi=VisualTreeHelper.GetDpi(w).DpiScaleX;
        if(dock.ActualWidth>=660)
        {
            double center=dock.PointToScreen(new Point((dock.ActualWidth+dock.Margin.Right-dock.Margin.Left)/2,0)).X;
            Check(Math.Abs(Center(commandGroup).X-center)<3*dpi,"wide capsule and menu center as one group around the caption reserve");
        }

        double gap=command.PointToScreen(default).X-well.PointToScreen(new Point(capsuleWidth,0)).X;
        Check(gap>=2*dpi&&gap<=6*dpi,"menu button sits just after the capsule without a detached blank region");
        Check(Hit(source.Handle,Center(command))==1,"menu beside the capsule remains a native client hit target");
        var navigation=Find<StackPanel>(w,"NavButtons");
        var navIcons=navigation.Children.OfType<Button>().Take(4).ToArray();
        double navGap=well.PointToScreen(default).X-navigation.PointToScreen(new Point(navigation.ActualWidth,0)).X;
        Check(navGap>=0&&navGap<=8*dpi,"navigation ends immediately before the address capsule");
        Check(navIcons.Length==3 && navIcons.All(button=>button.Content is FrameworkElement { Width:20, Height:20 }),
            "refresh keeps the same vector viewport as navigation buttons after rendering a tab");
        var captionToggle=(Button)Field("sidebarToggle");
        Check(ReferenceEquals(captionToggle.Parent,Find<StackPanel>(w,"CaptionSidebarToggleSlot"))&&
            captionToggle.IsVisible&&Hit(source.Handle,Center(captionToggle))==1,
            "collapsed sidebar keeps a real client toggle in the fixed upper-left caption");
        Check(captionToggle.PointToScreen(default).X-w.PointToScreen(default).X<14*dpi,
            "collapsed toggle begins near the window's left edge");
        Check(Hit(source.Handle,Center(display))==1 && Hit(source.Handle,Center(copy))==1,
            "visible address controls in the permanent dock are not native caption drag targets");
        var captionTargets=CaptionTargets(w);
        Check(Hit(source.Handle,captionTargets.Close)==1&&
              !Overlaps(copy,captionTargets.Bounds)&&!Overlaps(display,captionTargets.Bounds),
            "visible address and window control groups do not overlap, even with the compact-layout fallback");
        static string CurrentText(Button button)
        {
            var label=((Panel)button.Content).Children.OfType<TextBlock>().Single();
            return new TextRange(label.ContentStart,label.ContentEnd).Text;
        }
        Check(CurrentText(display)==b.Url,"the default toolbar presents the whole URL");
        Check(copy.IsVisible&&new ButtonAutomationPeer(copy).GetPattern(PatternInterface.Invoke) is IInvokeProvider,
            "toolbar renders an accessible copy button next to its address");
        void VerifyDockedDragBand()
        {
            var nav=Find<StackPanel>(w,"NavButtons");
            var buttons=CaptionTargets(w);
            double rowY=Center(command).Y;
            double left=nav.PointToScreen(new Point(nav.ActualWidth,0)).X;
            double leftEnd=well.PointToScreen(default).X;
            double right=command.PointToScreen(new Point(command.ActualWidth,0)).X;
            double rightEnd=buttons.Bounds.Left;
            if(leftEnd-left>4*dpi)
                Check(Hit(source.Handle,new Point((left+leftEnd)/2,rowY))==2,
                    "space between navigation and the address capsule returns HTCAPTION");
            Check(rightEnd-right>6*dpi && Hit(source.Handle,new Point((right+rightEnd)/2,rowY))==2,
                "space between menu and window buttons returns HTCAPTION");
            var overflowHit=Hit(source.Handle,Center(command));
            var addressHit=Hit(source.Handle,Center(display));
            var navigationHit=Hit(source.Handle,Center(nav.Children.OfType<Button>().First()));
            var maximizeHit=Hit(source.Handle,buttons.Max);
            Check(overflowHit==1 && addressHit==1 && navigationHit==1 && maximizeHit==9,
                $"drag gaps do not steal browser input or Windows maximize ({w.WindowState}: menu={overflowHit}, address={addressHit}, nav={navigationHit}, max={maximizeHit})");
        }
        VerifyDockedDragBand();
        var normalFrame=WindowBounds(source.Handle);
        Check(Hit(source.Handle,new Point((normalFrame.Left+normalFrame.Right)/2,normalFrame.Top+2*dpi))==12,
            "title-band dragging preserves the native top resize edge");
        w.WindowState=WindowState.Maximized;
        await Until(()=>w.WindowState==WindowState.Maximized,"maximize for the toolbar drag-band probe");
        w.UpdateLayout();
        VerifyDockedDragBand();
        w.WindowState=WindowState.Normal;
        await Until(()=>w.WindowState==WindowState.Normal,"restore after the toolbar drag-band probe");
        w.UpdateLayout();
        Call("ToggleFullAddress");w.UpdateLayout();
        var compactText=CurrentText(display);
        Check(!settings.ShowFullAddress&&compactText=="example.invalid / Fixture address B",
            $"the real menu action switches the live toolbar to host and title (full={settings.ShowFullAddress}, text={compactText})");
        Check(AutomationProperties.GetHelpText(display)==b.Url,"compact presentation retains the exact URL for inspection");
        Call("EditAddress");
        Check(editor.Text==b.Url&&!copy.IsVisible,"Ctrl+L path still edits the full address and hides the read-only copy button");
        w.UpdateLayout();
        Check(well.BorderThickness==new Thickness(1)&&editor.BorderThickness==new Thickness(0)&&
            Equals(editor.GetValue(Border.CornerRadiusProperty),new CornerRadius(16))&&
            editor.Template.FindName("PART_ContentHost",editor) is ScrollViewer&&
            Math.Abs(well.ActualWidth-capsuleWidth)<1,"editing preserves one capsule boundary and a live native text host");
        KeyDown(w,source,Key.Escape);
        // The editor also handles Escape on its own routed path. This fixture
        // only tests the resulting actual controls, never the system clipboard.
        Call("EndAddressEdit");
        // Preserve the hidden-sidebar design, then test the actual expanded lane.
        var toggleBeforeExpand=captionToggle.PointToScreen(default);
        settings.ShowToolbar=true;settings.ShowSidebar=true;Call("ApplyPreferences");Call("Render");w.UpdateLayout();
        Check(ReferenceEquals(captionToggle.Parent,Find<StackPanel>(w,"CaptionSidebarToggleSlot"))&&
            (captionToggle.PointToScreen(default)-toggleBeforeExpand).Length<1&&
            Find<StackPanel>(w,"RailHeaderLeft").Margin.Left>=32&&
            Hit(source.Handle,Center(captionToggle))==1,
            "expanding the sidebar keeps the original toggle at the same physical point and offsets the Space label");
        Check(well.ActualWidth<=561&&well.MaxWidth==560,"expanded sidebar caps the address field at 560 device-independent pixels");
        double visibleCenter=dock.PointToScreen(new Point(dock.ActualWidth/2,0)).X;
        Check(Math.Abs(Center(commandGroup).X-visibleCenter)<3*VisualTreeHelper.GetDpi(w).DpiScaleX,
            "expanded toolbar centers inside the usable content lane before caption controls");
        ((BrowserStore)Field("store")).RecordVisit(space.Id,"https://history-fixture.invalid/","History fixture");
        Call("EditAddress");editor.Text="";
        Call("RefreshAddressSuggestions");
        var popup=Field("addressPopup") as System.Windows.Controls.Primitives.Popup;
        Check(popup is { IsOpen:true,Child:Border }&&ReferenceEquals(popup.PlacementTarget,well),
            "real history flyout is anchored to the outside address well");
        var popupBorder=(Border)popup!.Child;
        Check(popupBorder.Background is SolidColorBrush opaque&&opaque.Color.A==255&&popupBorder.BorderThickness.Left==1,
            "real history suggestions have an opaque flyout surface and distinct edge");
        Call("EndAddressEdit");
        settings.ShowToolbar=false;settings.ShowSidebar=true;Call("ApplyPreferences");Call("Render");w.UpdateLayout();
        Check(CurrentText((Button)Field("compactAddressField"))=="example.invalid / Fixture address B" &&
            ((Button)Field("compactAddressCopy")).IsVisible,"hidden-toolbar sidebar reuses the same format and a visible copy affordance");
        Call("ToggleFullAddress");
        Check(settings.ShowFullAddress&&CurrentText((Button)Field("compactAddressField"))==b.Url,
            "the same menu preference controls compact and standard toolbar surfaces");
        settings.ShowToolbar=true;settings.ShowSidebar=false;
        Call("ApplyPreferences");
        windows.Select(cursor,space.Id,null);space.Tabs.Clear();
        Call("Render");
    }

    static async Task VerifyLaunchers(MainWindow w,HwndSource source)
    {
        const BindingFlags internals=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Field(string name)=>typeof(MainWindow).GetField(name,internals)!.GetValue(w);
        object? Call(string name,params object[] args)=>typeof(MainWindow).GetMethod(name,internals,null,args.Select(x=>x.GetType()).ToArray(),null)!.Invoke(w,args);
        var settings=(BrowserSettings)Field("settings")!;
        var session=(BrowserSession)Field("session")!;
        var cursor=(WindowSessions.View)Field("cursor")!;
        var profile=Field("profile")!;
        var windows=(WindowSessions)profile.GetType().GetProperty("Windows",internals)!.GetValue(profile)!;
        var space=session.Spaces.Single(s=>s.Id==cursor.SpaceId);
        var home=Find<ContentControl>(w,"HomeLauncherHost");
        var card=(Border)home.Content;
        var editor=Descendant<TextBox>(card)??throw new InvalidOperationException("Missing real Home text field.");
        var results=(card.Child as Panel)?.Children.OfType<Border>().Select(b=>b.Child).OfType<ScrollViewer>().SingleOrDefault()
            ??throw new InvalidOperationException("Missing launcher results host.");
        var surface=Find<TabSurface>(w,"Surface");
        Check(editor.IsVisible&&!results.IsVisible&&Field("launcher")==null,"Home shows native search and no modal");
        Check(Find<TextBlock>(w,"HomeTitle").Text.Length==5,"Home renders a live HH:mm clock");
        w.Activate();
        Call("OpenLauncher");
        await Until(()=>editor.IsKeyboardFocusWithin,"New Tab focuses the native search");
        var first=space.Tabs.Single(t=>t.Id==cursor.SelectedTab(space.Id));
        Check(first.Url=="lino://newtab"&&!surface.IsVisible&&Field("launcher")==null,
            "New Tab is a real selected tab with no WebView or popup");
        Check(ReferenceEquals(PresentationSource.FromVisual(editor),source),"Home editor stays inside the browser HWND");
        editor.Text="fixture search";
        await Until(()=>results.IsVisible,"typing shows local launcher results");
        var resultFace=(Border)results.Parent;
        Check(resultFace.Background is SolidColorBrush {Color.A:255}&&resultFace.Opacity==1,"suggestions have fully opaque backing independent of the ScrollViewer template");
        KeyDown(w,source,Key.Escape);
        await Until(()=>editor.IsVisible&&!editor.IsKeyboardFocusWithin&&!results.IsVisible&&editor.Text=="","Escape clears search");
        Call("OpenLauncher");
        await Until(()=>editor.IsKeyboardFocusWithin,"New Tab opens a second native tab");
        var second=space.Tabs.Single(t=>t.Id==cursor.SelectedTab(space.Id));
        Check(first.Id!=second.Id&&space.Tabs.Count==2&&Field("launcher")==null,"two native new tabs are independently closable");
        editor.Text="Google";
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Tab)
        {RoutedEvent=Keyboard.PreviewKeyDownEvent});
        Check(editor.Text==""&&AutomationProperties.GetName(editor).Contains("Google",StringComparison.Ordinal),"engine alias resolves");
        if(!(bool)Field("privateMode")!)
        {
            Check(settings.HomeShortcuts.Count==8&&Find<System.Windows.Controls.Primitives.UniformGrid>(w,"ShortcutTiles").Children.Count==8,"eight editable source-design shortcuts");
            space.Preferences[Lino.Core.Privacy.BrowserTimeDisplay.Preference]="Asia/Tokyo";
            Call("UpdateHomeClock");
            Check(Find<TextBlock>(w,"HomeRegion").Text.Contains("Tokyo"),"region follows the selected Space website timezone");
            space.Preferences.Remove(Lino.Core.Privacy.BrowserTimeDisplay.Preference);
            Call("UpdateHomeClock");
            Check(!Find<TextBlock>(w,"HomeRegion").IsVisible,"no invented region for system default");
            Call("SetHomeEditing",true);
            Check(Find<Border>(w,"HomeEditBar").IsVisible,"native edit controls open");
            var shortcut=settings.HomeShortcuts[0];
            Call("MoveHomeShortcut",shortcut,2);
            Check(settings.HomeShortcuts[2]==shortcut,"shortcut order updates the real settings");
            Call("SetHomeEditing",false);
            settings.HomeTheme="Dark";Call("ApplyHomePalette");
            Check(Luma(Solid(Find<ScrollViewer>(w,"Home").Background,"new tab dark surface"))<.14,"new tab own theme works");
            VerifyHomePixels(w,dark:true);
            settings.HomeTheme="Light";Call("ApplyHomePalette");VerifyHomePixels(w,dark:false);
            settings.HomeTheme="System";Call("ApplyHomePalette");
        }
        using var fixture=new ContentFullscreenFixture();
        TabPageState? loaded=null;
        surface.PageChanged+=p=>{if(p.TabId==second.Id.ToString()&&!p.IsLoading&&p.Url.StartsWith(fixture.Origin))loaded=p;};
        Call("FocusHomeSearch");editor.Text=fixture.Origin+"/next";
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        await Until(()=>loaded!=null&&surface.IsVisible,"local HTTP navigation from the native search",attempts:250);
        Check(cursor.SelectedTab(space.Id)==second.Id&&space.Tabs.Count==2&&second.Url.StartsWith(fixture.Origin),"navigation replaces the selected native tab rather than adding another");
        Call("OpenLauncher");
        await Until(()=>editor.IsKeyboardFocusWithin&&!surface.IsVisible,"New Tab over a real webpage selects the native page without a popup");
        var third=space.Tabs.Single(t=>t.Id==cursor.SelectedTab(space.Id));
        Check(third.Url=="lino://newtab"&&space.Tabs.Count==3,"third new tab owns separate ID");
        Call("CloseTab",third);
        await Until(()=>cursor.SelectedTab(space.Id)!=third.Id,"closing a native tab selects a previous tab");
        Call("CloseTab",second);Call("CloseTab",first);
        await Until(()=>space.Tabs.Count==0&&editor.IsVisible,"closed tabs return to the native empty-space page");
    }
    static void VerifyHomePixels(MainWindow w,bool dark)
    {
        if(SystemParameters.HighContrast)return;
        w.UpdateLayout();
        var root=Find<Border>(w,"Card");
        var content=Find<Grid>(w,"ContentGrid");
        Check(root.CornerRadius==new CornerRadius(0)&&content.Clip==null,"new tab and native pages use one square workspace");
        var frame=Find<Grid>(w,"BrowserFrame");
        var bounds=root.TransformToAncestor(frame).TransformBounds(new Rect(new Point(),root.RenderSize));
        int width=(int)Math.Ceiling(frame.ActualWidth),height=(int)Math.Ceiling(frame.ActualHeight);
        int left=(int)Math.Ceiling(bounds.Left)+1,right=(int)Math.Floor(bounds.Right)-2;
        int top=(int)Math.Ceiling(bounds.Top)+1,bottom=(int)Math.Floor(bounds.Bottom)-2;
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(frame);
        foreach(var (x,y) in new[]{(left,top),(right,top),(left,(top+bottom)/2),(right,(top+bottom)/2),(left,bottom),(right,bottom)})
        {
            byte[] pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
            Check(pixel[3]==255 && (dark?pixel[0]<48&&pixel[1]<48&&pixel[2]<48:pixel[0]>225&&pixel[1]>225&&pixel[2]>225),
                (dark?"dark":"light")+$" gradient visible pixel stays in prototype palette ({x},{y}: B={pixel[0]},G={pixel[1]},R={pixel[2]},A={pixel[3]})");
        }
    }

    static T? Descendant<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T target)return target;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(Descendant<T>(VisualTreeHelper.GetChild(root,i)) is {} child)return child;
        return null;
    }

    static async Task<(Color Background,Color Text)> VerifyTheme(MainWindow w,string theme)
    {
        // Exercise the production theme path on the actual visual tree. A Fluent
        // resource with good contrast does not prove that the visible shell uses it.
        const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var settings = (BrowserSettings)typeof(MainWindow).GetField("settings",privateInstance)!.GetValue(w)!;
        settings.Theme = theme;
        typeof(MainWindow).GetMethod("ApplyTheme",privateInstance)!.Invoke(w,null);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();

        var frame=Find<Grid>(w,"BrowserFrame");
        var toolbar=Find<Border>(w,"Toolbar");
        var home=Find<ScrollViewer>(w,"Home");
        Check(home.IsVisible&&!toolbar.IsVisible,theme+" Home does not show duplicate address chrome");
        var workspace=Find<Border>(w,"Card");
        var seam=Find<Border>(w,"PageSeam");
        double inset=SystemParameters.HighContrast?0:5;
        Check(workspace.BorderThickness==new Thickness(0)&&workspace.CornerRadius==new CornerRadius(0)&&seam.CornerRadius==workspace.CornerRadius&&
            workspace.Margin.Left==inset&&workspace.Margin.Right==inset&&workspace.Margin.Bottom==inset&&
            !seam.IsHitTestVisible&&workspace.Effect is null&&
            seam.Visibility==(SystemParameters.HighContrast?Visibility.Collapsed:Visibility.Visible),
            theme+" workspace has a narrow independent seam with matching workspace radius");
        Color frameFill=Solid(frame.Background,"actual shell background");
        Color baseFill=Solid(w.Background,"actual window backing");
        Color surface=Solid(home.Background,"actual Home surface");
        bool mica=frameFill.A==0;
        Check(surface.A==255 && (mica?baseFill.A==0:frameFill.A==255&&baseFill.A==255),
            theme+" only the chrome may expose native backdrop; the Home surface remains opaque");
        if(mica)frameFill=Solid(w.FindResource("LinoSurfaceWindow"),"solid fallback for contrast checks");
        if (theme=="Light" && !SystemParameters.HighContrast)
            Check(Luma(frameFill)>.72 && Luma(surface)>.80, "Light visible surfaces remain light");
        if (theme=="Dark" && !SystemParameters.HighContrast)
            Check(Luma(frameFill)<.11 && Luma(surface)<.14, "Dark visible surfaces remain dark");

        VerifyFrameMaterial(w,false,theme);

        Color ink=Composite(Solid(w.Foreground,"actual window foreground"),surface);
        if(!SystemParameters.HighContrast)
        {
            var caption=Find<Button>(w,"CaptionMinimizeButton");
            Color glyph=Composite(Solid(caption.Foreground,"caption foreground"),frameFill);
            Color title=Composite(Solid(Find<TextBlock>(w,"HomeTitle").Foreground,"Home title foreground"),surface);
            var host=Find<ContentControl>(w,"HomeLauncherHost");
            var editor=Descendant<TextBox>(host) ?? throw new InvalidOperationException("Home input not attached.");
            Color field=Composite(Solid(editor.Background,"Home input fill"),surface);
            Color typed=Composite(Solid(editor.Foreground,"Home input foreground"),field);
            Check(Contrast(ink,surface)>=4.5 && Contrast(glyph,frameFill)>=4.5 &&
                Contrast(title,surface)>=4.5 && Contrast(typed,field)>=4.5,
                theme+" the real shell glyph, Home text, and input foreground remain readable");
        }
        return (surface,ink);
    }

    static void VerifyFrameMaterial(MainWindow w,bool fullscreen,string phase)
    {
        var hwnd=new WindowInteropHelper(w).Handle;
        var target=HwndSource.FromHwnd(hwnd)?.CompositionTarget??throw new InvalidOperationException("Missing native frame target.");
        bool native=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)&&!SystemParameters.HighContrast&&!fullscreen&&
            DwmIsCompositionEnabled(out bool composed)>=0&&composed;
        var frame=Find<Grid>(w,"BrowserFrame");
        var card=Find<Border>(w,"Card");
        var home=Find<ScrollViewer>(w,"Home");
        var chrome=WindowChrome.GetWindowChrome(w);
        Check((GetWindowLong(hwnd,-20)&0x80000)==0&&!w.AllowsTransparency,phase+" main HWND is not layered");
        Check(Solid(card.Background,"workspace surface").A==255&&Solid(home.Background,"Home surface").A==255,
            phase+" webpage workspace and Home remain opaque");
        Check(fullscreen?chrome==null:chrome is {UseAeroCaptionButtons:false}&&chrome.GlassFrameThickness==new Thickness(0),
            phase+" zero WindowChrome glass preserves one custom caption owner without full-glass native buttons");
        var custom=new[]{"CaptionMinimizeButton","CaptionMaximizeButton","CaptionCloseButton"}.Select(n=>Find<Button>(w,n)).ToArray();
        Check(custom.All(x=>fullscreen?!x.IsVisible:x.IsVisible),phase+" one visible custom caption group (hidden in fullscreen)");
        if(!fullscreen)
        {
            var targets=CaptionTargets(w);
            Check(Hit(hwnd,targets.Min)==1&&Hit(hwnd,targets.Max)==9&&Hit(hwnd,targets.Close)==1,phase+" actual custom caption min/max/close remain clickable and Snap-ready");
        }
        if(native)
        {
            var margin=typeof(MainWindow).GetField("lastMaterial",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(w);
            var rect=card.TransformToAncestor(frame).TransformBounds(new Rect(new Point(),card.RenderSize));
            var dpi=VisualTreeHelper.GetDpi(w);
            var expected=((int)Math.Ceiling(Math.Max(0,rect.Left)*dpi.DpiScaleX),(int)Math.Ceiling(Math.Max(0,frame.ActualWidth-rect.Right)*dpi.DpiScaleX),
                (int)Math.Ceiling(Math.Max(0,rect.Top)*dpi.DpiScaleY),(int)Math.Ceiling(Math.Max(0,frame.ActualHeight-rect.Bottom)*dpi.DpiScaleY),false);
            Check(margin is ValueTuple<int,int,int,int,bool> actual&&actual.Equals(expected),phase+" applied material request uses the real arranged Card physical bounds");
        }
        byte alpha=(byte)(native?0:255);
        Check(Solid(frame.Background,"shell background").A==alpha&&Solid(w.Background,"window background").A==alpha&&target.BackgroundColor.A==alpha,
            phase+" HWND target and visible shell use the correct native/solid backing");
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            int result=GetBackdrop(hwnd,38,out var backdrop,sizeof(int));
            Check(result>=0&&backdrop==(native?2:1),phase+" DWM attribute confirms "+(native?"standard Mica":"no backdrop"));
        }
    }

    static Color Solid(object? brush,string role) => brush is SolidColorBrush solid ? solid.Color :
        throw new InvalidOperationException("Expected a solid-color brush for "+role+".");

    static Color Composite(Color front,Color back)
    {
        static byte Merge(byte f,byte b,byte a) => (byte)((f*a+b*(255-a)+127)/255);
        return Color.FromRgb(Merge(front.R,back.R,front.A),Merge(front.G,back.G,front.A),Merge(front.B,back.B,front.A));
    }
    static double Luma(Color c)
    {
        static double Channel(byte b) { double s = b / 255.0; return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055,2.4); }
        return .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
    }
    static double Contrast(Color a,Color b)
    {
        double x = Luma(a), y = Luma(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }

    static T Find<T>(MainWindow w, string name) where T:FrameworkElement =>
        w.FindName(name) as T ?? throw new InvalidOperationException("Chrome element missing: " + name);

    static Point Center(FrameworkElement el) => el.PointToScreen(new Point(el.ActualWidth / 2, el.ActualHeight / 2));

    private sealed record CaptionProbe(Point Min,Point Max,Point Close,Rect Bounds);
    static CaptionProbe CaptionTargets(MainWindow w)
    {
        var buttons=new[]{"CaptionMinimizeButton","CaptionMaximizeButton","CaptionCloseButton"}.Select(n=>Find<Button>(w,n)).ToArray();
        Check(buttons.All(button=>button.IsVisible&&button.ActualWidth>0),"custom caption group is arranged and visible");
        var bounds=ElementBounds(buttons[0]);foreach(var button in buttons.Skip(1))bounds.Union(ElementBounds(button));
        return new(Center(buttons[0]),Center(buttons[1]),Center(buttons[2]),bounds);
    }
    static Rect ElementBounds(FrameworkElement element)=>new(element.PointToScreen(default),element.PointToScreen(new Point(element.ActualWidth,element.ActualHeight)));
    static bool Overlaps(FrameworkElement element,Rect bounds)
    {
        Rect overlap=Rect.Intersect(ElementBounds(element),bounds);
        return !overlap.IsEmpty&&overlap.Width>1&&overlap.Height>1;
    }

    static bool Overlaps(FrameworkElement a,FrameworkElement b)
    {
        static Rect Bounds(FrameworkElement element) => new(element.PointToScreen(default),
            element.PointToScreen(new Point(element.ActualWidth,element.ActualHeight)));
        Rect overlap=Rect.Intersect(Bounds(a),Bounds(b));
        return !overlap.IsEmpty && overlap.Width>1 && overlap.Height>1;
    }

    static void Invoke(Button b)
    {
        if (new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is not IInvokeProvider provider)
            throw new InvalidOperationException("Caption button has no accessibility invoke action.");
        provider.Invoke();
    }

    static void KeyDown(UIElement w, HwndSource s, Key key)
    {
        // Exercise the WPF handler without injecting desktop-wide keystrokes.
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,s,Environment.TickCount,key)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    static async Task Until(Func<bool> done, string label, int attempts = 75)
    {
        for (int i = 0; i < attempts && !done(); i++) await Task.Delay(40);
        Check(done(), label);
        // Allow DWM and client layout to settle following a synchronous state transition.
        await Task.Delay(160);
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    static bool Near(RectI a,RectI b,int t) => Math.Abs(a.Left-b.Left)<=t && Math.Abs(a.Right-b.Right)<=t &&
        Math.Abs(a.Top-b.Top)<=t && Math.Abs(a.Bottom-b.Bottom)<=t;
    static int Hit(nint hwnd, Point p)
    {
        int lparam = unchecked((int)(((uint)(ushort)(short)Math.Round(p.Y) << 16) | (ushort)(short)Math.Round(p.X)));
        return (int)SendMessage(hwnd,0x84,0,lparam);
    }
    static void Sys(nint hwnd, int command) => SendMessage(hwnd,0x112,command,0);
    static RectI WindowBounds(nint hwnd) => GetWindowRect(hwnd,out var r) != 0 ? r :
        throw new InvalidOperationException("Could not query the Lino window bounds.");
    static RectI VisibleBounds(nint hwnd) => DwmGetWindowAttribute(hwnd,9,out var r,Marshal.SizeOf<RectI>()) == 0
        ? r : WindowBounds(hwnd);
    static MonitorInfo Monitor(nint hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info) == 0)
            throw new InvalidOperationException("Could not query the test monitor.");
        return info;
    }

    [StructLayout(LayoutKind.Sequential)] struct RectI { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public RectI Display, Work; public int Flags; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern nint SendMessage(nint hwnd,uint msg,nint w,nint l);
    [DllImport("user32.dll")] static extern int GetWindowRect(nint hwnd,out RectI rect);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern int GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out RectI rect,int size);
    [DllImport("dwmapi.dll", EntryPoint="DwmGetWindowAttribute")] static extern int GetBackdrop(nint hwnd,int attribute,out int value,int size);
    [DllImport("dwmapi.dll")] static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(nint hwnd,int index);
}
