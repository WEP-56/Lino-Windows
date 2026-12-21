using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Engine.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.WindowSessionsSmoke;

// Hosted-only hover proof using the actual product chrome, native mouse
// positions and a browser-owned synthetic title refresh. No screenshot or real
// browsing profile is needed; opacity + hit-testing are inspected together.
internal static class NativeCloseHoverSmoke
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    internal static int Run()
    {
        if(!NativeDragInput.Hosted||SystemParameters.WorkArea.Width<680||SystemParameters.WorkArea.Height<540)
        {
            Console.WriteLine("UNSUPPORTED: requires disposable interactive github-hosted Windows with visible fixture space.");
            return 78;
        }
        string folder=Path.Combine(Path.GetTempPath(),"Lino-CloseHover-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"session.db");
        string origin="http://hover-"+Guid.NewGuid().ToString("N")+".invalid";
        string url=origin+"/route?phase=hover";
        using var proxy=new ProxyFixture("Hovered fixture source",origin:origin);
        Guid spaceId,activeId,hoverId;
        const string hoverTitle="Hover sentinel tab";
        using(var store=new BrowserStore(path))
        {
            var settings=store.LoadSettings();settings.OnboardingComplete=true;settings.AgentEnabled=false;
            settings.RestoreSession=true;settings.ShowSidebar=true;settings.ShowToolbar=true;settings.SidebarRight=false;
            settings.TabHoverPreviewEnabled=true;settings.SidebarWidth=260;settings.Language="en";
            store.SaveSettings(settings);
            var model=store.LoadSession();var space=model.Spaces[0];
            spaceId=space.Id;space.Preferences[ProxyEndpoint.Preference]=proxy.Endpoint;
            var active=new TabState{Title="Active fixture page",Url=url};
            var hover=new TabState{Title=hoverTitle,Url="about:blank"};
            activeId=active.Id;hoverId=hover.Id;
            space.Tabs.AddRange([active,hover]);space.SelectedTabId=activeId;store.SaveSession(model);
        }

        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        app.Startup+=async (_,_)=>{
            int rc=0;IDisposable? profile=null;MainWindow? window=null;
            try
            {
                var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",true)!;
                profile=(IDisposable)profileType.GetConstructor(Members,null,[typeof(string),typeof(BrowserSettings)],null)!.Invoke([path,null]);
                window=(MainWindow)typeof(MainWindow).GetConstructor(Members,null,[profileType],null)!.Invoke([profile]);
                window.Width=650;window.Height=520;
                window.WindowStartupLocation=WindowStartupLocation.Manual;
                window.Left=SystemParameters.WorkArea.Left+10;window.Top=SystemParameters.WorkArea.Top+10;
                var surface=(TabSurface)window.FindName("Surface");
                surface.ConfigureProfileRoot(Path.Combine(folder,"WebView2"));
                window.Show();window.Activate();
                var hwnd=new WindowInteropHelper(window).Handle;
                var hasReady=typeof(TabSurface).GetMethod("HasReadyDocument",Members)!;
                CoreWebView2? core=null;
                await Until(()=>{
                    core=((Grid)surface.Content).Children.OfType<WebView2>().SingleOrDefault(v=>v.IsVisible)?.CoreWebView2;
                    return core?.Source==url&&(bool)hasReady.Invoke(surface,[spaceId.ToString(),activeId.ToString(),url])!;
                },"owned active WebView2 ready",25);
                var focusDeadline=DateTime.UtcNow.AddSeconds(3);
                while(!window.IsActive||!NativeDragInput.Foreground(hwnd))
                {
                    if(DateTime.UtcNow>focusDeadline)throw new NativeDragInput.Unsupported("exact fixture foreground unavailable");
                    await Task.Delay(50);
                }
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                window.UpdateLayout();
                TabRow Current()=>FindRow(window,hoverTitle);
                FrameworkElement Elsewhere()=>((Panel)window.FindName("TabList")).Children.OfType<Button>().First();
                Point RowPoint()
                {
                    var row=Current();
                    if(PresentationSource.FromVisual(row.Item)==null||row.Item.ActualWidth<60||row.Item.ActualHeight<20)
                        throw new InvalidOperationException("Current fixture row has no valid presented geometry.");
                    var point=row.Item.PointToScreen(new Point(42,row.Item.ActualHeight/2));
                    if(window.InputHitTest(window.PointFromScreen(point)) is not DependencyObject hit||!Inside(hit,row.Grid))
                        throw new InvalidOperationException("Exact intended point does not hit current row: "+Describe(window,row,point));
                    return point;
                }
                Point ClosePoint()=>Centre(Current().Close);
                async Task Reveal(string label)
                {
                    var point=RowPoint();
                    Console.WriteLine("Before native hover: "+Describe(window,Current(),point));
                    NativeDragInput.Hover(hwnd,point);
                    try {await Until(()=>Visible(Current())&&Current().Grid.IsMouseOver,label);}
                    catch(TimeoutException)
                    {
                        Console.Error.WriteLine("After hover timeout: "+Describe(window,Current(),point));throw;
                    }
                }

                NativeDragInput.Hover(hwnd,Centre(Elsewhere()));
                await Until(()=>Hidden(Current())&&Elsewhere().IsMouseOver,"non-hovered close is both invisible and non-hit-testable");
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                await Reveal("native pointer hover reveals close");
                await Task.Delay(1300); // longer than previous fade and tooltip delay
                Check(Visible(Current())&&Current().Grid.IsMouseOver,"close remains visible/hittable beyond completed hover animations");

                // Each title change emits real WebView2 page metadata and
                // queues production Render. Pointer stays physically still.
                // Resolve current visual each time; don't accidentally inspect
                // a removed row and pass with obsolete state.
                for(int i=0;i<5;i++)
                {
                    Button old=Current().Close;
                    await core!.ExecuteScriptAsync("document.title='Fixture refresh "+i+"';");
                    await Until(()=>!ReferenceEquals(old,Current().Close),"real browser title refresh rebuilt the tab row");
                    await Until(()=>Visible(Current())&&Current().Grid.IsMouseOver,"stationary pointer reveals rebuilt close");
                    await Task.Delay(180);
                    Check(Visible(Current())&&Current().Grid.IsMouseOver,"rebuilt close stays visible after refresh and animation interval");
                }
                await Task.Delay(1800);
                Check(Visible(Current())&&Current().Grid.IsMouseOver,"sustained hover remains visible with tooltip and performance timer");

                NativeDragInput.Hover(hwnd,ClosePoint());
                await Until(()=>Current().Close.IsMouseOver&&Visible(Current()),"moving from title onto the close glyph keeps it visible");
                await Task.Delay(900);
                Check(Visible(Current())&&Current().Close.IsMouseOver,"close glyph stays visible under the pointer");
                NativeDragInput.Hover(hwnd,Centre(Elsewhere()));
                await Until(()=>Hidden(Current())&&!Current().Grid.IsMouseOver,"pointer leave hides close and disables its hit-test");
                await Task.Delay(500);
                Check(Hidden(Current()),"hidden close does not regain hit testing after animation interval");

                // Keyboard focus enters the row with the pointer elsewhere.
                var item=Current().Item;
                Keyboard.Focus(item);
                await Until(()=>Current().Grid.IsKeyboardFocusWithin&&Visible(Current()),"keyboard focus reveals close independently of mouse position");
                NativeDragInput.Tap(hwnd,0x09); // Tab to the close affordance
                await Until(()=>Current().Close.IsKeyboardFocused&&Visible(Current()),"close remains a keyboard-accessible tab stop");
                Keyboard.Focus(Elsewhere());
                await Until(()=>!Current().Grid.IsKeyboardFocusWithin&&Hidden(Current()),"keyboard focus leave restores both hidden and non-hittable state");

                // Close remains a live affordance and not an invisible region.
                await Reveal("hover again after keyboard traversal reveals close");
                NativeDragInput.Hover(hwnd,ClosePoint());
                await Until(()=>Current().Close.IsMouseOver&&Visible(Current()),"exact close target under native pointer");
                NativeDragInput.Click(hwnd,ClosePoint());
                var session=(BrowserSession)typeof(MainWindow).GetField("session",Members)!.GetValue(window)!;
                var space=session.Spaces.Single(s=>s.Id==spaceId);
                await Until(()=>space.Tabs.All(t=>t.Id!=hoverId),"native close click removed exactly the hovered logical tab");
                Check(space.Tabs.Count==1&&space.Tabs.Single().Id==activeId,"native close preserves unrelated active tab");
            }
            catch(NativeDragInput.Unsupported e){Console.WriteLine("UNSUPPORTED: "+e.Message);rc=78;}
            catch(Exception e){Console.Error.WriteLine(e);rc=1;}
            finally{window?.Close();profile?.Dispose();app.Shutdown(rc);}
        };
        int result=app.Run();
        for(int i=0;i<10;i++)
        {
            try{Directory.Delete(folder,true);break;}
            catch(IOException){Thread.Sleep(200);}
            catch(UnauthorizedAccessException){Thread.Sleep(200);}
        }
        return result;
    }

    private sealed record TabRow(Grid Grid,Button Item,Button Close);
    private static TabRow FindRow(MainWindow window,string title)
    {
        var grid=((Panel)window.FindName("TabList")).Children.OfType<Grid>()
            .Single(g=>g.Children.OfType<Button>().Any(b=>AutomationProperties.GetName(b)==title));
        var item=grid.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)==title);
        var close=grid.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="Close tab");
        return new(grid,item,close);
    }
    private static bool Inside(DependencyObject? element,DependencyObject root)
    {
        while(element!=null)
        {
            if(ReferenceEquals(element,root))return true;
            element=element is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(element):LogicalTreeHelper.GetParent(element);
        }
        return false;
    }
    private static string Describe(MainWindow win,TabRow row,Point intended)
    {
        var cursor=NativeDragInput.CursorPoint;
        string Name(object? element)=>element is DependencyObject d
            ? d.GetType().Name+"["+AutomationProperties.GetName(d)+"]":element?.GetType().Name??"null";
        var hit=win.InputHitTest(win.PointFromScreen(intended));
        var nativeHit=Mouse.DirectlyOver;
        var origin=PresentationSource.FromVisual(row.Item)==null?new Point(-1,-1):row.Item.PointToScreen(new Point(0,0));
        var opacitySource=DependencyPropertyHelper.GetValueSource(row.Close,UIElement.OpacityProperty);
        var hitSource=DependencyPropertyHelper.GetValueSource(row.Close,UIElement.IsHitTestVisibleProperty);
        return $"intended={intended}, cursor={cursor}, row origin={origin}, size={row.Item.ActualWidth}x{row.Item.ActualHeight}, hit={Name(hit)}, inRow={Inside(hit as DependencyObject,row.Grid)}, mouse={Name(nativeHit)}, inRow={Inside(nativeHit as DependencyObject,row.Grid)}, " +
            $"hover grid/item/close={row.Grid.IsMouseOver}/{row.Item.IsMouseOver}/{row.Close.IsMouseOver}, keyboard={row.Grid.IsKeyboardFocusWithin}, visible={row.Close.IsVisible}, opacity={row.Close.Opacity} ({opacitySource.BaseValueSource},animated={opacitySource.IsAnimated}), hitTest={row.Close.IsHitTestVisible} ({hitSource.BaseValueSource}), enabled={row.Close.IsEnabled}";
    }
    private static Point Centre(FrameworkElement element)=>element.PointToScreen(new Point(element.ActualWidth/2,element.ActualHeight/2));
    private static bool Visible(TabRow row)=>row.Close.IsVisible&&row.Close.IsHitTestVisible&&row.Close.Opacity>.999&&
        PresentationSource.FromVisual(row.Close)!=null&&row.Close.ActualWidth>0&&row.Close.ActualHeight>0;
    private static bool Hidden(TabRow row)=>!row.Close.IsHitTestVisible&&row.Close.Opacity<.001&&
        PresentationSource.FromVisual(row.Close)!=null;
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);}
    private static async Task Until(Func<bool> done,string message,int seconds=5)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try{while(!done())await Task.Delay(50,timeout.Token);}
        catch(OperationCanceledException e){throw new TimeoutException(message,e);}
        Console.WriteLine("PASS "+message);
    }
}
