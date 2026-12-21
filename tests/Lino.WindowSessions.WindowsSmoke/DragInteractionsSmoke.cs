using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Engine.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.WindowSessionsSmoke;

// Production transfer/drop handlers with two real HWNDs, a disposable profile,
// and a controlled loopback proxy. Not a claim of native pointer gesture QA.
internal static class DragInteractionsSmoke
{
    private const BindingFlags Instance=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    private const BindingFlags Static=BindingFlags.NonPublic|BindingFlags.Static;
    internal static int Run()
    {
        var parse=typeof(MainWindow).GetMethod("DroppedHttpAddress",Static)!;
        string? Url(IDataObject data)=>(string?)parse.Invoke(null,[data]);
        var text=new DataObject(DataFormats.UnicodeText,"https://example.test:8443/path?q=1#part");
        Check(Url(text)=="https://example.test:8443/path?q=1#part","UnicodeText URL is accepted unchanged");
        var link=new DataObject("UniformResourceLocatorW",new MemoryStream(Encoding.Unicode.GetBytes("https://example.test/网页\0")));
        Check(Url(link)==new Uri("https://example.test/网页").AbsoluteUri,"native URLW stream handles non-ASCII URL");
        foreach(var unsafeText in new[]{"javascript:alert(1)","file:///C:/private.txt","C:\\private.txt",
            "shell:AppsFolder","https://user:pass@example.test/","https://one.test/\nhttps://two.test/","search words"})
            Check(Url(new DataObject(DataFormats.UnicodeText,unsafeText))==null,"non-HTTP, credential-bearing or multiline input is refused");
        Check(Url(new DataObject("text/uri-list","# fixture comment\r\nhttps://example.test/\r\n"))=="https://example.test/",
            "explicit URI-list with a single link and comment is accepted");
        Check(Url(new DataObject("text/uri-list","https://one.test/\r\nhttps://two.test/\r\n"))==null,
            "multiple URI-list links are refused");
        Check(Url(new DataObject("text/x-moz-url","https://example.test/\nExample title"))=="https://example.test/",
            "Firefox URL-and-title format uses only the URL");
        Check(Url(new DataObject(DataFormats.Html,"<a href='https://example.test/'>Page</a>"))==null,
            "rich HTML alone is not treated as an external URL");
        var spoof=new DataObject();spoof.SetData("LinoBrowser.Tab.Private",Guid.NewGuid().ToString());
        spoof.SetData(DataFormats.UnicodeText,"https://example.test/");
        Check(Url(spoof)==null,"a private drag format cannot fall back to external URL or spoof a tab move");

        var folder=Path.Combine(Path.GetTempPath(),"Lino-Drag-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"session.db");
        string origin="http://drag-"+Guid.NewGuid().ToString("N")+".invalid";
        string firstUrl=origin+"/route?phase=first", newUrl=origin+"/route?phase=sidebar", addressUrl=origin+"/route?phase=address";
        using var proxy=new ProxyFixture("Owned drag page",origin:origin);
        Guid spaceId,firstId,secondId;
        using(var store=new BrowserStore(database))
        {
            var settings=store.LoadSettings();settings.OnboardingComplete=true;settings.AgentEnabled=false;settings.RestoreSession=true;store.SaveSettings(settings);
            var model=store.LoadSession();var space=model.Spaces[0];
            spaceId=space.Id;space.Preferences[ProxyEndpoint.Preference]=proxy.Endpoint;
            var first=new TabState{Url=firstUrl,Title="First"};
            var second=new TabState{Url="about:blank",Title="Second"};
            firstId=first.Id;secondId=second.Id;
            space.Tabs.AddRange([first,second]);space.SelectedTabId=firstId;
            store.SaveSession(model);
        }
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        app.Startup+=async (_,_)=>{
            int result=0;IDisposable? profile=null;MainWindow? source=null,target=null;
            try
            {
                var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",true)!;
                profile=(IDisposable)profileType.GetConstructor(Instance,null,[typeof(string),typeof(BrowserSettings)],null)!.Invoke([database,null]);
                var windows=(WindowSessions)profileType.GetProperty("Windows",Instance)!.GetValue(profile)!;
                MainWindow NewWindow(bool detached)
                {
                    var window=(MainWindow)typeof(MainWindow).GetConstructor(Instance,null,[profileType],null)!.Invoke([profile]);
                    window.Width=600;window.Height=430;window.ShowActivated=!detached;
                    Surface(window).ConfigureProfileRoot(Path.Combine(folder,"WebView2"));
                    if(detached)Check(windows.PrepareDetached(Cursor(window),spaceId),"empty target cursor prepared before HWND shows");
                    window.Show();return window;
                }
                source=NewWindow(false);
                var model=(BrowserSession)Field(source,"session");
                var space=model.Spaces.Single(s=>s.Id==spaceId);
                var first=space.Tabs.Single(t=>t.Id==firstId);
                var before=await Ready(source,spaceId,firstId,firstUrl);
                string udf=before.Environment.UserDataFolder;
                await before.ExecuteScriptAsync("localStorage.setItem('drag-fixture','same-profile')");
                Check(proxy.Received(firstUrl),"original renderer reached the owned route");
                // Links from a WebView2/native browser are decoded through the
                // same URL formats; use the accepted external value to enter
                // the product's actual "sidebar link" path.
                Call(source,"OpenDroppedLink",Url(new DataObject(DataFormats.UnicodeText,newUrl)),TabKind.Normal,null);
                var added=space.Tabs.Single(t=>t.Url==newUrl);
                await Ready(source,spaceId,added.Id,newUrl);
                Check(space.Tabs.Count==3&&Cursor(source).SelectedTab(spaceId)==added.Id&&proxy.Received(newUrl),
                    "sidebar link adds and selects one real tab over the same fixed route");
                Call(source,"OpenDroppedAddress",Url(new DataObject(DataFormats.UnicodeText,addressUrl)));
                await Ready(source,spaceId,added.Id,addressUrl);
                Check(space.Tabs.Count==3&&space.Tabs.Single(t=>t.Id==added.Id).Url==addressUrl&&proxy.Received(addressUrl),
                    "address drop navigates the selected controller without creating another row");

                Call(source,"SelectTab",first);
                await Ready(source,spaceId,firstId,firstUrl);
                target=NewWindow(true);
                var targetView=Cursor(target);
                Check(!windows.VisibleTabs(targetView,space).Any(),"shown detached target initially has no duplicate tabs");
                Check(Transfer(source,target,spaceId,first),"product transfer accepted into same profile and Space");
                var moved=await Ready(target,spaceId,firstId,firstUrl);
                Check(string.Equals(udf,moved.Environment.UserDataFolder,StringComparison.OrdinalIgnoreCase)&&
                    await moved.ExecuteScriptAsync("localStorage.getItem('drag-fixture')")=="\"same-profile\""&&
                    Cursor(target).SelectedTab(spaceId)==firstId&&!windows.CanAccess(Cursor(source),spaceId,firstId)&&
                    windows.VisibleTabs(targetView,space).Single()==first&&space.Tabs.Count==3&&
                    !((Dictionary<Guid,Guid>)Field(source,"rendererSpaces")).ContainsKey(firstId),
                    "detach keeps URL/row/profile storage and retires source controller without duplicating the row");
                Check(Transfer(target,source,spaceId,first),"product transfer accepted back into the original window");
                await Ready(source,spaceId,firstId,firstUrl);
                Check(windows.VisibleTabs(targetView,space).Count()==0&&!windows.HasAssignedTabs(targetView)&&
                    windows.CanAccess(Cursor(source),spaceId,firstId)&&space.Tabs.Count==3,
                    "merge selects the original ID and leaves the detached window empty");
                Call(target,"CloseEmptyDetachedWindow");
                Check(!target.IsVisible,"the empty detached window is closed");
                target=null;source.Close();source=null;profile.Dispose();profile=null;
                using var reopened=new BrowserStore(database);
                Check(reopened.LoadSession().Spaces.Single(s=>s.Id==spaceId).Tabs.Select(t=>t.Id).ToHashSet().SetEquals([firstId,secondId,added.Id]),
                    "restart persists one row for each logical tab, including the transferred tab");
            }
            catch(Exception e){Console.Error.WriteLine(e);result=1;}
            finally{target?.Close();source?.Close();profile?.Dispose();app.Shutdown(result);}
        };
        int rc=app.Run();
        for(int i=0;i<10;i++)
        {
            try{Directory.Delete(folder,true);break;}
            catch(IOException){Thread.Sleep(200);}
            catch(UnauthorizedAccessException){Thread.Sleep(200);}
        }
        return rc;
    }

    private static bool Transfer(MainWindow source,MainWindow target,Guid space,TabState tab)
    {
        var type=typeof(MainWindow).GetNestedType("TabDrag",BindingFlags.NonPublic)!;
        var gesture=Activator.CreateInstance(type,Instance,null,[source,space,tab,"fixture"],null)!;
        return (bool)typeof(MainWindow).GetMethod("TryTransferTab",Instance)!.Invoke(source,[gesture,target,null])!;
    }
    private static async Task<CoreWebView2> Ready(MainWindow window,Guid space,Guid tab,string url)
    {
        var surface=Surface(window);var host=(Grid)surface.Content;
        var hasReady=typeof(TabSurface).GetMethod("HasReadyDocument",Instance)!;
        var pending=typeof(TabSurface).GetMethod("HasPendingNativeWork",Instance)!;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while(true)
        {
            if(host.Children.OfType<WebView2>().SingleOrDefault(v=>v.IsVisible)?.CoreWebView2 is { } core&&
                core.Source==url&&(bool)hasReady.Invoke(surface,[space.ToString(),tab.ToString(),url])!&&
                !(bool)pending.Invoke(surface,[space.ToString()])!)return core;
            await Task.Delay(50,timeout.Token);
        }
    }
    private static TabSurface Surface(MainWindow window)=>(TabSurface)window.FindName("Surface");
    private static object Field(MainWindow window,string name)=>typeof(MainWindow).GetField(name,Instance)!.GetValue(window)!;
    private static WindowSessions.View Cursor(MainWindow window)=>(WindowSessions.View)Field(window,"cursor");
    private static void Call(MainWindow window,string method,params object?[] args)=>typeof(MainWindow).GetMethod(method,Instance)!.Invoke(window,args);
    private static void Check(bool ok,string description){if(!ok)throw new InvalidOperationException(description);Console.WriteLine("PASS "+description);}
}
