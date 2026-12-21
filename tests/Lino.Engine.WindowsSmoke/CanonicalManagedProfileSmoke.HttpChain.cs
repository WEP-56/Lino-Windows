using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class CanonicalManagedProfileSmoke
{
    internal const string HttpChainSwitch="--canonical-managed-http-chain";

    internal static int RunHttpChain(string archive)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
                !Environment.UserInteractive || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("LINO_CANONICAL_CHAIN_RUNNER")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
                Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
                    "WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-chain.yml@refs/heads/main")
                throw new InvalidOperationException("Canonical chain smoke requires its distinct disposable GitHub-hosted Windows job.");
            var app=new CanonicalChainApp(ClaimEmptyCanonicalRoot(),archive){ShutdownMode=ShutdownMode.OnExplicitShutdown};
            return app.Run();
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    private sealed class CanonicalChainApp(string root,string archive) : App
    {
        protected override async void OnStartup(StartupEventArgs args)
        {
            // Use the real default App.Profile provider, but not product
            // process registration, external activation or automatic windows.
            int result=0;
            try {await VerifyCanonicalChainAsync(this,root,archive);}
            catch(CanonicalChainObservationInterrupted error)
            {
                // A peer reset before we could inspect its application bytes
                // is not a verified empty socket. This run is inconclusive,
                // never a successful zero-traffic assertion.
                Console.Error.WriteLine("INCONCLUSIVE canonical chain wire observation (fresh full-run retest required): "+error);
                result=75;
            }
            catch(Exception error){Console.Error.WriteLine(error);result=1;}
            finally {Shutdown(result);}
        }
    }

    private static async Task VerifyCanonicalChainAsync(App app,string root,string archive)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(145));
        var token=budget.Token;
        using var origin=new Fixture();
        using var first=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        using var second=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        first.Start();
        second.Start();
        var entry=new SavedProxyProfile(Guid.NewGuid(),"Canonical owned chain entry",$"http://{first.LocalEndpoint}");
        var exit=new SavedProxyProfile(Guid.NewGuid(),"Canonical owned chain exit",$"http://{second.LocalEndpoint}");
        var routes=new[]{entry,exit};
        var chain=SavedHttpProxyChains.Create("Canonical known ordered pair",entry,exit,routes,[]);
        string seedMarker="canonical-chain-"+Guid.NewGuid().ToString("N"), seedAddress=origin.Url+"probe?chain-seed";
        Guid id,tabId;
        using (var seed=new BrowserStore(Path.Combine(root,"browser.db")))
        {
            var settings=seed.LoadSettings();
            settings.OnboardingComplete=true;
            settings.RestoreSession=true;
            settings.SavedProxies.AddRange(routes);
            settings.SavedHttpChains=[chain];
            seed.SaveSettings(settings);
            var session=seed.LoadSession();
            var space=session.Spaces.Single();
            id=space.Id;
            var tab=new TabState{Url="about:blank",Title="Original owned canonical tab"};
            tabId=tab.Id;
            space.Tabs.Add(tab);
            space.SelectedTabId=tabId;
            space.Preferences[SavedProxyProfiles.Preference]=entry.Id.ToString("D");
            seed.SaveSession(session);
            seed.RecordVisit(id,seedAddress,"Prior owned canonical chain history");
            seed.ReserveManagedHttpChainOnRestart(session,settings,id,chain);
        }
        string udf=Path.Combine(root,"WebView2",id.ToString("N"));
        Console.WriteLine("Canonical V3 phase: seed cookies/storage in the original ordinary default profile.");
        await using (var before=new ExclusivePersistentSpaceSmoke.View())
        {
            await before.OpenAsync(udf,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(before.Core,udf))
                throw new InvalidOperationException("The seed did not use the exact canonical ordinary profile.");
            await ExclusivePersistentSpaceSmoke.SeedAsync(before.Core,seedMarker,token);
        }

        var profile=app.Profile;
        if(profile.ManagedStartupFixture is not null || !profile.IsSpaceRendererBlocked(id) ||
           profile.HasRequestedSpaceEnvironment(id) || profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id)!=null ||
           profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id,allowChain:true)!=new ManagedStartupRoute(entry,exit))
            throw new InvalidOperationException("The real App.Profile did not hold the V3 route and deny default V2 admission.");
        bool productEnabled=typeof(MainWindow).GetField("ManagedPersistentHttpChainEnabled",BindingFlags.Static|BindingFlags.NonPublic)
            ?.GetValue(null) is bool enabled ? enabled : throw new InvalidOperationException("Missing explicit product V3 gate.");
        if(!productEnabled)throw new InvalidOperationException("Expected the verified experimental V3 product gate to be enabled.");
        // The ordinary UI displays the held reservation without waking a renderer.
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        app.Resources.MergedDictionaries.Add(resources);
        var held=new MainWindow(profile);
        try
        {
            held.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var pick=(Button)held.FindName("PickHeldManagedArchive");
            var start=(Button)held.FindName("StartHeldManagedButton");
            var status=(TextBlock)held.FindName("HeldManagedArchiveStatus");
            var recovery=(ComboBox)held.FindName("ManagedSpaceRecoveryRoute");
            var initial=status.Text.IndexOf(entry.Name,StringComparison.Ordinal);
            var initialEndpoint=status.Text.IndexOf(entry.Endpoint,StringComparison.Ordinal);
            var last=status.Text.IndexOf(exit.Name,StringComparison.Ordinal);
            var lastEndpoint=status.Text.IndexOf(exit.Endpoint,StringComparison.Ordinal);
            bool frozenOrdered=status.IsVisible && initial>=0 && initialEndpoint>initial &&
                last>initialEndpoint && lastEndpoint>last;
            if(!((FrameworkElement)held.FindName("ErrorBox")).IsVisible || !pick.IsVisible ||
               pick.IsEnabled!=productEnabled || frozenOrdered!=productEnabled || start.IsEnabled || start.IsDefault ||
               !recovery.IsVisible || recovery.SelectedIndex!=-1 ||
               ((TabSurface)held.FindName("Surface")).IsVisible || profile.HasRequestedSpaceEnvironment(id) ||
               first.Pending() || second.Pending())
                throw new InvalidOperationException("Canonical V3 held UI did not match its gate, frozen ordered route, or renderer/traffic boundary.");
            Console.WriteLine($"PASS held canonical V3 controls match the explicit product gate (enabled={productEnabled}), with no traffic.");
        }
        finally {held.Close();}

        // Reflection is used only while the product entry is still staged off;
        // the enabled candidate must use the real production entry.
        try
        {
            await CheckCanonicalChainWindowAsync(archive,profile,id,tabId,udf,seedAddress,seedMarker,first,second,false,productEnabled,token);
            await CheckCanonicalChainWindowAsync(archive,profile,id,tabId,udf,seedAddress,seedMarker,first,second,true,productEnabled,token);
        }
        finally {app.Resources.MergedDictionaries.Remove(resources);}
        var saved=profile.Store.LoadSession().Spaces.Single();
        if(saved.Id!=id || saved.SelectedTabId!=tabId || !saved.Tabs.Any(tab=>tab.Id==tabId) ||
           !profile.Store.GetHistory(id).Any(entry=>entry.Url==seedAddress) || !profile.IsSpaceRendererBlocked(id))
            throw new InvalidOperationException("The canonical named Space lost its logical tabs, held state or history.");
        await using (var after=new ExclusivePersistentSpaceSmoke.View())
        {
            await after.OpenAsync(udf,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(after.Core,udf))
                throw new InvalidOperationException("Reopen did not use the original canonical profile.");
            await ExclusivePersistentSpaceSmoke.CheckAsync(after.Core,seedMarker,seedAddress,token);
        }
        Console.WriteLine("PASS actual held MainWindow bridge with canonical App.Profile V3 HTTP chain, entry refusal without an exit connection, and normal storage after retirement");
        await CheckCanonicalNamedChainReserveMenuAsync(root,token);
    }

    private static async Task CheckCanonicalChainWindowAsync(string archive,BrowserProfile profile,Guid id,Guid tabId,string udf,
        string seedAddress,string seedMarker,TcpListener first,TcpListener second,bool reject,bool productEnabled,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        string scenario=reject?"entry refusal":"ordered marker";
        string nonce=Guid.NewGuid().ToString("N"), host="lino-canonical-chain-"+nonce+".invalid";
        string path="/canonical-chain-"+nonce, address=(reject?"https":"http")+"://"+host+path;
        string authority=host+(reject?":443":":80");
        string body=$"<title>{nonce}</title><link rel=\"icon\" href=\"data:,\">";
        string response=$"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var window=new MainWindow(profile);
        var surface=(TabSurface)window.FindName("Surface");
        var original=profile.Session.Spaces.Single(space=>space.Id==id).Tabs.Single(tab=>tab.Id==tabId);
        var wire=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var browserEnded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? server=null;
        Task<TcpClient>? unexpectedExit=null;
        try
        {
            Console.WriteLine($"Canonical V3 phase: start exact engine, {scenario}.");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            bool started=await window.StartHeldManagedSpaceAsync(id,archive,token);
            if(productEnabled)
            {
                if(!started)throw new InvalidOperationException("The enabled production entry refused its exact canonical V3 route.");
            }
            else
            {
                if(started || window.HasManagedPersistentLatch)
                    throw new InvalidOperationException("Default product unexpectedly enabled V3.");
                var bridge=typeof(MainWindow).GetMethod("StartHeldManagedSpaceCoreAsync",hidden)!;
                if(!await (Task<bool>)bridge.Invoke(window,[id,archive,token,null,null,true,false,false])!)
                    throw new InvalidOperationException("Actual held MainWindow refused canonical V3 startup.");
            }
            var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2
                ?? throw new InvalidOperationException("No attached browser.");
            if(!window.HasManagedPersistentLatch || !window.ExcludesPublicIntegrations || window.ManagedTemporaryPortForFixture is null ||
               !ManagedWebViewProfileTarget.MatchesOrdinaryProfile(core,udf) ||
               profile.HasRequestedSpaceEnvironment(id) || first.Pending() || second.Pending())
                throw new InvalidOperationException("The new canonical managed controller had a wrong profile or sent premature traffic.");
            await ExclusivePersistentSpaceSmoke.CheckCookieAsync(core,seedMarker,seedAddress,token);
            if(reject) unexpectedExit=second.AcceptTcpClientAsync(stop.Token).AsTask();
            var entry=ManagedTemporarySpaceWindowSmoke.ServeChainEntryAsync(first,(IPEndPoint)second.LocalEndpoint,
                authority,path,address,response,body,reject,wire,browserEnded.Task,stop.Token);
            server=reject ? entry : Task.WhenAll(entry,ManagedTemporarySpaceWindowSmoke.ServeChainExitAsync(
                second,authority,path,address,response,body,wire.Task,stop.Token));
            var browser=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(TabPageState page)
            {
                if(page.SpaceId!=id.ToString() || page.TabId==tabId.ToString() || page.IsLoading)return;
                if(page.Title==nonce && page.Url==address)browser.TrySetResult(true);
                else if(page.Error is {Length:>0})browser.TrySetResult(false);
            }
            surface.PageChanged+=Observe;
            try
            {
                typeof(MainWindow).GetMethod("OpenUrl",hidden)!.Invoke(window,[address,null]);
                await (await Task.WhenAny(browser.Task,server).WaitAsync(token));
                if((await browser.Task.WaitAsync(token))==reject)
                    throw new InvalidOperationException($"Canonical chain {scenario} returned the wrong browser outcome.");
                browserEnded.TrySetResult();
                await wire.Task.WaitAsync(token);
                if(!reject)await server.WaitAsync(token); // Refusal listener stays armed until exact retirement.
            }
            finally {surface.PageChanged-=Observe;}
            typeof(MainWindow).GetMethod("SelectTab",hidden)!.Invoke(window,[original]);
            if(!reject)
                await CheckPendingChainPeersAsync(first,(IPEndPoint)second.LocalEndpoint,beforeStop:true,token);
            Console.WriteLine($"Canonical V3 phase: {scenario} confirmed; close the exact browser.");
        }
        finally
        {
            try
            {
                try {window.Close();}
                finally {await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));}
            }
            finally
            {
                stop.Cancel();
                try {if(server is not null)await WebViewFrontendGateSmoke.DrainServerAsync(server,stop.Token);}
                finally
                {
                    if(unexpectedExit is not null)
                    {
                        try
                        {
                            using var unexpected=await unexpectedExit.WaitAsync(TimeSpan.FromSeconds(2));
                            throw new InvalidOperationException("The reachable exit was contacted after entry refusal.");
                        }
                        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
                    }
                }
            }
        }
        if(second.Pending())
            throw new InvalidOperationException("Unexpected canonical exit socket remained after the exact scope retired.");
        await CheckPendingChainPeersAsync(first,(IPEndPoint)second.LocalEndpoint,beforeStop:false,token);
    }

    private sealed class CanonicalChainObservationInterrupted(string message,SocketException error):IOException(message,error);

    private static async Task<TcpClient> AcceptPendingChainPeerAsync(TcpListener first,string phase,CancellationToken token)
    {
        try {return await first.AcceptTcpClientAsync(token);}
        catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
        {
            throw new CanonicalChainObservationInterrupted(
                $"Pending canonical entry connection reset or aborted before accept returned an inspectable socket ({phase}).",error);
        }
    }

    private static async Task CheckPendingChainPeersAsync(TcpListener first,IPEndPoint second,bool beforeStop,CancellationToken token)
    {
        string phase=beforeStop?"pre-stop, armed":"after exact retirement";
        int empty=0, exact=0;
        for(int i=0;i<8 && first.Pending();i++)
        {
            using var peer=await AcceptPendingChainPeerAsync(first,phase,token);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(1));
            var firstByte=new byte[1];
            int received;
            try {received=await peer.Client.ReceiveAsync(firstByte.AsMemory(),SocketFlags.Peek,limit.Token);}
            catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                throw new CanonicalChainObservationInterrupted(
                    $"Pending canonical entry connection reset or aborted before received bytes were observable ({phase}).",error);
            }
            catch(OperationCanceledException error) when(!token.IsCancellationRequested)
            {throw new InvalidOperationException($"Unclassified pending canonical entry socket ({phase}).",error);}
            if(received==0) {empty++;continue;}
            string header;
            try {header=await WebViewFrontendGateSmoke.ReadHeaderAsync(peer.GetStream(),limit.Token);}
            catch(Exception error) when(error is IOException or OperationCanceledException)
            {throw new InvalidOperationException($"Partial application bytes on pending canonical entry socket ({phase}).",error);}
            string request="CONNECT "+second;
            bool exactOuter=header.StartsWith(request+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
                header.StartsWith(request+" HTTP/1.0\r\n",StringComparison.Ordinal);
            if(!beforeStop || !exactOuter || peer.Available!=0)
                throw new InvalidOperationException($"Unexpected nonempty canonical entry socket ({phase}; exact outer CONNECT={exactOuter}).");
            // Proven received while still armed and addressed only to our
            // synthetic exit. Close unanswered; never forward it to hop two.
            exact++;
        }
        if(first.Pending()) throw new InvalidOperationException($"Canonical entry exceeded its bounded pending-socket check ({phase}).");
        Console.WriteLine($"Canonical chain pending check ({phase}): empty={empty}, unanswered owned outer CONNECT={exact}.");
    }
}
