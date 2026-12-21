using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.WebsiteLayout.WindowsSmoke;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || !Environment.UserInteractive)
            return 78;
        FixtureIsolation.RequireCleanOverrides();
        using var fixture=new Fixture();
        var root=Directory.CreateTempSubdirectory("Lino-WebsiteLayout-Smoke-").FullName;
        var a=new SpaceState{Name="Narrow"};var b=new SpaceState{Name="Normal"};
        a.Preferences[BrowserWebsiteLayout.Preference]=BrowserWebsiteLayout.Narrow;
        using(var store=new BrowserStore(Path.Combine(root,"profile.db")))
        {
            var session=store.LoadSession();session.Spaces=[a,b];session.SelectedSpaceId=a.Id;
            store.SaveSession(session);
        }
        using var reopened=new BrowserStore(Path.Combine(root,"profile.db"));
        var persisted=reopened.LoadSession();
        Require(BrowserWebsiteLayout.IsNarrow(persisted.Spaces.Single(s=>s.Id==a.Id).Preferences) &&
            !BrowserWebsiteLayout.IsNarrow(persisted.Spaces.Single(s=>s.Id==b.Id).Preferences),"Space preferences did not round-trip.");
        using var surface=new TabSurface
        {
            ProfileRoot=Path.Combine(root,"webview"),
            NarrowWebsiteLayoutForSpace=id=>Guid.TryParse(id,out var parsed) &&
                BrowserWebsiteLayout.IsNarrow(persisted.Spaces.Single(s=>s.Id==parsed).Preferences)
        };
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var window=new Window{Content=surface,Width=840,Height=550,Title="Owned responsive layout fixture",WindowStartupLocation=WindowStartupLocation.CenterScreen};
        window.Loaded+=async (_,_)=>{
            int code=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(100));
                await Check(window,surface,fixture,a.Id.ToString(),b.Id.ToString(),deadline.Token);
                code=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{surface.Dispose();window.Close();app.Shutdown(code);}
        };
        return app.Run(window);
    }

    static async Task Check(Window window,TabSurface surface,Fixture fixture,string narrow,string normal,CancellationToken token)
    {
        async Task<WebView2> Open(string space,string tab,string path)
        {
            string address=fixture.Base+path;
            Require(await surface.ShowAsync(space,tab,address).WaitAsync(token),"Tab not admitted.");
            WebView2? view=null;
            await Until(()=>{view=((Grid)surface.Content).Children.OfType<WebView2>()
                .FirstOrDefault(v=>v.CoreWebView2?.Source==address && v.CoreWebView2.DocumentTitle=="Ready");
                return view!=null;},token);
            return view!;
        }
        async Task<JsonElement> Sample(WebView2 view,string expression)
        {
            using var j=JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync(expression).WaitAsync(token));
            return j.RootElement.Clone();
        }
        double Width(JsonElement j)=>j.GetProperty("width").GetDouble();
        bool Compact(JsonElement j)=>j.GetProperty("compact").GetBoolean();
        var nv=await Open(narrow,"narrow","narrow");
        var first=await Sample(nv,"window.first");
        Require(Math.Abs(nv.ActualWidth-420)<=1 && Math.Abs(Width(first)-nv.ActualWidth)<=2 && Compact(first),
            "Initial document did not see native 420 DIP responsive viewport: "+first.GetRawText());
        var wv=await Open(normal,"normal","normal");
        var wide=await Sample(wv,"window.first");
        Require(wv.ActualWidth>620 && Math.Abs(Width(wide)-wv.ActualWidth)<=2 && !Compact(wide),
            "Normal Space did not retain full native width.");
        Require(first.GetProperty("identity").GetRawText()==wide.GetProperty("identity").GetRawText(),"Layout mode changed real identity.");
        Require(fixture.Headers.TryGetValue("/narrow",out var nh) && fixture.Headers.TryGetValue("/normal",out var wh) && nh==wh && nh.Length>0,
            "Initial HTTP UA / hints differ between ordinary and narrow Space.");
        Require(await surface.ShowAsync(narrow,"narrow",fixture.Base+"narrow").WaitAsync(token),"Narrow Space not restored.");
        window.Width=320;
        await Until(async ()=>nv.ActualWidth<330 && Math.Abs(Width(await Sample(nv,"window.readLayout()"))-nv.ActualWidth)<=2,token);
        window.Width=840;
        await Until(async ()=>Math.Abs(nv.ActualWidth-420)<=1 && Math.Abs(Width(await Sample(nv,"window.readLayout()"))-420)<=2,token);
        window.Activate();
        nint hwnd=new WindowInteropHelper(window).Handle;
        await Until(()=>GetForegroundWindow()==hwnd,token);
        Click(hwnd,nv.PointToScreen(new Point(70,70)));
        await Until(()=>nv.CoreWebView2.DocumentTitle=="Trusted click",token);
        // The exact same native input to a second owned button enters real content fullscreen.
        Click(hwnd,nv.PointToScreen(new Point(70,135)));
        await Until(()=>nv.CoreWebView2.ContainsFullScreenElement && nv.ActualWidth>620,token);
        await nv.CoreWebView2.ExecuteScriptAsync("document.exitFullscreen()").WaitAsync(token);
        await Until(()=>!nv.CoreWebView2.ContainsFullScreenElement && Math.Abs(nv.ActualWidth-420)<=1,token);
        Console.WriteLine($"PASS: first-script widths narrow={Width(first)}, normal={Width(wide)}, same genuine UA/hints and device identity; resize, trusted physical input and content fullscreen/restoration.");
    }

    static async Task Until(Func<bool> test,CancellationToken token){while(!test())await Task.Delay(80,token);}
    static async Task Until(Func<Task<bool>> test,CancellationToken token){while(!await test())await Task.Delay(80,token);}
    static void Require(bool pass,string detail){if(!pass)throw new InvalidOperationException(detail);}

    static void Click(nint hwnd,Point point)
    {
        var p=new ScreenPoint{X=(int)Math.Round(point.X),Y=(int)Math.Round(point.Y)};
        bool Valid()=>GetForegroundWindow()==hwnd && GetAncestor(WindowFromPoint(p),2)==hwnd;
        Require(Valid() && (GetAsyncKeyState(1)&0x8000)==0 && SetCursorPos(p.X,p.Y) && GetCursorPos(out var actual) &&
            actual.X==p.X && actual.Y==p.Y && Valid(),"Native input target is not the exact owned foreground window.");
        Require(SendInput(2,[new Input{Kind=0,Mouse=new MouseInput{Flags=2}},new Input{Kind=0,Mouse=new MouseInput{Flags=4}}],Marshal.SizeOf<Input>())==2,
            "Owned input rejected.");
    }
    [StructLayout(LayoutKind.Sequential)] struct ScreenPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] struct Input{public uint Kind;public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)] struct MouseInput{public int X,Y;public uint MouseData,Flags,Time;public UIntPtr Extra;}
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(ScreenPoint p);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint hwnd,uint flag);
    [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out ScreenPoint p);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint n,Input[] inputs,int size);

    sealed class Fixture:IDisposable
    {
        readonly TcpListener server=new(IPAddress.Loopback,0);
        public readonly ConcurrentDictionary<string,string> Headers=new();
        public string Base{get;}
        public Fixture(){server.Start();Base=$"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";_=Serve();}
        async Task Serve()
        {
            try
            {
                while(true){var c=await server.AcceptTcpClientAsync();_=Handle(c);}
            }
            catch(ObjectDisposedException){}
            catch(SocketException){}
        }
        async Task Handle(TcpClient client)
        {
            using(client)
            {
                try
                {
                    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    using var stream=client.GetStream();
                    using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                    var line=await reader.ReadLineAsync(deadline.Token);
                    if(line==null)return;
                    var path=line.Split(' ')[1];
                    SortedDictionary<string,string> headers=new(StringComparer.OrdinalIgnoreCase);
                    while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(deadline.Token)))
                    {
                        int i=line.IndexOf(':');if(i<0)continue;
                        string key=line[..i].ToLowerInvariant();
                        if(key=="user-agent"||key is "sec-ch-ua" or "sec-ch-ua-mobile" or "sec-ch-ua-platform")
                            headers[key]=line[(i+1)..].Trim();
                    }
                    if(path is "/normal" or "/narrow")Headers.TryAdd(path,string.Join("\n",headers.Select(kv=>kv.Key+": "+kv.Value)));
                    byte[] page=Encoding.UTF8.GetBytes("""
                        <!doctype html><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                        <script>
                        window.readLayout=()=>({width:innerWidth,compact:matchMedia('(max-width:480px)').matches,identity:{
                           ua:navigator.userAgent,mobile:navigator.userAgentData?.mobile??null,platform:navigator.userAgentData?.platform??null,
                           screen:[screen.width,screen.height],dpr:devicePixelRatio,cores:navigator.hardwareConcurrency}});
                        window.first=window.readLayout();
                        </script><title>Ready</title><style>body{margin:0}button{position:absolute;left:20px;width:100px;height:40px}#click{top:50px}#full{top:115px}</style>
                        <button id=click>Click</button><button id=full>Fullscreen</button>
                        <script>
                        click.addEventListener('click',e=>{if(e.isTrusted)document.title='Trusted click'});
                        full.addEventListener('click',e=>{if(e.isTrusted)document.documentElement.requestFullscreen()});
                        </script>
                        """);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"),deadline.Token);
                    await stream.WriteAsync(page,deadline.Token);
                }catch(IOException){}catch(OperationCanceledException){}
            }
        }
        public void Dispose()=>server.Stop();
    }
}
