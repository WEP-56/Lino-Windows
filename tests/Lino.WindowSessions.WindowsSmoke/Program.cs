using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Engine.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.WindowSessionsSmoke;

/// <summary>Interactive Windows test using two real normal windows against an isolated profile.</summary>
internal static class Program
{
    private const BindingFlags Internal=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    [STAThread]
    private static int Main(string[] args)
    {
        if(args.SequenceEqual(["--drag"]))return DragInteractionsSmoke.Run();
        if(args.SequenceEqual(["--native-drag"]))return NativeDragPointerSmoke.Run();
        if(args.SequenceEqual(["--native-close-hover"]))return NativeCloseHoverSmoke.Run();
        var folder=Path.Combine(Path.GetTempPath(),"Lino-Normal-Windows-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"session.db");
        Guid aId,bId,savedId;
        using(var seed=new BrowserStore(path)){
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.AgentEnabled=false;seed.SaveSettings(settings);
            var data=seed.LoadSession();aId=data.Spaces[0].Id;
            var work=new SpaceState {Name="Fixture work",Icon="◆",Preferences={ [AddressBar.SpaceSearchEnginePreference]="Kagi" }};data.Spaces.Add(work);bId=work.Id;
            var tab=new TabState {Title="Fixture shared tab",Url="about:blank"};work.Tabs.Add(tab);work.SelectedTabId=tab.Id;savedId=tab.Id;
            seed.SaveSession(data);
            seed.RecordVisit(bId,"https://space.invalid/","Fixture visited");
            seed.AddBookmark(bId,"https://space.invalid/","Fixture bookmark");
            seed.SaveDownload(Guid.NewGuid(),bId,Path.Combine(folder,"fixture.bin"),"https://space.invalid/fixture.bin","Completed",1,1);
        }
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml") });
        app.Startup+=async (_,_)=>{
            var rc=0;
            MainWindow? a=null,b=null,privateWindow=null;
            IDisposable? profile=null;
            try{
                var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",throwOnError:true)!;
                profile=(IDisposable)profileType.GetConstructor(Internal,null,[typeof(string),typeof(BrowserSettings)],null)!.Invoke([path,null]);
                MainWindow NewWindow(){
                    var w=(MainWindow)typeof(MainWindow).GetConstructor(Internal,null,[profileType],null)!.Invoke([profile]);
                    w.Width=600;w.Height=430;
                    // This is a real WebView2 controller, using only temporary profile storage.
                    ((TabSurface)w.FindName("Surface")).ConfigureProfileRoot(Path.Combine(folder,"WebView2"));
                    w.Show();
                    return w;
                }
                a=NewWindow();b=NewWindow();
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var x=a;var y=b;
                var common=(BrowserSession)Field(x,"session");
                Check(ReferenceEquals(common,Field(y,"session")),"two live normal windows share one catalog object");
                Check(!ReferenceEquals(Field(x,"cursor"),Field(y,"cursor")),"both windows own different cursor objects");
                Check(!ReferenceEquals(x.FindName("Surface"),y.FindName("Surface")),"both windows own their own WebView host");
                bool RouteNeedsRestart(MainWindow window, Guid id) =>
                    (bool)typeof(MainWindow).GetMethod("RequiresSpaceProxyRestart",Internal)!.Invoke(window,[id])!;
                Check(!RouteNeedsRestart(x,aId) && !RouteNeedsRestart(y,bId),
                    "empty Space and unvisited Space with a saved tab do not require restart");
                Call(y,"SwitchSpace",common.Spaces.Single(s=>s.Id==bId));
                Check(RouteNeedsRestart(x,bId) && RouteNeedsRestart(y,bId) && !RouteNeedsRestart(y,aId),
                    "pending browser initialization is marked before a second window can save a route");
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                Check(Cursor(x).SpaceId==aId&&Cursor(y).SpaceId==bId,"switching Space changes only the target window");
                var directSource=common.Spaces.Single(s=>s.Id==bId);
                const string fixtureEndpoint="http://127.0.0.1:12345";
                directSource.Preferences[ProxyEndpoint.Preference]=fixtureEndpoint;
                directSource.Preferences[FixedProxyExceptions.Preference]=FixedProxyExceptions.Bind(fixtureEndpoint,"owned.fixture.invalid")!;
                var workDock=((Panel)x.FindName("SpaceButtons")).Children.OfType<Button>()
                    .Single(e=>Equals(e.ToolTip,"Fixture work"));
                var privateAction=workDock.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(e=>e.Header is "Open this Space privately" or "在隐私窗口打开此空间");
                privateAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                privateWindow=app.Windows.OfType<MainWindow>().Single(w=>w!=x&&w!=y);
                var isolatedSession=(BrowserSession)Field(privateWindow,"session");
                var isolated=isolatedSession.Spaces.Single();
                var source=common.Spaces.Single(z=>z.Id==bId);
                var isolatedStore=(BrowserStore)Field(privateWindow,"store");
                var normalStore=(BrowserStore)Field(x,"store");
                var isolatedSettings=(BrowserSettings)Field(privateWindow,"settings");
                Check((bool)Field(privateWindow,"privateMode") && !ReferenceEquals(isolatedSession,common) &&
                    isolated.Id!=bId && isolated.Tabs.Count==0 && Cursor(x).SpaceId==aId &&
                    Cursor(y).SpaceId==bId && common.Spaces.Count==2,
                    "Space private menu action opens a separate blank window without switching either normal window or adding to the catalog");
                Check(!isolated.Preferences.ContainsKey(FixedProxyExceptions.Preference) && directSource.Preferences.ContainsKey(FixedProxyExceptions.Preference),
                    "private copy does not inherit the normal Space's explicit direct exceptions");
                Check(isolated.Preferences[AddressBar.SpaceSearchEnginePreference]=="Kagi" &&
                    !ReferenceEquals(isolated.Preferences,source.Preferences) && !isolatedSettings.AgentEnabled &&
                    Field(privateWindow,"temporaryWebProfile") is string temporary && temporary.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase),
                    "private window uses only the selected Space settings, independent temp WebView storage and no Agent");
                Check(!ReferenceEquals(isolatedStore,normalStore) &&
                    normalStore.GetHistory(bId).Count==1 && normalStore.GetBookmarks(bId).Count==1 && normalStore.GetDownloads(bId).Count==1 &&
                    isolatedStore.GetHistory(bId).Count==0 && isolatedStore.GetBookmarks(bId).Count==0 && isolatedStore.GetDownloads(bId).Count==0 &&
                    isolatedStore.GetHistory(isolated.Id).Count==0 && isolatedStore.GetBookmarks(isolated.Id).Count==0 && isolatedStore.GetDownloads(isolated.Id).Count==0,
                    "private window does not import stored history, bookmark or download records");
                privateWindow.Close();privateWindow=null;
                var addSpaceButton=((Panel)y.FindName("AddSpaceSlot")).Children.OfType<Button>().Single();
                var createTemporary=addSpaceButton.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(e=>e.Header is "New Temporary Space in a window" or "在新窗口创建临时空间");
                createTemporary.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                privateWindow=app.Windows.OfType<MainWindow>().Single(w=>w!=x&&w!=y);
                var tempSession=(BrowserSession)Field(privateWindow,"session");
                var tempSpace=tempSession.Spaces.Single();
                var tempId=tempSpace.Id;
                Check((bool)Field(privateWindow,"temporarySpaceWindow") && (bool)Field(privateWindow,"privateMode") &&
                    tempSpace.Name is "Temporary Space" or "临时空间" &&
                    tempSpace.Tabs.Count==0 && tempSpace.Preferences[AddressBar.SpaceSearchEnginePreference]=="Kagi" &&
                    common.Spaces.Count==2 && Cursor(x).SpaceId==aId && Cursor(y).SpaceId==bId,
                    "temporary Space menu opens a blank private workspace without changing the normal catalog");
                Check(!tempSpace.Preferences.ContainsKey(FixedProxyExceptions.Preference) && directSource.Preferences.ContainsKey(FixedProxyExceptions.Preference),
                    "temporary copy does not inherit the normal Space's explicit direct exceptions");
                privateWindow.Close();privateWindow=null;
                directSource.Preferences.Remove(FixedProxyExceptions.Preference);
                directSource.Preferences.Remove(ProxyEndpoint.Preference);
                Call(y,"OpenUrl","about:blank",null);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                Check(common.Spaces.Single(s=>s.Id==bId).Tabs.Count==2,"new tab enters the shared catalog once");
                Check(Cursor(y).SelectedTab(bId)!=savedId,"new tab does not duplicate the saved tab ID");
                var dock=(Panel)y.FindName("SpaceButtons");
                var sourceButton=dock.Children.OfType<Button>().Single(e=>Equals(e.ToolTip,"Fixture work"));
                var duplicateCommand=sourceButton.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(e=>e.Header is "Duplicate Space" or "复制空间");
                duplicateCommand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var copy=common.Spaces.Single(s=>s.Id!=aId&&s.Id!=bId);
                Check(copy.Name is "Fixture work Copy" or "Fixture work 副本" &&
                    copy.Icon=="◆" && copy.Preferences[AddressBar.SpaceSearchEnginePreference]=="Kagi" && copy.Tabs.Count==0,
                    "real Space dock action makes an empty copy with source settings");
                Check(Cursor(x).SpaceId==aId&&Cursor(y).SpaceId==copy.Id,"duplicate Space selects only the initiating window");
                Check(RouteNeedsRestart(x,bId) && !RouteNeedsRestart(y,copy.Id),
                    "a previously used Space stays marked while a new empty copy may change routes");
                // Exercise the production registration from a real HWND with
                // controlled tasks rather than racing WebView2's startup time.
                var closedSurface=(TabSurface)x.FindName("Surface");
                var liveSurface=(TabSurface)y.FindName("Surface");
                var beginBlock=profileType.GetMethod("TryBlockSpaceRenderers",Internal)!;
                IDisposable? Block(Guid id)=>(IDisposable?)beginBlock.Invoke(profile,[id]);
                using (var lease=Block(copy.Id) ?? throw new InvalidOperationException("Expected a fresh renderer lease."))
                {
                    Check(Block(copy.Id)==null,"one Space lease cannot be acquired twice");
                    Check(!await closedSurface.ShowAsync(copy.Id.ToString(),"blocked-a",null) &&
                        !await liveSurface.ShowAsync(copy.Id.ToString(),"blocked-b",null) && !RouteNeedsRestart(y,copy.Id),
                        "both real HWNDs reject ShowAsync before touching native setup for the leased Space");
                    var blocked=profileType.GetMethod("IsSpaceRendererBlocked",Internal)!;
                    Check(!(bool)blocked.Invoke(profile,[aId])!,
                        "the same profile leaves an unrelated Space's renderer gate open");
                    lease.Dispose();
                    using var replacement=Block(copy.Id) ?? throw new InvalidOperationException("Expected a replacement lease.");
                    lease.Dispose();
                    Check(!await liveSurface.ShowAsync(copy.Id.ToString(),"blocked-b",null),
                        "disposing a stale lease cannot release its replacement");
                }
                // Admission is synchronous, but the underlying Windows runtime
                // can take arbitrarily long to start a second profile on CI.
                var admitted=liveSurface.ShowAsync(copy.Id.ToString(),"unblocked",null);
                Check(RouteNeedsRestart(y,copy.Id),"releasing the lease admits native setup for the same Space");
                liveSurface.CloseTab("unblocked");
                Check(await admitted.WaitAsync(TimeSpan.FromSeconds(5)),"admitted call reports true after managed cancellation");
                var observer=typeof(TabSurface).GetProperty("NativeSpaceWorkStarted",Internal)!;
                var hasPending=profileType.GetMethod("HasPendingNativeSpaceWork",Internal)!;
                bool Pending(Guid id)=>(bool)hasPending.Invoke(profile,[id])!;
                var firstWork=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondWork=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ((Action<string,Task>)observer.GetValue(closedSurface)!)(aId.ToString(),firstWork.Task);
                ((Action<string,Task>)observer.GetValue(liveSurface)!)(aId.ToString(),secondWork.Task);
                Check(Pending(aId)&&!Pending(tempId),"both normal HWNDs register native setup by the same Space ID");
                a.Close();a=null;
                secondWork.SetResult();
                Check(Pending(aId),"closing one HWND does not forget its still-pending native task");
                firstWork.SetCanceled();
                Check(!Pending(aId),"native cancellation clears the final pending task without touching other Space state");
                Check(y.IsVisible,"closing the first normal HWND leaves the second window alive");
                await CheckRendererRetirement(y,profile,profileType,common,copy.Id);
                y.Close();b=null;
                profile.Dispose();profile=null;
                using var reopened=new BrowserStore(path);
                var restored=reopened.LoadSession();
                Check(restored.Spaces.Single(s=>s.Id==bId).Tabs.Count==2,"both tabs survive closing either browser window and restarting");
                Check(restored.Spaces.Single(s=>s.Id==copy.Id).Tabs.Count==0,"duplicate remains an independent Space after restarting");
                Check(restored.Spaces.All(s=>s.Id!=tempId),"closed temporary Space does not appear in the durable catalog after restarting");
                await ManagedSpaceIntentSmoke.RunAsync(folder);
            }
            catch(Exception e){Console.Error.WriteLine(e);rc=1;}
            finally{
                privateWindow?.Close();a?.Close();b?.Close();profile?.Dispose();
                app.Shutdown(rc);
            }
        };
        int result=app.Run();
        // WebView2 may release the fixture's final temporary file after the
        // HWND exits. Bound cleanup independently of the app's assertions.
        for (int attempt=0;attempt<=10;attempt++)
        {
            try { if(Directory.Exists(folder))Directory.Delete(folder,true); break; }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                if(attempt==10) Console.WriteLine($"Temporary test profile still in use: {folder} ({ex.GetType().Name})");
                else Thread.Sleep(200);
            }
        }
        return result;
    }
    private static async Task CheckRendererRetirement(MainWindow window, object profile, Type profileType,
        BrowserSession session, Guid previousSpace)
    {
        var tab=new TabState{Url="about:blank",Title="Renderer retirement probe"};
        string origin=$"http://lino-apply-{Guid.NewGuid():N}.invalid";
        using var routeA=new ProxyFixture("Apply route A",origin:origin);
        using var routeB=new ProxyFixture("Apply route B",origin:origin);
        string oldRoute=routeA.Endpoint,newRoute=routeB.Endpoint;
        var space=new SpaceState{Name="Renderer retirement fixture",Tabs={tab},
            Preferences={ [ProxyEndpoint.Preference]=oldRoute }};
        var windows=(WindowSessions)profileType.GetProperty("Windows",Internal)!.GetValue(profile)!;
        var cursor=Cursor(window);
        var surface=(TabSurface)window.FindName("Surface");
        var grid=(Grid)surface.Content;
        var show=typeof(MainWindow).GetMethod("ShowActive",Internal)!;
        var hasDocument=typeof(TabSurface).GetMethod("HasReadyDocument",Internal)!;
        var retire=typeof(MainWindow).GetMethod("TryRetireCurrentSpaceRendererAsync",Internal)!;
        string key=space.Id.ToString(),tabId=tab.Id.ToString();
        Task<IDisposable?> Retire(CancellationToken token)=>(Task<IDisposable?>)retire.Invoke(window,[space.Id,token])!;
        CoreWebView2? VisibleCore()=>grid.Children.OfType<WebView2>().SingleOrDefault(view=>view.IsVisible)?.CoreWebView2;
        int RendererCount(string folder)=>grid.Children.OfType<WebView2>().Count(view=>view.CoreWebView2 is { } core &&
            string.Equals(core.Environment.UserDataFolder,folder,StringComparison.OrdinalIgnoreCase));
        const string routeATitle="Apply route A",routeBTitle="Apply route B";
        string peerUrl=origin+"/route?phase=background-tab";
        var peer=new TabState{Url=peerUrl,SavedUrl=peerUrl,Kind=TabKind.Pinned,Title="Background tab probe"};

        async Task<CoreWebView2> OpenReadyAsync(string phase, string address="about:blank", string? title=null)
        {
            Console.WriteLine($"Renderer retirement fixture: {phase}, starting visible ShowActive.");
            await ((Task)show.Invoke(window,[false])!).WaitAsync(TimeSpan.FromSeconds(20));
            return await WaitForPageAsync(phase,address,title);
        }

        async Task<CoreWebView2> WaitForPageAsync(string phase,string address,string? title)
        {
            using var clock=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (VisibleCore() is { } core && core.BrowserProcessId!=0 && core.Source==address &&
                    (bool)hasDocument.Invoke(surface,[key,cursor.SelectedTab(space.Id)?.ToString(),address])! &&
                    (title==null || core.DocumentTitle==title))
                {
                    Console.WriteLine($"Renderer retirement fixture: {phase}, ready PID {core.BrowserProcessId}.");
                    return core;
                }
                try { await Task.Delay(50,clock.Token); }
                catch (OperationCanceledException ex)
                {
                    throw new TimeoutException($"Renderer retirement {phase}: expected ready {address} ({title}); surface visible={surface.IsVisible}, native view count={grid.Children.Count}, A requests={routeA.RequestCount}, B requests={routeB.RequestCount}.",ex);
                }
            }
        }

        session.Spaces.Add(space);
        windows.Focus(cursor);
        windows.Select(cursor,space.Id,tab.Id);
        try
        {
            var before=await OpenReadyAsync("initial");
            var pid=before.BrowserProcessId;
            var folder=before.Environment.UserDataFolder;
            Check(await Retire(new CancellationToken(canceled:true))==null &&
                VisibleCore()?.BrowserProcessId==pid,"pre-canceled retirement leaves the original renderer attached");
            Console.WriteLine("Renderer retirement fixture: awaiting exact normal exit.");
            using (var lease=await Retire(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(13))
                ?? throw new InvalidOperationException("Expected the idle current-Space renderer to retire normally."))
            {
                Check(space.Tabs.Single()==tab && cursor.SelectedTab(space.Id)==tab.Id && VisibleCore()==null,
                    "normal retirement removed only the native renderer and kept the logical tab selected");
                Check(!await surface.ShowAsync(key,tabId,null),"successful retirement keeps the Space lease held for its caller");
            }

            var reopened=await OpenReadyAsync("reopen");
            Check(string.Equals(reopened.Environment.UserDataFolder,folder,StringComparison.OrdinalIgnoreCase),
                "released retirement lease permits the original logical tab to reopen in the same durable profile");

            string initial=origin+"/route?phase=initial";
            surface.Navigate(initial);
            await WaitForPageAsync("initial fixed traffic",initial,"Apply route A");
            Check(routeA.Received(initial) && !routeB.Received(initial),"initial traffic uses only owned proxy A");

            var apply=typeof(MainWindow).GetMethod("TryApplyFixedSpaceRouteAsync",Internal)!;
            var original=new Dictionary<string,string>(space.Preferences);
            var proposed=new Dictionary<string,string>(original){[ProxyEndpoint.Preference]=newRoute};
            var catalog=((BrowserSettings)Field(window,"settings")).SavedProxies.ToArray();
            Task<bool> Apply(CancellationToken token)=>(Task<bool>)apply.Invoke(window,[space.Id,original,proposed,catalog,token])!;
            uint reopenedPid=reopened.BrowserProcessId;
            Check(!await Apply(new CancellationToken(canceled:true)) && VisibleCore()?.BrowserProcessId==reopenedPid &&
                space.Preferences[ProxyEndpoint.Preference]==oldRoute,
                "pre-canceled Apply now leaves the old renderer and fixed binding in place");
            string afterCancel=origin+"/route?phase=cancel";
            surface.Navigate(afterCancel);
            await WaitForPageAsync("after canceled Apply now",afterCancel,"Apply route A");
            Check(routeA.Received(afterCancel) && routeB.RequestCount==0 && tab.Url==afterCancel,
                "pre-canceled Apply now still sends a fresh request only through owned proxy A");
            space.Tabs.Add(peer);
            windows.Select(cursor,space.Id,peer.Id);
            var peerBefore=await OpenReadyAsync("initialize background tab",peerUrl,routeATitle);
            string peerTitle=peer.Title;
            Check(peerBefore.BrowserProcessId==reopenedPid && routeA.Received(peerUrl) && !routeB.Received(peerUrl),
                "second real tab loads its own URL through A in the same old native browser");
            windows.Select(cursor,space.Id,tab.Id);
            await OpenReadyAsync("reselect original active tab",afterCancel,routeATitle);
            Check(RendererCount(folder)==2,"both old same-Space renderers are initialized before product Apply now");

            int oldRequests=routeA.RequestCount;
            Console.WriteLine("Fixed-route product fixture: both owned loopback proxies remain available while applying the new binding.");
            Check(await Apply(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(13)),
                "product Apply now retires both old renderers and commits the fixed-only route");
            var saved=((BrowserStore)Field(window,"store")).LoadSession().Spaces.Single(item=>item.Id==space.Id);
            var savedPeer=saved.Tabs.Single(item=>item.Id==peer.Id);
            Check(space.Preferences[ProxyEndpoint.Preference]==newRoute &&
                saved.Preferences[ProxyEndpoint.Preference]==newRoute &&
                space.Tabs.SequenceEqual([tab,peer]) &&
                saved.Tabs.Select(item=>item.Id).SequenceEqual([tab.Id,peer.Id]) &&
                saved.Tabs[0].Url==afterCancel && savedPeer.Url==peerUrl &&
                savedPeer.Title==peerTitle && savedPeer.Kind==TabKind.Pinned && savedPeer.SavedUrl==peerUrl &&
                cursor.SelectedTab(space.Id)==tab.Id && saved.SelectedTabId==tab.Id,
                "product Apply now publishes the new route and keeps both logical IDs, URLs, pinned metadata, and active selection");
            var switched=await OpenReadyAsync("Apply now",afterCancel,"Apply route B");
            Check(string.Equals(switched.Environment.UserDataFolder,folder,StringComparison.OrdinalIgnoreCase),
                "product Apply now restores the selected tab in the same durable folder");
            Check(RendererCount(folder)==1 && !routeB.Received(peerUrl),
                "only the selected tab reopens immediately; the other renderer is lazy");
            string afterSwitch=origin+"/route?phase=committed";
            surface.Navigate(afterSwitch);
            await WaitForPageAsync("committed fixed traffic",afterSwitch,"Apply route B");
            Check(routeB.Received(afterSwitch) && !routeA.Received(afterSwitch) && routeA.RequestCount==oldRequests,
                "after Apply now all new synthetic requests use owned proxy B, with no new traffic on A");
            windows.Select(cursor,space.Id,peer.Id);
            var peerAfter=await OpenReadyAsync("lazy background tab on new route",peerUrl,routeBTitle);
            Check(routeB.Received(peerUrl) && routeA.RequestCount==oldRequests && peer.Url==peerUrl &&
                peerAfter.BrowserProcessId==switched.BrowserProcessId &&
                string.Equals(peerAfter.Environment.UserDataFolder,folder,StringComparison.OrdinalIgnoreCase),
                "selecting the preserved second tab lazily loads its original URL in the same profile through proxy B only");
        }
        finally
        {
            Call(window,"ReleaseRenderer",peer.Id);
            Call(window,"ReleaseRenderer",tab.Id);
            windows.Select(cursor,previousSpace,null);
            session.Spaces.Remove(space);
            windows.Reconcile();
        }
    }

    private static object Field(MainWindow target,string name)=>typeof(MainWindow).GetField(name,Internal)!.GetValue(target)!;
    private static WindowSessions.View Cursor(MainWindow w)=>(WindowSessions.View)Field(w,"cursor");
    private static void Call(MainWindow w,string method,params object?[] args)=>typeof(MainWindow).GetMethod(method,Internal)!.Invoke(w,args);
    private static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine("PASS "+message);
    }
}
