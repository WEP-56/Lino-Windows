using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// Runs the real single managed relay against an already-seeded normal fixture
// Space. It cannot accept a browser profile path or a network destination.
internal static partial class ManagedPersistentProfileSmoke
{
    internal static async Task RunAsync(string archivePath,Fixture origin)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(85));
        var token=deadline.Token;
        var target=ManagedWebViewProfileTarget.AllocatePersistentFixture(Guid.NewGuid());
        var storageOrigin=new Uri(origin.Url);
        string nonce=Guid.NewGuid().ToString("N");
        var uri=new Uri($"http://lino-managed-normal-{nonce}.invalid/route?run={nonce}");
        if (storageOrigin.Scheme!=Uri.UriSchemeHttp || storageOrigin.Host!="127.0.0.1")
            throw new InvalidOperationException("Expected the existing owned IPv4 loopback origin.");
        // Seed through an ordinary normal controller in the exact GUID UDF.
        // This loopback origin is never a managed-navigation target.
        Console.WriteLine("Managed normal fixture: seed the owned loopback profile and retire its ordinary controller.");
        await using (var seed=new ExclusivePersistentSpaceSmoke.View())
        {
            await seed.OpenAsync(target.Folder,origin.Url+"probe?seed-managed-fixture",token);
            await ExclusivePersistentSpaceSmoke.SeedAsync(seed.Core,"managed",token);
            await ExclusivePersistentSpaceSmoke.CheckAsync(seed.Core,"managed",storageOrigin.AbsoluteUri,token);
        }

        using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        upstream.Start();
        const string title="Managed persistent fixture marker";
        var proxy=new SavedProxyProfile(Guid.NewGuid(),"Owned persistent fixture upstream",$"http://{upstream.LocalEndpoint}");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var anchor=new WebView2 { Width=1,Height=1,Focusable=false,IsHitTestVisible=false,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top };
        var tab=new WebView2();
        var grid=new Grid();
        grid.Children.Add(anchor);
        grid.Children.Add(tab);
        var window=new Window { Content=grid,Width=400,Height=280,ShowInTaskbar=false,ShowActivated=false };
        Task? service=null;
        ManagedTemporaryProxySession? scope=null;
        bool anchorTransferred=false,attachCalled=false;
        void NoUpstream()
        {
            if(upstream.Pending()) throw new InvalidOperationException("A normal managed profile reached upstream before a real attached tab navigated.");
        }
        try
        {
            window.Show();
            await TabSurface.WaitUntilLoadedAsync(anchor,token);
            Console.WriteLine("Managed normal fixture: start deny-first and prove exact Utility identity.");
            anchorTransferred=true;
            scope=await ManagedTemporaryProxySession.StartPersistentFixtureAsync(anchor,target,archivePath,proxy,token,NoUpstream);
            NoUpstream();
            await TabSurface.WaitUntilLoadedAsync(tab,token);
            Console.WriteLine("Managed normal fixture: attach a non-InPrivate tab to the seeded UDF.");
            attachCalled=true;
            var core=await scope.AttachAsync(tab,token);
            if(!target.Matches(core) || core.BrowserProcessId!=anchor.CoreWebView2.BrowserProcessId)
                throw new InvalidOperationException("The managed tab did not attach to the exact normal exclusive target.");
            NoUpstream();

            var completed=new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong? navigation=null;
            void Starting(object? sender,CoreWebView2NavigationStartingEventArgs args)
            {
                if(navigation!=null || args.IsRedirected || args.Uri!=uri.AbsoluteUri || !scope.AdmitNavigation(tab,args.Uri))
                {
                    args.Cancel=true;
                    if(args.Uri==uri.AbsoluteUri && navigation==null)
                        completed.TrySetException(new InvalidOperationException("Managed navigation rejected the reserved synthetic origin."));
                    return;
                }
                navigation=args.NavigationId;
            }
            void Completed(object? sender,CoreWebView2NavigationCompletedEventArgs args)
            {
                if(args.NavigationId==navigation) completed.TrySetResult(args);
            }
            service=ServeMarkerAsync(upstream,uri,title,stop.Token);
            core.NavigationStarting+=Starting;
            core.NavigationCompleted+=Completed;
            try
            {
                Console.WriteLine("Managed normal fixture: navigate once to the reserved .invalid marker.");
                core.Navigate(uri.AbsoluteUri);
                var result=await completed.Task.WaitAsync(token);
                if(!result.IsSuccess || core.Source!=uri.AbsoluteUri || core.DocumentTitle!=title)
                    throw new InvalidOperationException($"Managed normal controller failed its owned upstream marker: {result.WebErrorStatus}.");
                await service.WaitAsync(token);
                // The native cookie manager can inspect this exact owned
                // origin without a managed tab navigating to loopback.
                await ExclusivePersistentSpaceSmoke.CheckCookieAsync(core,"managed",storageOrigin.AbsoluteUri,token);
                Console.WriteLine("PASS managed .invalid marker reached the owned upstream; the existing synthetic loopback cookie remains present");
            }
            finally
            {
                core.NavigationStarting-=Starting;
                core.NavigationCompleted-=Completed;
            }
        }
        finally
        {
            try
            {
                if(scope is not null)
                {
                    Console.WriteLine("Managed normal fixture: retire exact managed WebView and relay.");
                    scope.StopAdmission();
                    await scope.DisposeAsync();
                }
                else if(!anchorTransferred) anchor.Dispose();
            }
            finally
            {
                if(!attachCalled) tab.Dispose();
                window.Close();
                stop.Cancel();
                if(service is not null) await WebViewFrontendGateSmoke.DrainServerAsync(service,stop.Token);
            }
        }
        Console.WriteLine("Managed normal fixture: reopen the same GUID UDF as an ordinary normal controller.");
        target.RequireStartPath(); // Managed retirement must never delete a normal UDF.
        await using (var reopened=new ExclusivePersistentSpaceSmoke.View())
        {
            await reopened.OpenAsync(target.Folder,origin.Url+"probe?reopen-managed-fixture",token);
            await ExclusivePersistentSpaceSmoke.CheckAsync(reopened.Core,"managed",storageOrigin.AbsoluteUri,token);
        }
        Console.WriteLine("PASS exact managed retirement leaves the original normal Space UDF and its synthetic storage intact");
    }

    private static async Task ServeMarkerAsync(TcpListener upstream,Uri uri,string title,CancellationToken token)
    {
        for (int attempt=0;attempt<16;attempt++)
        {
            using var peer=await upstream.AcceptTcpClientAsync(token);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            using var stream=peer.GetStream();
            try
            {
                string header=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,limit.Token);
                bool tunneled=Matches(header,$"CONNECT {uri.Host}:{uri.Port}");
                if(tunneled)
                {
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),limit.Token);
                    header=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,limit.Token);
                }
                if(!(tunneled && Matches(header,"GET "+uri.PathAndQuery)) && !Matches(header,"GET "+uri.AbsoluteUri)) continue;
                string body=$"<title>{title}</title><link rel=\"icon\" href=\"data:,\">";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),limit.Token);
                return;
            }
            catch(IOException) { }
            catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
        }
        throw new InvalidOperationException("No exact managed normal fixture marker request arrived.");
    }

    private static bool Matches(string header,string line)=>
        header.StartsWith(line+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
        header.StartsWith(line+" HTTP/1.0\r\n",StringComparison.Ordinal);
}
