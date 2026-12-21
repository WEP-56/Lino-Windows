using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Engine.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.WindowSessionsSmoke;

internal static class NativeDragPointerSmoke
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    internal static int Run()
    {
        if(!NativeDragInput.Hosted)
        {
            Console.WriteLine("UNSUPPORTED: requires disposable interactive github-hosted Windows.");
            return 78;
        }
        var work=SystemParameters.WorkArea;
        if(work.Width<1018||work.Height<520)
        {
            Console.WriteLine("UNSUPPORTED: not enough visible desktop space for two fixture sidebars.");
            return 78;
        }
        var folder=Path.Combine(Path.GetTempPath(),"Lino-PointerDrag-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"session.db");
        string origin="http://pointerdrag-"+Guid.NewGuid().ToString("N")+".invalid";
        string primaryUrl=origin+"/route?phase=source",sidebarUrl=origin+"/route?phase=web-sidebar",addressUrl=origin+"/route?phase=web-address";
        using var proxy=new ProxyFixture("Pointer fixture",origin:origin);
        Guid spaceId,primaryId,dragId;
        using(var store=new BrowserStore(path))
        {
            var settings=store.LoadSettings();settings.OnboardingComplete=true;settings.AgentEnabled=false;settings.RestoreSession=true;
            settings.ShowSidebar=true;settings.ShowToolbar=true;settings.SidebarRight=false;settings.SidebarWidth=230;settings.Language="en";
            store.SaveSettings(settings);
            var model=store.LoadSession();var space=model.Spaces[0];
            spaceId=space.Id;space.Preferences[ProxyEndpoint.Preference]=proxy.Endpoint;
            var primary=new TabState{Url=primaryUrl,Title="Primary"};
            var sentinel=new TabState{Url="about:blank",Title="Pointer drag sentinel"};
            primaryId=primary.Id;dragId=sentinel.Id;
            space.Tabs.AddRange([primary,sentinel]);space.SelectedTabId=primaryId;store.SaveSession(model);
        }

        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        app.Startup+=async (_,_)=>{
            int rc=0;IDisposable? profile=null;MainWindow? source=null,target=null;
            try
            {
                var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",true)!;
                profile=(IDisposable)profileType.GetConstructor(Members,null,[typeof(string),typeof(BrowserSettings)],null)!.Invoke([path,null]);
                var windows=(WindowSessions)profileType.GetProperty("Windows",Members)!.GetValue(profile)!;
                MainWindow NewWindow(bool detached)
                {
                    var w=(MainWindow)typeof(MainWindow).GetConstructor(Members,null,[profileType],null)!.Invoke([profile]);
                    w.Width=500;w.Height=500;w.ShowActivated=!detached;w.WindowStartupLocation=WindowStartupLocation.Manual;
                    w.Top=work.Top+8;w.Left=work.Left+(detached?512:2);
                    Surface(w).ConfigureProfileRoot(Path.Combine(folder,"WebView2"));
                    if(detached)Check(windows.PrepareDetached(Cursor(w),spaceId),"empty detached target prepared");
                    w.Show();
                    return w;
                }
                source=NewWindow(false);
                var space=((BrowserSession)Field(source,"session")).Spaces.Single(s=>s.Id==spaceId);
                var sentinel=space.Tabs.Single(t=>t.Id==dragId);
                await Ready(source,primaryId,primaryUrl);
                await Focus(source);
                ObserveFormats(source.FindName("TabList") as FrameworkElement,"sidebar");
                ObserveFormats(source.FindName("AddressWell") as FrameworkElement,"address");

                // First demonstrate the genuine WPF drag source begins a
                // gesture. Escape must suppress the pending pin operation.
                await DragRow(source,()=>Row(source,"TabList","Pointer drag sentinel"),source,()=>(FrameworkElement)source.FindName("Pinned"),escape:true);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                Check(sentinel.Kind==TabKind.Normal&&space.Tabs.Count==2&&app.Windows.OfType<MainWindow>().Count()==1,
                    "native Escape leaves tab kind, count and windows unchanged");
                await DragRow(source,()=>Row(source,"TabList","Pointer drag sentinel"),source,()=>(FrameworkElement)source.FindName("Pinned"));
                await Until(()=>sentinel.Kind==TabKind.Pinned,"native tab drag to pinned section");
                Check(space.Tabs.Count==2,"pin gesture does not duplicate a logical tab");
                await DragRow(source,()=>Row(source,"Pinned","Pointer drag sentinel"),source,()=>NewTabButton(source));
                await Until(()=>sentinel.Kind==TabKind.Normal,"native pinned tab drag back to ordinary section");

                // Now exercise the actual native WebView2 LINK drag format,
                // not a manually constructed DataObject/handler invocation.
                var sourceCore=await Ready(source,primaryId,primaryUrl);
                await PutLink(sourceCore,sidebarUrl);
                await DragWebLink(source,source,()=>NewTabButton(source));
                await Until(()=>space.Tabs.Any(t=>t.Url==sidebarUrl),"native owned WebView2 link drop into sidebar");
                var linked=space.Tabs.Single(t=>t.Url==sidebarUrl);
                var linkedCore=await Ready(source,linked.Id,sidebarUrl);
                Check(space.Tabs.Count==3&&proxy.Received(sidebarUrl)&&Cursor(source).SelectedTab(spaceId)==linked.Id,
                    "native WebView2 sidebar link created and selected exactly one tab via owned proxy");

                await PutLink(linkedCore,addressUrl);
                await DragWebLink(source,source,()=>(FrameworkElement)source.FindName("AddressWell"));
                await Ready(source,linked.Id,addressUrl);
                Check(space.Tabs.Count==3&&linked.Url==addressUrl&&proxy.Received(addressUrl),
                    "native WebView2 address drop navigated the exact current logical tab");

                target=NewWindow(true);
                await Focus(source);
                await DragRow(source,()=>Row(source,"TabList","Pointer drag sentinel"),target,()=>NewTabButton(target));
                await Until(()=>windows.HasAssignedTabs(Cursor(target))&&!windows.CanAccess(Cursor(source),spaceId,dragId),
                    "native cross-window tab drop committed ownership");
                Check(windows.VisibleTabs(Cursor(target),space).Single().Id==dragId&&space.Tabs.Count==3,
                    "native transfer preserved original tab identity in the detached target");
                await Ready(target,dragId,"about:blank");
                await Focus(target);
                // Target's visible single ordinary tab may have acquired a
                // native page title; find the sole row, not a stale label.
                await DragRow(target,()=>((Panel)target.FindName("TabList")).Children.OfType<Grid>().Single().Children.OfType<Button>().First(),source,()=>NewTabButton(source));
                await Until(()=>windows.CanAccess(Cursor(source),spaceId,dragId)&&!target.IsVisible,
                    "native merge committed and closed the now-empty detached window");
                Check(space.Tabs.Count==3&&Cursor(source).SelectedTab(spaceId)==dragId,
                    "native merge restored the same logical tab and selected it");
                target=null;
            }
            catch(NativeDragInput.Unsupported e){Console.WriteLine("UNSUPPORTED: "+e.Message);rc=78;}
            catch(Exception e){Console.Error.WriteLine(e);rc=1;}
            finally{if(target?.IsVisible==true)target.Close();source?.Close();profile?.Dispose();app.Shutdown(rc);}
        };
        int finalExitCode=app.Run();
        for(int i=0;i<10;i++)
        {
            try{Directory.Delete(folder,true);break;}
            catch(IOException){Thread.Sleep(200);}
            catch(UnauthorizedAccessException){Thread.Sleep(200);}
        }
        return finalExitCode;

        async Task<CoreWebView2> Ready(MainWindow window,Guid tab,string url)
        {
            CoreWebView2? result=null;
            var surface=Surface(window);
            var hasReady=typeof(TabSurface).GetMethod("HasReadyDocument",Members)!;
            var pending=typeof(TabSurface).GetMethod("HasPendingNativeWork",Members)!;
            await Until(()=>{
                result=View(window)?.CoreWebView2;
                return result!=null&&result.Source==url&&(bool)hasReady.Invoke(surface,[spaceId.ToString(),tab.ToString(),url])!&&
                    !(bool)pending.Invoke(surface,[spaceId.ToString()])!;
            },"owned renderer is ready for "+url,25);
            return result!;
        }
    }

    private static void ObserveFormats(FrameworkElement? target,string label)
    {
        if(target==null)throw new InvalidOperationException("Missing drop target "+label);
        bool reported=false;
        target.AddHandler(DragDrop.DragEnterEvent,new DragEventHandler((_,e)=>{
            if(reported||e.Data.GetDataPresent("LinoBrowser.Tab.Private",false))return;reported=true;
            Console.WriteLine("Native "+label+" formats: "+string.Join(", ",e.Data.GetFormats(false).Take(12)));
        }),handledEventsToo:true);
    }

    private static async Task PutLink(CoreWebView2 core,string url)
    {
        string json=JsonSerializer.Serialize(url);
        // Only synthetic owned fixture DOM, never user's browsing state.
        string script="document.body.innerHTML='';const a=document.createElement('a');a.href="+json+
            ";a.textContent='Drag fixture link';a.draggable=true;a.style='display:block;position:absolute;left:35px;top:45px;width:155px;height:35px;background:#eee;color:#111';document.body.appendChild(a);";
        await core.ExecuteScriptAsync(script);
        await Task.Delay(180);
    }

    private static async Task DragWebLink(MainWindow source,MainWindow target,Func<FrameworkElement> findDrop)
    {
        await Focus(source);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var view=View(source)??throw new InvalidOperationException("Expected WebView2 fixture view.");
        var drop=findDrop();
        var from=view.PointToScreen(new Point(75,60));
        var move=view.PointToScreen(new Point(110,60));
        await NativeDragInput.Drag(Hwnd(source),Hwnd(target),from,move,Centre(drop));
    }

    private static async Task DragRow(MainWindow source,Func<Button> findRow,MainWindow target,Func<FrameworkElement> findDrop,bool escape=false)
    {
        await Focus(source);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        // Rendering may rebuild transient sidebar rows while activation or
        // queued page notifications settle. Resolve fresh visuals only after
        // the dispatcher is idle, with no await between lookup and geometry.
        var row=findRow();var drop=findDrop();
        if(PresentationSource.FromVisual(row)==null||PresentationSource.FromVisual(drop)==null)
            throw new InvalidOperationException("Current fixture row or target has no PresentationSource after layout.");
        // Select a point clear of the close/mute affordances on the right.
        Point local=new(Math.Min(45,row.ActualWidth/3),row.ActualHeight/2);
        Point from=row.PointToScreen(local),move=row.PointToScreen(new Point(local.X+30,local.Y));
        await NativeDragInput.Drag(Hwnd(source),Hwnd(target),from,move,Centre(drop),escape);
    }

    private static async Task Focus(MainWindow window)
    {
        window.Activate();
        var timer=DateTime.UtcNow.AddSeconds(3);
        while(!window.IsActive||!NativeDragInput.Foreground(Hwnd(window)))
        {
            if(DateTime.UtcNow>timer)throw new NativeDragInput.Unsupported("could not establish exact foreground fixture HWND");
            await Task.Delay(50);
        }
    }

    private static Button Row(MainWindow w,string panel,string title)=>
        ((Panel)w.FindName(panel)).Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Button>())
            .Single(b=>AutomationProperties.GetName(b)==title);
    private static Button NewTabButton(MainWindow w)=>((Panel)w.FindName("TabList")).Children.OfType<Button>().First();
    private static Point Centre(FrameworkElement e)=>e.PointToScreen(new Point(e.ActualWidth/2,e.ActualHeight/2));
    private static nint Hwnd(MainWindow w)=>new WindowInteropHelper(w).Handle;
    private static object Field(MainWindow w,string name)=>typeof(MainWindow).GetField(name,Members)!.GetValue(w)!;
    private static WindowSessions.View Cursor(MainWindow w)=>(WindowSessions.View)Field(w,"cursor");
    private static TabSurface Surface(MainWindow w)=>(TabSurface)w.FindName("Surface");
    private static WebView2? View(MainWindow w)=>((Grid)Surface(w).Content).Children.OfType<WebView2>().SingleOrDefault(v=>v.IsVisible);
    private static void Check(bool ok,string description){if(!ok)throw new InvalidOperationException(description);Console.WriteLine("PASS "+description);}
    private static async Task Until(Func<bool> done,string phase,int seconds=10)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try{while(!done())await Task.Delay(50,timeout.Token);}
        catch(OperationCanceledException e){throw new TimeoutException(phase,e);}
        Console.WriteLine("PASS "+phase);
    }
}
