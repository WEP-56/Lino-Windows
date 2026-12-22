using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    static readonly TimeSpan Wait = TimeSpan.FromSeconds(25);
    const string OfflineArgs = "--proxy-server=http://127.0.0.1:1 --proxy-bypass-list=localhost;127.0.0.1 --disable-background-networking --disable-component-update";
    [STAThread]
    static int Main(string[] args)
    {
        bool actionOnly=args.Length==3 && args[2]=="--action-only";
        bool baselineBlock=args.Length==4 && args[2]=="--baseline-block";
        bool genericActionOnly=args.Length==4 && (args[2]=="--generic-action-only" || baselineBlock);
        bool genericOnly=args.Length==4 && (args[2]=="--generic-only" || genericActionOnly);
        bool activationOnly=args.Length==3 && args[2]=="--activation-only";
        bool stylusOnly=args.Length==4 && args[2]=="--stylus-only";
        bool round3=args.Length==5 && args[2]=="--round3";
        bool both=args.Length==4 && args[2]=="--both" || round3;
        if ((args.Length != 2 && !actionOnly && !genericOnly && !both && !activationOnly && !stylusOnly) || !Environment.UserInteractive ||
            !string.Equals(Path.GetPathRoot(Path.GetFullPath(args[1])),Path.GetPathRoot(AppContext.BaseDirectory),StringComparison.OrdinalIgnoreCase))
        { Console.Error.WriteLine("Run from Invoke-ExtensionSmoke.ps1 on an interactive Windows desktop."); return 78; }
        if (Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("WEBVIEW2_",StringComparison.OrdinalIgnoreCase)))
        { Console.Error.WriteLine("Refusing inherited WebView2 overrides.");return 78; }
        var parent=Path.GetFullPath(Path.Combine(args[1],"temp"));
        var name="extension-smoke-"+Guid.NewGuid().ToString("N");
        var root=Path.Combine(parent,name);
        if(Directory.Exists(root)||File.Exists(root)) throw new IOException("Disposable fixture path already exists.");
        Directory.CreateDirectory(root);
        Console.WriteLine("Owned disposable fixture root: "+root);
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var panel=new Grid();
        var win=new Window { Title="Lino disposable synthetic extension smoke", Width=720, Height=500,
            ShowActivated=false, ShowInTaskbar=false, Content=panel };
        win.Loaded+=async (_,_)=>{
            int exit=1;
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(8));
            try
            {
                using var origin=new Origin();
                if(!genericOnly && !actionOnly && !activationOnly && !stylusOnly) await NativeFixture(panel,root,origin,deadline.Token);
                if(!genericOnly && !activationOnly && !stylusOnly) await ProductFixture(panel,win,root,args[0],origin,deadline.Token,actionOnly);
                if(genericActionOnly) await GenericActionOnlyFixture(panel,win,root,args[0],args[3],origin,deadline.Token,baselineBlock);
                else if(genericOnly || both) await GeneralFixture(panel,win,root,args[0],args[3],origin,deadline.Token);
                if(activationOnly || round3) await ActivationFixture(panel,win,root,origin,deadline.Token);
                if(stylusOnly || round3) await StylusFixture(panel,win,root,args[round3?4:3],origin,deadline.Token);
                exit=0;
            }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(exit); }
        };
        int result=app.Run(win);
        try
        {
            // The only recursive delete in this test: a new, unpredictable directory
            // made by this invocation, under the exact requested temp parent.
            var resolved=Path.GetFullPath(root);
            if(!string.Equals(Path.GetDirectoryName(resolved),parent,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(Path.GetFileName(resolved),name,StringComparison.Ordinal)||
                !Directory.Exists(resolved)) throw new IOException("Unexpected cleanup target");
            for(DirectoryInfo? path=new(resolved);path!=null;path=path.Parent)
                if((path.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Refusing linked cleanup target");
            void CheckTree(string dir)
            {
                foreach(var item in Directory.EnumerateFileSystemEntries(dir))
                {
                    var attrs=File.GetAttributes(item);
                    if((attrs&FileAttributes.ReparsePoint)!=0)throw new IOException("Refusing linked cleanup item");
                    if((attrs&FileAttributes.Directory)!=0)CheckTree(item);
                }
            }
            CheckTree(resolved);
            Directory.Delete(resolved,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        { Console.WriteLine("Disposable test data retained for safe manual inspection after WebView2 exits."); }
        return result;
    }
    static void Require(bool condition,string message)
    { if(!condition) throw new InvalidOperationException(message); }
    static void Pass(string message) => Console.WriteLine("PASS "+message);
    static CoreWebView2EnvironmentOptions OfflineOptions()=>new(){ AreBrowserExtensionsEnabled=true,AdditionalBrowserArguments=OfflineArgs };
    static async Task<CoreWebView2> AddView(Grid panel,string udf,CancellationToken token,WebView2 view)
    {
        panel.Children.Add(view);
        var env=await CoreWebView2Environment.CreateAsync(userDataFolder:udf,options:OfflineOptions()).WaitAsync(Wait,token);
        await view.EnsureCoreWebView2Async(env).WaitAsync(Wait,token);
        return view.CoreWebView2;
    }
    static async Task Navigate(CoreWebView2 core,string uri,CancellationToken token)
    {
        var tcs=new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Complete(object? sender,CoreWebView2NavigationCompletedEventArgs e)=>tcs.TrySetResult(e);
        core.NavigationCompleted+=Complete;
        try { core.Navigate(uri); var result=await tcs.Task.WaitAsync(Wait,token); Require(result.IsSuccess,"Navigation failed: "+result.WebErrorStatus); }
        finally { core.NavigationCompleted-=Complete; }
    }
    static async Task<string> Eval(CoreWebView2 core,string script,CancellationToken token)
    {
        var json=await core.ExecuteScriptAsync(script).WaitAsync(Wait,token);
        return JsonSerializer.Deserialize<string>(json)??"";
    }
    static async Task Eventually(Func<Task<bool>> test,CancellationToken token,string label)
    {
        var sw=Stopwatch.StartNew();
        while(sw.Elapsed<Wait) { token.ThrowIfCancellationRequested(); if(await test())return; await Task.Delay(100,token); }
        throw new TimeoutException(label);
    }
    static async Task CloseView(Grid panel,WebView2 view,bool wait,CancellationToken token)
    {
        uint pid=view.CoreWebView2?.BrowserProcessId??0;
        panel.Children.Remove(view);view.Dispose();
        if(!wait||pid==0)return;
        try { using var p=Process.GetProcessById((int)pid); await p.WaitForExitAsync(token).WaitAsync(Wait,token); }
        catch(ArgumentException) {}
    }
    static string CreateFixture(string root)
    {
        string dir=Path.Combine(root,"synthetic-extension");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"manifest.json"),"""
        {"manifest_version":3,"name":"Lino synthetic fixture","version":"1.0.0","permissions":["storage","activeTab","scripting"],"action":{"default_popup":"popup.html"},"host_permissions":["http://127.0.0.1/*"],"content_scripts":[{"matches":["http://127.0.0.1/*"],"js":["content.js"]}]}
        """);
        File.WriteAllText(Path.Combine(dir,"content.js"),"document.documentElement.dataset.linoSyntheticExtension='ready';");
        File.WriteAllText(Path.Combine(dir,"popup.html"),"<html><body><button id='probe'>Probe</button><p id='result'>pending</p><script src='popup.js'></script></body></html>");
        File.WriteAllText(Path.Combine(dir,"popup.js"),"""
        const p=document.getElementById('result');
        p.textContent=chrome.runtime.id;
        document.getElementById('probe').addEventListener('click', async()=>{
          const tabs=await chrome.tabs.query({active:true,currentWindow:true});
          p.dataset.tabs=JSON.stringify(tabs.map(t=>({id:t.id,url:t.url})));
        });
        """);
        return dir;
    }
    static async Task NativeFixture(Grid panel,string root,Origin origin,CancellationToken token)
    {
        var fixture=CreateFixture(root);
        var a=new WebView2();var b=new WebView2();
        try
        {
            var ac=await AddView(panel,Path.Combine(root,"native-a"),token,a);
            var bc=await AddView(panel,Path.Combine(root,"native-b"),token,b);
            var ext=await ac.Profile.AddBrowserExtensionAsync(fixture).WaitAsync(Wait,token);
            Require(ext.IsEnabled,"Synthetic fixture did not enable");
            await Navigate(ac,origin.Url+"native-a",token);
            await Eventually(async()=>await Eval(ac,"document.documentElement.dataset.linoSyntheticExtension||''",token)=="ready",token,"synthetic content script absent");
            await Navigate(bc,origin.Url+"native-b",token);
            Require(await Eval(bc,"document.documentElement.dataset.linoSyntheticExtension||''",token)=="","Synthetic extension leaked into unrelated UDF");
            _=await Eval(ac,"localStorage.setItem('fixture','A');document.cookie='fixture=A; path=/';'seeded'",token);
            Require(await Eval(bc,"(localStorage.getItem('fixture')||'')+'|'+document.cookie",token)=="|","Site storage or cookie leaked to other native profile");
            Pass("native profile install, content script, cookie/storage isolation");
            await ext.EnableAsync(false).WaitAsync(Wait,token);
            Require(!ext.IsEnabled,"Synthetic fixture disable failed");
            await Navigate(ac,origin.Url+"disabled",token);
            Require(await Eval(ac,"document.documentElement.dataset.linoSyntheticExtension||''",token)=="","Disabled fixture still injected");
            await ext.EnableAsync(true).WaitAsync(Wait,token);
            await Navigate(ac,origin.Url+"enabled",token);
            await Eventually(async()=>await Eval(ac,"document.documentElement.dataset.linoSyntheticExtension||''",token)=="ready",token,"Re-enabled synthetic fixture did not inject");
            await Navigate(ac,"chrome-extension://"+ext.Id+"/popup.html",token);
            Require(await Eval(ac,"document.getElementById('result').textContent",token)==ext.Id,"Native extension popup did not execute");
            Pass("native enable, disable, re-enable and popup script");
            _=await Eval(ac,"chrome.storage.local.set({fixture:'A'}).then(()=>document.body.dataset.seed='ok');''",token);
            await Eventually(async()=>await Eval(ac,"document.body.dataset.seed||''",token)=="ok",token,"A extension storage write failed");
            var extB=await bc.Profile.AddBrowserExtensionAsync(fixture).WaitAsync(Wait,token);
            Require(extB.Id==ext.Id,"Same synthetic package did not preserve ID across profiles");
            await Navigate(bc,"chrome-extension://"+extB.Id+"/popup.html",token);
            _=await Eval(bc,"chrome.storage.local.get('fixture').then(v=>document.body.dataset.read=v.fixture||'empty');''",token);
            await Eventually(async()=>await Eval(bc,"document.body.dataset.read||''",token)=="empty",token,"B extension storage inherited A");
            await Navigate(bc,origin.Url+"before-remove-b",token);
            await extB.RemoveAsync().WaitAsync(Wait,token);
            Pass("same extension ID, independently isolated extension-local storage");
            // Native popup execution is not proof of product action dispatch or activeTab.
            await Navigate(ac,origin.Url+"before-remove-a",token);
            await ext.RemoveAsync().WaitAsync(Wait,token);
            var remaining=await ac.Profile.GetBrowserExtensionsAsync(); Require(!Enumerable.Range(0,remaining.Count).Any(i=>remaining[i].Id==ext.Id),"Synthetic fixture remains installed");
            await Navigate(ac,origin.Url+"removed",token);
            Require(await Eval(ac,"document.documentElement.dataset.linoSyntheticExtension||''",token)=="","Removed fixture still injected");
            Pass("native uninstall and no subsequent injection");
        }
        finally { if(a.CoreWebView2!=null)await CloseView(panel,a,true,token);else {panel.Children.Remove(a);a.Dispose();} if(b.CoreWebView2!=null)await CloseView(panel,b,true,token);else{panel.Children.Remove(b);b.Dispose();} }
    }
    sealed class Origin:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();
        public string Url {get;}
        public Origin()
        {
            listener.Start(); Url="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/";
            _=Serve();
        }
        async Task Serve()
        {
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    var client=await listener.AcceptTcpClientAsync(stop.Token);
                    _=Respond(client);
                }
            }
            catch(OperationCanceledException){} catch(SocketException)when(stop.IsCancellationRequested){}
        }
        static async Task Respond(TcpClient c)
        {
            using(c)try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var ns=c.GetStream();var buffer=new byte[8192];
                int n=await ns.ReadAsync(buffer,timeout.Token);
                if(n==0)return;
                const string body="<!doctype html><html><head><title>Owned extension fixture</title><style>html,body{background-color:white;color:black}</style></head><body><p>Hello local fixture.</p></body></html>";
                byte[] payload=Encoding.UTF8.GetBytes(body);
                var header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "+payload.Length+"\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                await ns.WriteAsync(header,timeout.Token);await ns.WriteAsync(payload,timeout.Token);
            }
            catch(IOException){} catch(OperationCanceledException){}
        }
        public void Dispose(){stop.Cancel();listener.Stop();stop.Dispose();}
    }
}
