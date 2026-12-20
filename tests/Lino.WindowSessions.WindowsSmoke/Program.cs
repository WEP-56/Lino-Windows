using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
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
    private static int Main()
    {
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
                privateWindow.Close();privateWindow=null;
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
            }
            catch(Exception e){Console.Error.WriteLine(e);rc=1;}
            finally{
                privateWindow?.Close();a?.Close();b?.Close();profile?.Dispose();
                app.Shutdown(rc);
            }
        };
        int result=app.Run();
        try{Directory.Delete(folder,true);}
        catch(IOException){Console.WriteLine("Temporary test profile still in use: "+folder);}
        return result;
    }
    private static async Task CheckRendererRetirement(MainWindow window, object profile, Type profileType,
        BrowserSession session, Guid previousSpace)
    {
        var tab=new TabState{Url="about:blank",Title="Renderer retirement probe"};
        const string oldRoute="http://127.0.0.1:19701",newRoute="http://127.0.0.1:19702";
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

        async Task<CoreWebView2> OpenReadyAsync(string phase)
        {
            Console.WriteLine($"Renderer retirement fixture: {phase}, starting visible ShowActive.");
            await ((Task)show.Invoke(window,[false])!).WaitAsync(TimeSpan.FromSeconds(20));
            using var clock=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (VisibleCore() is { } core && core.BrowserProcessId!=0 && core.Source=="about:blank" &&
                    (bool)hasDocument.Invoke(surface,[key,tabId,"about:blank"])!)
                {
                    Console.WriteLine($"Renderer retirement fixture: {phase}, ready PID {core.BrowserProcessId}.");
                    return core;
                }
                try { await Task.Delay(50,clock.Token); }
                catch (OperationCanceledException ex)
                {
                    throw new TimeoutException($"Renderer retirement {phase}: no ready blank document; surface visible={surface.IsVisible}, native view count={grid.Children.Count}, visible core={VisibleCore()!=null}.",ex);
                }
            }
        }

        session.Spaces.Add(space);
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

            var apply=typeof(MainWindow).GetMethod("TryApplyFixedSpaceRouteAsync",Internal)!;
            var original=new Dictionary<string,string>(space.Preferences);
            var proposed=new Dictionary<string,string>(original){[ProxyEndpoint.Preference]=newRoute};
            var catalog=((BrowserSettings)Field(window,"settings")).SavedProxies.ToArray();
            Task<bool> Apply(CancellationToken token)=>(Task<bool>)apply.Invoke(window,[space.Id,original,proposed,catalog,token])!;
            uint reopenedPid=reopened.BrowserProcessId;
            Check(!await Apply(new CancellationToken(canceled:true)) && VisibleCore()?.BrowserProcessId==reopenedPid &&
                space.Preferences[ProxyEndpoint.Preference]==oldRoute,
                "pre-canceled Apply now leaves the old renderer and fixed binding in place");
            Console.WriteLine("Fixed-route product fixture: applying synthetic fixed route without navigating outside about:blank.");
            Check(await Apply(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(13)),
                "product Apply now retires the renderer and commits the fixed-only route");
            var saved=((BrowserStore)Field(window,"store")).LoadSession().Spaces.Single(item=>item.Id==space.Id);
            Check(space.Preferences[ProxyEndpoint.Preference]==newRoute &&
                saved.Preferences[ProxyEndpoint.Preference]==newRoute &&
                space.Tabs.Single()==tab && saved.Tabs.Single().Id==tab.Id && cursor.SelectedTab(space.Id)==tab.Id,
                "product Apply now publishes the new durable route and keeps the existing tab identity");
            var switched=await OpenReadyAsync("Apply now");
            Check(string.Equals(switched.Environment.UserDataFolder,folder,StringComparison.OrdinalIgnoreCase),
                "product Apply now restores the selected tab in the same durable folder");
        }
        finally
        {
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
