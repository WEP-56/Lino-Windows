using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lino.Core;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Performance.WindowsSmoke;

internal static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            !Environment.UserInteractive)
        {
            Console.Error.WriteLine("Requires a disposable interactive GitHub-hosted Windows runner.");
            return 78;
        }
        FixtureIsolation.RequireCleanOverrides();
        if (args is ["--ui"]) return RunUi();
        if (args.Length!=0) return 2;
        using var profile=new BrowserStore(":memory:");
        var settings=profile.LoadSettings();
        Require(settings.BackgroundTabSleepMinutes==0 && settings.TabHoverPreviewEnabled,"Legacy settings must use safe defaults.");
        settings.BackgroundTabSleepMinutes=5;settings.TabHoverPreviewEnabled=false;
        profile.SaveSettings(settings);
        var saved=profile.LoadSettings();
        Require(saved.BackgroundTabSleepMinutes==5 && !saved.TabHoverPreviewEnabled,"Performance settings did not persist.");

        using var fixture=new Fixture();
        int minutes=1;
        bool previews=true;
        using var surface=new TabSurface
        {
            ProfileRoot=Directory.CreateTempSubdirectory("Lino-Performance-Smoke-").FullName,
            BackgroundSleepMinutes=()=>minutes,
            HoverPreviewsEnabled=()=>previews,
            PerformanceAllowedForTab=(_,_)=>true
        };
        // Match shipping media polling as well: suspended pages must not be
        // silently resumed by the next discovery script.
        surface.MediaChanged+=(_,_)=>{};
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var window=new Window{Content=surface,Title="Lino synthetic performance check",Width=760,Height=500};
        window.Loaded+=async (_,_)=>{
            int code=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(140));
                await Check(surface,fixture,deadline.Token,()=>minutes=0,()=>previews=false);
                Console.WriteLine("PASS: native suspension/resume, retained document input and history, active/media protection, preview cache and measured shared Space working set.");
                code=0;
            }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { surface.Dispose(); window.Close(); app.Shutdown(code); }
        };
        return app.Run(window);
    }

    static async Task Check(TabSurface surface,Fixture fixture,CancellationToken token,Action disableSleep,Action disablePreviews)
    {
        const string space="performance-space";
        string blank=fixture.Base+"blank", a=fixture.Base+"a", b=fixture.Base+"media", c=fixture.Base+"current";
        Require(await surface.ShowAsync(space,"tab-a",blank).WaitAsync(token),"Initial page not admitted.");
        var ac=await WaitForCore(surface,blank,token);
        surface.Navigate(a);
        await Until(()=>ac.Source==a && ac.DocumentTitle=="idle state", "ordinary target loaded",token);
        Require(ac.CanGoBack,"Expected real native back history.");
        Require(await ac.ExecuteScriptAsync("document.getElementById('state').value").WaitAsync(token)=="\"before sleep\"",
            "Synthetic form value missing.");
        await Until(()=>surface.ReadTabPerformance(space,"tab-a")?.Preview is { PixelWidth:>0,PixelHeight:>0 },
            "native preview bitmap",token);
        var initial=surface.ReadTabPerformance(space,"tab-a");
        Require(initial?.SpaceWorkingSetBytes is >0 && initial.Sleeping==false,"Actual shared Space working set/active page unavailable.");
        var rendered=new FormatConvertedBitmap(initial!.Preview!,PixelFormats.Bgra32,null,0);
        var pixel=new byte[4];
        rendered.CopyPixels(new Int32Rect(rendered.PixelWidth*3/4,rendered.PixelHeight*2/3,1,1),pixel,4,0);
        Require(pixel[0]>pixel[1]+40 && pixel[0]>pixel[2]+40,"Native preview does not show the fixture's blue page.");
        var associated=await surface.ReadTabRendererWorkingSetAsync(space,"tab-a").WaitAsync(token);
        Require(associated is >0,"Actual associated renderer working set unavailable for the active page.");
        Console.WriteLine($"Associated renderer process working set {associated} bytes (may be shared).");
        Require(fixture.Count("/a")==1,"Unexpected repeat request before suspension.");
        Console.WriteLine($"Active ordinary page preview {initial.Preview!.PixelWidth}x{initial.Preview.PixelHeight}, Space resident working set {initial.SpaceWorkingSetBytes} bytes.");

        Require(await surface.ShowAsync(space,"tab-b",b).WaitAsync(token),"Media page not admitted.");
        var bc=await WaitForCore(surface,b,token);
        await UntilAsync(async ()=>await bc.ExecuteScriptAsync("!document.querySelector('video').paused && document.querySelector('video').readyState>=2").WaitAsync(token)=="true",
            "owned muted media playing",token);
        Require(await surface.ShowAsync(space,"tab-c",c).WaitAsync(token),"Active page not admitted.");
        var cc=await WaitForCore(surface,c,token);
        Require(surface.ReadTabPerformance(space,"tab-a")?.Preview is not null,"Background page dropped its cached preview.");
        Console.WriteLine("Waiting one real idle minute with media discovery enabled.");
        await Until(()=>ac.IsSuspended && surface.ReadTabPerformance(space,"tab-a")?.Sleeping==true,
            "ordinary hidden page entered native suspended state",token);
        // Keep it asleep across several normal media polling ticks.
        await Task.Delay(TimeSpan.FromSeconds(5),token);
        Require(ac.IsSuspended && !bc.IsSuspended && !cc.IsSuspended,"Suspension leaked to active/media page or was undone by media polling.");
        Require(surface.ReadTabPerformance(space,"tab-a") is { Sleeping:true,Preview:not null } &&
            surface.ReadTabPerformance("wrong-space","tab-a")==null &&
            surface.ReadTabPerformance(space,"unknown")==null,"Hover read lost scope or woke the sleeping renderer.");
        _=await surface.ReadTabRendererWorkingSetAsync(space,"tab-a").WaitAsync(token);
        Require(ac.IsSuspended,"Hover measurement resumed an unrelated renderer.");

        disableSleep();
        Require(await surface.ShowAsync(space,"tab-a",a).WaitAsync(token),"Sleeping page could not be selected.");
        await Until(()=>!ac.IsSuspended,"exact selected controller resumed",token);
        Require(ReferenceEquals(ac,await WaitForCore(surface,a,token)) && ac.CanGoBack &&
            await ac.ExecuteScriptAsync("document.getElementById('state').value").WaitAsync(token)=="\"before sleep\"" &&
            fixture.Count("/a")==1,"Reselect recreated, reloaded or lost document/back history.");
        disablePreviews();
        Require(surface.ReadTabPerformance(space,"tab-a")?.Preview==null,"Disabled preview was still exposed.");
        Require(!bc.IsSuspended && !cc.IsSuspended,"Selecting one tab affected another controller.");
    }

    static async Task<CoreWebView2> WaitForCore(TabSurface surface,string address,CancellationToken token)
    {
        CoreWebView2? core=null;
        await Until(()=>{
            core=((Grid)surface.Content).Children.OfType<WebView2>().Select(v=>v.CoreWebView2)
                .FirstOrDefault(v=>v!=null && v.Source==address && !string.IsNullOrWhiteSpace(v.DocumentTitle));
            return core!=null;
        },"owned controller for "+new Uri(address).AbsolutePath,token);
        return core!;
    }

    static async Task Until(Func<bool> test,string phase,CancellationToken token)
    {
        try { while (!test()) await Task.Delay(150,token); }
        catch(OperationCanceledException) { throw new InvalidOperationException("Timed out: "+phase); }
    }
    static async Task UntilAsync(Func<Task<bool>> test,string phase,CancellationToken token)
    {
        try { while (!await test()) await Task.Delay(200,token); }
        catch(OperationCanceledException) { throw new InvalidOperationException("Timed out: "+phase); }
    }
    static void Require(bool condition,string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private sealed class Fixture : IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();
        readonly ConcurrentDictionary<string,int> requests=new();
        readonly Task accept;
        readonly byte[] clip;
        public string Base { get; }
        public Fixture()
        {
            using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Lino.Performance.WindowsSmoke.Clip")!;
            using var buffer=new MemoryStream();resource.CopyTo(buffer);clip=buffer.ToArray();
            listener.ExclusiveAddressUse=true;listener.Start();
            Base=$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            accept=AcceptAsync();
        }
        public int Count(string path)=>requests.GetValueOrDefault(path);
        async Task AcceptAsync()
        {
            try { while (!stop.IsCancellationRequested) _=ServeAsync(await listener.AcceptTcpClientAsync(stop.Token)); }
            catch(OperationCanceledException) { }
            catch(SocketException) when(stop.IsCancellationRequested) { }
            catch(ObjectDisposedException) when(stop.IsCancellationRequested) { }
        }
        async Task ServeAsync(TcpClient client)
        {
            try
            {
                using(client)
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(6));
                    var token=deadline.Token;
                    using var stream=client.GetStream();
                    using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,leaveOpen:true);
                    var parts=(await reader.ReadLineAsync(token))?.Split(' ');
                    for(int i=0;i<64;i++) if (string.IsNullOrEmpty(await reader.ReadLineAsync(token))) break;
                    var path=parts is [ "GET",var target,_ ]?target:"";
                    requests.AddOrUpdate(path,1,(_,n)=>n+1);
                    var html=path switch {
                        "/blank"=>"<title>first page</title>",
                        "/a"=>"<title>idle state</title><body style='background:royalblue;color:white'><h1>Preview test</h1><input id='state'><script>document.getElementById('state').value='before sleep'</script>",
                        "/media"=>"<title>muted media</title><video muted autoplay loop playsinline src='/clip'></video>",
                        "/current"=>"<title>foreground</title><h1>Foreground</h1>",
                        _=>""
                    };
                    bool video=path=="/clip";
                    byte[] body=video?clip:Encoding.UTF8.GetBytes("<!DOCTYPE html><link rel=icon href=data:,>"+html);
                    string headers=$"HTTP/1.1 {(video||html.Length>0?"200 OK":"404 Not Found")}\r\nContent-Type: {(video?"video/webm":"text/html; charset=utf-8")}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers),token);
                    await stream.WriteAsync(body,token);
                }
            }
            catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
        public void Dispose() { stop.Cancel();listener.Stop();accept.GetAwaiter().GetResult();stop.Dispose(); }
    }
}
