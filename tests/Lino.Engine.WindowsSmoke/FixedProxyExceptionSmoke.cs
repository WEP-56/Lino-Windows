using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static class FixedProxyExceptionSmoke
{
    internal static async Task RunAsync(string root,Window owner)
    {
        var stack=new Grid();
        var views=new List<WebView2>();
        var window=new Window {Owner=owner,Width=480,Height=320,Title="Owned fixed proxy exception fixture",Content=stack};
        window.Show();
        try {await CheckAsync(root,stack,views).WaitAsync(TimeSpan.FromSeconds(55));}
        finally
        {
            foreach(var view in views) view.Dispose();
            window.Close();
        }
    }

    private static async Task CheckAsync(string root,Panel stack,List<WebView2> views)
    {
        string accepted="only-"+Guid.NewGuid().ToString("N")+".fixture.invalid";
        string child="child."+accepted;
        string similar="other-"+accepted;
        string fallback="unlisted-"+accepted;

        var direct=new ConcurrentQueue<string>();
        var proxied=new ConcurrentQueue<string>();
        using var origin=new LoopbackHttp(req=>
        {
            if(req.Target is not ("/default" or "/accepted" or "/child" or "/similar" or "/unlisted"))
                return Task.FromResult(new SampleResponse(400,"Bad Request","not an owned case"));
            direct.Enqueue(req.Target);
            return Task.FromResult(SampleResponse.Success("direct-"+req.Target[1..]));
        });
        origin.Start();
        int port=origin.Base.Port;
        var requests=new[]{
            new Uri($"http://{accepted}:{port}/default"),new Uri($"http://{accepted}:{port}/accepted"),
            new Uri($"http://{child}:{port}/child"),new Uri($"http://{similar}:{port}/similar"),
            new Uri($"http://{fallback}:{port}/unlisted")
        };
        using var proxy=new LoopbackHttp(req=>
        {
            if(!Uri.TryCreate(req.Target,UriKind.Absolute,out var target) || !requests.Contains(target))
                return Task.FromResult(new SampleResponse(502,"Bad Gateway","not an owned case"));
            proxied.Enqueue(target.AbsolutePath);
            return Task.FromResult(SampleResponse.Success("proxy-"+target.AbsolutePath[1..]));
        });
        proxy.Start();

        using var unavailable=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)
        {ExclusiveAddressUse=true};
        unavailable.Bind(new IPEndPoint(IPAddress.Loopback,0)); // Owned and reserved, but never listens.
        var deadEndpoint=$"http://{unavailable.LocalEndPoint}";
        string endpoint=proxy.Base.GetLeftPart(UriPartial.Authority);

        async Task<CoreWebView2> Open(string label,string fixedEndpoint,string? hosts)
        {
            FixtureIsolation.RequireCleanOverrides();
            string arguments=FixedProxyExceptions.BrowserArguments(fixedEndpoint,
                hosts is null?null:FixedProxyExceptions.Bind(fixedEndpoint,hosts));
            // Test-only name resolution; real browser direct/proxy selection still
            // happens before this mapping. No system hosts/DNS editing or external origin.
            var options=new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments=arguments+
                    $" --host-resolver-rules=\"MAP {accepted} 127.0.0.1,MAP {child} 127.0.0.1,"+
                    $"MAP {similar} 127.0.0.1,MAP {fallback} 127.0.0.1,MAP * ~NOTFOUND\" --disable-background-networking"
            };
            string folder=Path.Combine(root,"fixed-exceptions-"+label);
            var env=await CoreWebView2Environment.CreateAsync(null,folder,options);
            Need(string.Equals(Path.TrimEndingDirectorySeparator(env.UserDataFolder),folder,StringComparison.OrdinalIgnoreCase),
                "Fixed exception test got an unexpected profile folder.");
            var view=new WebView2(); views.Add(view);stack.Children.Add(view);
            await view.EnsureCoreWebView2Async(env);
            var core=view.CoreWebView2;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.NavigationStarting+=(_,e)=>
            {
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri) ||
                    (uri.AbsoluteUri!="about:blank" && !requests.Contains(uri))) e.Cancel=true;
            };
            return core;
        }

        var baseline=await Open("default",endpoint,null);
        Need(await Visit(baseline,requests[0]) && baseline.DocumentTitle=="proxy-default" &&
            proxied.Contains("/default") && !direct.Contains("/default"),"Default ordinary fixed route unexpectedly went direct.");

        var enabled=await Open("explicit",endpoint,accepted);
        Need(await Visit(enabled,requests[1]) && enabled.DocumentTitle=="direct-accepted" &&
            direct.Contains("/accepted") && !proxied.Contains("/accepted"),"Explicit exact domain did not connect directly.");
        Need(await Visit(enabled,requests[2]) && enabled.DocumentTitle=="proxy-child" &&
            await Visit(enabled,requests[3]) && enabled.DocumentTitle=="proxy-similar" &&
            proxied.Contains("/child") && proxied.Contains("/similar") && !direct.Contains("/child") && !direct.Contains("/similar"),
            "A subdomain or similar suffix inherited the direct exception.");

        var dead=await Open("no-fallback",deadEndpoint,accepted);
        Need(!await Visit(dead,requests[4]) && !direct.Contains("/unlisted"),
            "Proxy failure unexpectedly sent an unmatched request to the direct origin.");
        Need(origin.Errors.IsEmpty && proxy.Errors.IsEmpty,"Owned HTTP exception fixture reported a handler error.");
        Console.WriteLine("PASS ordinary fixed route has no new implicit exceptions, one explicit exact match, and no unmatched direct fallback");
    }

    private static async Task<bool> Visit(CoreWebView2 core,Uri target)
    {
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? id=null;
        void Starting(object? _,CoreWebView2NavigationStartingEventArgs e)
        {if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri) && uri==target) id=e.NavigationId;}
        void Completed(object? _,CoreWebView2NavigationCompletedEventArgs e)
        {if(id==e.NavigationId) completion.TrySetResult(e.IsSuccess);}
        core.NavigationStarting+=Starting;
        core.NavigationCompleted+=Completed;
        try {core.Navigate(target.AbsoluteUri);return await completion.Task.WaitAsync(TimeSpan.FromSeconds(9));}
        finally {core.NavigationStarting-=Starting;core.NavigationCompleted-=Completed;}
    }

    private static void Need(bool ok,string message) {if(!ok) throw new InvalidOperationException(message);}
}
