using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.ProxyAuth.WindowsSmoke;

internal static class Program
{
    private const string Realm="Lino owned fixture (synthetic)";
    // These are public fixture labels, never a real proxy, website, or account credential.
    private const string User="lino-fixture", Alpha="test-only-A", Beta="test-only-B", Wrong="test-only-wrong";
    private sealed record Challenge(Uri? Uri,string Text,bool Candidate,bool Supplied);
    private static string Basic(string value)=>"Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(User+":"+value));

    [STAThread]
    private static int Main(string[] args)
    {
        bool manualPrompt;
        try { manualPrompt=FixtureIsolation.RequireDisposableVm(args); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            Console.Error.WriteLine("Fixture isolation admission failed: "+ex.Message);return 2;
        }
        string root=Path.Combine(Path.GetTempPath(),"Lino-ProxyAuth-Fixture-"+Guid.NewGuid().ToString("N"));
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var stack=new Grid();
        var window=new Window { Content=stack,Title="Lino proxy authentication fixture · local only",Width=720,Height=460 };
        var views=new List<WebView2>();
        window.Loaded+=async (_,_)=>{
            int exit=0;
            try { await Run(root,stack,views,manualPrompt).WaitAsync(TimeSpan.FromSeconds(95)); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message);exit=1; }
            finally {
                foreach (var view in views) view.Dispose();
                window.Close();app.Shutdown(exit);
            }
        };
        int result=app.Run(window);
        for (int retry=0;retry<10 && Directory.Exists(root);retry++) {
            try { Directory.Delete(root,recursive:true); }
            catch(IOException) { Thread.Sleep(200); }
            catch(UnauthorizedAccessException) { break; }
        }
        if (Directory.Exists(root)) Console.WriteLine("Still in use: disposable fixture profile "+root);
        return result;
    }

    private static async Task Run(string root,Panel stack,List<WebView2> views,bool manualPrompt)
    {
        var originHits=new ConcurrentQueue<(string Path,bool AnyAuth)>();
        using var origin=new LoopbackHttp(req=>{
            originHits.Enqueue((req.Target,req.Headers.ContainsKey("Authorization") || req.Headers.ContainsKey("Proxy-Authorization")));
            return Task.FromResult(req.Target=="/protected" ? SampleResponse.OriginChallenge(Realm) : SampleResponse.Success("owned origin"));
        });
        origin.Start();
        using var forward=new HttpClient(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false,UseCookies=false })
            { Timeout=TimeSpan.FromSeconds(4) };
        var proxyHits=new ConcurrentQueue<(string Space,string Path,bool Correct,bool Wrong,bool OriginAuth)>();
        var sameAuthorityHits=new ConcurrentQueue<(bool ProxyAuth,bool OriginAuth)>();
        using var left=CreateProxy("A",Alpha);
        using var right=CreateProxy("B",Beta);
        left.Start(); if (!manualPrompt) right.Start();

        LoopbackHttp CreateProxy(string label,string secret)
        {
            LoopbackHttp? service=null;
            service=new LoopbackHttp(async request=>{
                if (!Uri.TryCreate(request.Target,UriKind.Absolute,out var url)) return new(400,"Bad Request","expected absolute form");
                if (manualPrompt && (!IsFixtureDestination(url,origin.Base) || url.AbsolutePath!="/a"))
                    return new(502,"Bad Gateway","not the manual fixture path");
                // A second authority case is an owned synthetic origin challenge on the
                // proxy's own URI. No networking or credential forwarding happens for it.
                if (url==service!.Base) {
                    sameAuthorityHits.Enqueue((request.Headers.ContainsKey("Proxy-Authorization"),request.Headers.ContainsKey("Authorization")));
                    return SampleResponse.OriginChallenge(Realm);
                }
                if (!IsFixtureDestination(url,origin.Base)) return new(502,"Bad Gateway","not an owned fixture path");
                bool sent=request.Headers.TryGetValue("Proxy-Authorization",out var auth);
                bool match=sent && auth==Basic(secret);
                proxyHits.Enqueue((label,url.AbsolutePath,match,sent && !match,request.Headers.ContainsKey("Authorization")));
                if (!match) return SampleResponse.ProxyChallenge(Realm);
                // Forward only a newly constructed known local URL; never trust headers,
                // send credentials upstream, resolve a supplied host, or follow redirects.
                using var owned=await forward.GetAsync(new Uri(origin.Base,url.AbsolutePath));
                return owned.StatusCode==HttpStatusCode.Unauthorized
                    ? SampleResponse.OriginChallenge(Realm) : SampleResponse.Success($"owned {label}");
            });
            return service;
        }

        if (manualPrompt) {
            // No app credentials or event handler. The user may type only these
            // public fixture values into WebView2's own loopback proxy prompt.
            Console.WriteLine($"For the temporary loopback proxy {left.Base.Host}:{left.Base.Port}, enter username {User} and password {Alpha} when the WebView2 prompt appears. Never enter account credentials.");
            var manual = await NewSpace(left.Base,"manual",null,[],browserOwnsPrompt:true);
            Need(await Visit(manual,new Uri(origin.Base,"a"),TimeSpan.FromSeconds(60)),
                "Browser-owned proxy prompt did not complete the owned navigation.");
            Need(proxyHits.Any(x=>x.Space=="A" && x.Path=="/a" && !x.Correct && !x.Wrong)
                && proxyHits.Any(x=>x.Space=="A" && x.Path=="/a" && x.Correct)
                && proxyHits.All(x=>!x.Wrong && !x.OriginAuth)
                && originHits.Any(x=>x.Path=="/a") && originHits.All(x=>!x.AnyAuth),
                "Expected an initial proxy challenge, successful manual auth, and an origin without auth headers.");
            Need(origin.Errors.IsEmpty && left.Errors.IsEmpty,
                "Owned fixture reported an unexpected HTTP handler error.");
            Console.WriteLine("PASS browser-owned manual proxy prompt in disposable WebView2 profile");
            return;
        }

        var observedA=new List<Challenge>();
        var observedB=new List<Challenge>();
        var spaceA=await NewSpace(left.Base,"A",Alpha,observedA);
        var spaceB=await NewSpace(right.Base,"B",Beta,observedB);
        Need(await Visit(spaceA,new Uri(origin.Base,"a")),"Space A did not authenticate and reach its fixture.");
        Need(await Visit(spaceB,new Uri(origin.Base,"b")),"Space B did not authenticate and reach its fixture.");
        Need(proxyHits.Any(h=>h.Space=="A" && h.Path=="/a" && h.Correct)
          && proxyHits.Any(h=>h.Space=="B" && h.Path=="/b" && h.Correct)
          && !proxyHits.Any(h=>h.Space=="A" && h.Path=="/b" || h.Space=="B" && h.Path=="/a" || h.Wrong),
            "Separate Spaces must use their own endpoint and synthetic credentials.");
        Need(observedA.Any(x=>x.Uri==left.Base && x.Supplied) && observedB.Any(x=>x.Uri==right.Base && x.Supplied),
            "Authentication callbacks did not identify the configured proxy endpoints.");
        Console.WriteLine("PASS distinct authenticated proxy routes for two temporary Spaces");

        await Visit(spaceA,new Uri(origin.Base,"protected"));
        Need(observedA.Any(x=>x.Uri==new Uri(origin.Base,"protected") && !x.Supplied)
            && originHits.Any(x=>x.Path=="/protected") && !originHits.Any(x=>x.AnyAuth),
            "Origin challenges must not receive proxy credentials, even with the same realm.");
        Console.WriteLine("PASS origin challenge rejected without releasing proxy credentials");

        var wrongEvents=new List<Challenge>();
        var wrong=await NewSpace(left.Base,"wrong",Wrong,wrongEvents);
        await Visit(wrong,new Uri(origin.Base,"wrong"));
        Need(wrongEvents.Count(o=>o.Supplied)==1
            && proxyHits.Any(h=>h.Path=="/wrong" && h.Wrong) && !originHits.Any(x=>x.Path=="/wrong"),
            "Failed proxy auth must not reach the origin or retry without bounds.");

        using var closed=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp) { ExclusiveAddressUse=true };
        closed.Bind(new IPEndPoint(IPAddress.Loopback,0));
        var unavailable=await NewSpace(new Uri($"http://127.0.0.1:{((IPEndPoint)closed.LocalEndPoint!).Port}/"),"unavailable",null,[]);
        var failed=await Visit(unavailable,new Uri(origin.Base,"offline"));
        Need(!failed && !originHits.Any(x=>x.Path=="/offline"),
            "Unavailable fixed proxy must not reach the otherwise reachable origin.");
        Need(!proxyHits.Any(x=>x.OriginAuth) && !originHits.Any(x=>x.AnyAuth),
            "No origin credential or proxy header may cross into the owned origin.");
        Console.WriteLine("PASS failed or absent proxy never reaches the origin directly");

        var sameAuthority=new List<Challenge>();
        var ambiguous=await NewSpace(left.Base,"ambiguous",Alpha,sameAuthority,withholdAmbiguous:true);
        await Visit(ambiguous,left.Base);
        var normal=observedA.First(x=>x.Uri==left.Base && x.Supplied);
        Need(sameAuthority.Any(x=>x.Uri==left.Base && x.Text==normal.Text && x.Candidate && !x.Supplied),
            "Same-authority origin challenge did not match the armed synthetic candidate; inspect the native event before trusting its fields.");
        Need(sameAuthority.All(x=>!x.Supplied)
            && !sameAuthorityHits.IsEmpty && sameAuthorityHits.All(x=>!x.ProxyAuth && !x.OriginAuth),
            "The ambiguous challenge must exercise the server while withholding both authentication headers.");
        Console.WriteLine("PASS same-authority origin and proxy challenges share URI and realm; no credential supplied");
        Need(origin.Errors.IsEmpty && left.Errors.IsEmpty && right.Errors.IsEmpty,"Owned fixture reported an unexpected HTTP handler error.");

        async Task<CoreWebView2> NewSpace(Uri proxy,string label,string? sample,List<Challenge> observations,bool withholdAmbiguous=false,bool browserOwnsPrompt=false)
        {
            FixtureIsolation.RequireCleanOverrides();
            var options=new CoreWebView2EnvironmentOptions {
                // This negative-control fixture alone must send its own loopback URL
                // through the test proxy. Production retains Chromium's safe bypass.
                AdditionalBrowserArguments=$"--proxy-server={proxy.GetLeftPart(UriPartial.Authority)} --proxy-bypass-list=<-loopback> --disable-background-networking"
            };
            string path=Path.Combine(root,label);
            var env=await CoreWebView2Environment.CreateAsync(null,path,options);
            Need(string.Equals(Path.TrimEndingDirectorySeparator(env.UserDataFolder),path,StringComparison.OrdinalIgnoreCase),
                "WebView2 opened an unexpected profile when starting the fixture.");
            var view=new WebView2(); views.Add(view); stack.Children.Add(view);
            var controller=env.CreateCoreWebView2ControllerOptions();
            controller.IsInPrivateModeEnabled=true;
            await view.EnsureCoreWebView2Async(env,controller);
            CoreWebView2 core=view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            string? expectedPath=label switch { "A"=>"/a", "B"=>"/b", "wrong"=>"/wrong", _=>null };
            bool ownedAuthRequest=false;
            core.NavigationStarting+=(_,e)=>{
                if (!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)) { ownedAuthRequest=false;e.Cancel=true;return; }
                bool owned=IsFixtureDestination(uri,origin.Base);
                ownedAuthRequest=(owned && uri.AbsolutePath==expectedPath) || (withholdAmbiguous && uri==proxy);
                if (browserOwnsPrompt) {
                    if (!(owned && uri.AbsolutePath=="/a") && uri.AbsoluteUri!="about:blank") e.Cancel=true;
                } else if (!owned && uri!=proxy && uri.AbsoluteUri!="about:blank") e.Cancel=true;
            };
            if (browserOwnsPrompt) return core;
            core.BasicAuthenticationRequested+=(_,e)=>{
                Uri.TryCreate(e.Uri,UriKind.Absolute,out var challenger);
                // Only this synthetic fixture supplies a single answer for its known
                // positive challenges. Ambiguous and non-proxy cases never get any.
                bool candidate=sample is not null && ownedAuthRequest && challenger==proxy
                    && e.Challenge.Contains(Realm,StringComparison.Ordinal) && !observations.Any(o=>o.Supplied);
                bool supply=candidate && !withholdAmbiguous;
                observations.Add(new(challenger,e.Challenge,candidate,supply));
                if (supply) {
                    e.Response.UserName=User;
                    e.Response.Password=sample;
                } else e.Cancel=true;
            };
            return core;
        }
    }

    private static bool IsFixtureDestination(Uri value,Uri origin)=>value.Scheme=="http" && value.Host==origin.Host
        && value.Port==origin.Port && value.UserInfo.Length==0 && value.Query.Length==0 && value.Fragment.Length==0
        && value.AbsolutePath is "/a" or "/b" or "/protected" or "/wrong" or "/offline";

    private static async Task<bool> Visit(CoreWebView2 core,Uri target,TimeSpan? timeout=null)
    {
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigation=null;
        void Starting(object? sender,CoreWebView2NavigationStartingEventArgs e) {
            if (Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri) && uri==target) navigation=e.NavigationId;
        }
        void Completed(object? sender,CoreWebView2NavigationCompletedEventArgs e) {
            if (navigation==e.NavigationId) completion.TrySetResult(e.IsSuccess);
        }
        core.NavigationStarting+=Starting;
        core.NavigationCompleted+=Completed;
        try { core.Navigate(target.AbsoluteUri);return await completion.Task.WaitAsync(timeout??TimeSpan.FromSeconds(12)); }
        finally { core.NavigationStarting-=Starting;core.NavigationCompleted-=Completed; }
    }

    private static void Need(bool check,string error) { if(!check) throw new InvalidOperationException(error); }
}
