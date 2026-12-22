using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class CanonicalManagedProfileSmoke
{
    internal const string MixedSwitch="--canonical-managed-mixed";
    internal static int RunMixed(string archive)
    {
        try
        {
            if(!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" || Environment.GetEnvironmentVariable("LINO_CANONICAL_MIXED_RUNNER")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!="WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-mixed.yml@refs/heads/main")
                throw new InvalidOperationException("Mixed chain proof requires its dedicated disposable hosted Windows job.");
            var app=new CanonicalMixedApp(ClaimEmptyCanonicalRoot(),archive){ShutdownMode=ShutdownMode.OnExplicitShutdown};return app.Run();
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    internal const string MixedReserveSwitch="--canonical-managed-mixed-reserve";
    internal static int RunMixedReserve()
    {
        if(!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" || Environment.GetEnvironmentVariable("LINO_CANONICAL_MIXED_RUNNER")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!="WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-mixed.yml@refs/heads/main")
            throw new InvalidOperationException("Affirmative mixed reserve proof requires its dedicated hosted job.");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Startup+=async (_,_)=>
        {
            try{await VerifyAffirmativeReserveAsync(app,mixed:true);}catch(Exception error){Console.Error.WriteLine(error);app.Shutdown(1);}
        };return app.Run();
    }

    private sealed class CanonicalMixedApp(string root,string archive):App
    {
        protected override async void OnStartup(StartupEventArgs args)
        {
            int rc=0;try{await ManagedAdvancedProtocolSmoke.CheckAsync(archive,ManagedProtocol.Vless,(peer,token)=>VerifyMixedAsync(this,root,archive,peer,token));}
            catch(Exception error){Console.Error.WriteLine(error);rc=1;}finally{Shutdown(rc);}
        }
    }
    private static async Task VerifyMixedAsync(App app,string root,string archive,ManagedAdvancedProtocolSmoke.CanonicalPeer peer,CancellationToken token)
    {
        using var origin=new Fixture();using var first=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};first.Start();
        using var bridge=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};bridge.Start();
        int bridgePort=((IPEndPoint)bridge.LocalEndpoint).Port;
        string exitHost="lino-mixed-exit-"+Guid.NewGuid().ToString("N")+".invalid",authority=$"{exitHost}:{bridgePort}";
        var entry=new SavedProxyProfile(Guid.NewGuid(),"Owned HTTP entry",$"http://{first.LocalEndpoint}");
        var good=Node(peer.Secret,"Owned VLESS exit");var bad=Node(peer.Wrong,"Owned wrong VLESS exit");
        var pair=new SavedHttpAdvancedChain(Guid.NewGuid(),"Owned HTTP to VLESS",entry.Id,good.Id);
        var wrongPair=new SavedHttpAdvancedChain(Guid.NewGuid(),"Owned HTTP to wrong VLESS",entry.Id,bad.Id);
        string seedAddress=origin.Url+"probe?mixed-seed",seedMarker="canonical-mixed-"+Guid.NewGuid().ToString("N");
        var cases=new List<(Guid Space,Guid Tab, string Folder,int Mode)>();string database=Path.Combine(root,"browser.db");
        using(var store=new BrowserStore(database))
        {
            var settings=store.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;settings.SavedProxies=[entry];store.SaveSettings(settings);
            var session=store.LoadSession();
            for(int i=0;i<3;i++)
            {
                var space=i==0?session.Spaces.Single():new SpaceState{Name="Owned mixed case "+i};if(i>0)session.Spaces.Add(space);
                var tab=new TabState{Url="about:blank",Title="Owned original tab"};space.Tabs.Add(tab);space.SelectedTabId=tab.Id;
                cases.Add((space.Id,tab.Id,Path.Combine(root,"WebView2",space.Id.ToString("N")),i));
            }
            store.SaveSession(session);foreach(var scenario in cases)store.RecordVisit(scenario.Space,seedAddress,"Owned previous history");
            var protectedNodes=store.SaveManagedProxyNodes(store.LoadManagedProxyNodes(),[good,bad]);
            var named=store.SaveHttpAdvancedChains(store.LoadHttpAdvancedChains(),[pair,wrongPair]);
            foreach(var scenario in cases){store.ReserveManagedMixedOnRestart(store.LoadSession(),settings,scenario.Space,named,protectedNodes,scenario.Mode==2?wrongPair:pair);}
        }
        foreach(var scenario in cases)
        {
            await using var before=new ExclusivePersistentSpaceSmoke.View();await before.OpenAsync(scenario.Folder,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(before.Core,scenario.Folder))throw new InvalidOperationException("Wrong original mixed profile.");
            await ExclusivePersistentSpaceSmoke.SeedAsync(before.Core,seedMarker,token);
        }
        var profile=app.Profile;bool enabled=typeof(MainWindow).GetField("ManagedPersistentMixedEnabled",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) is true;
        Guid positiveId=cases[0].Space;
        if(profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,positiveId,allowChain:true,allowAdvanced:true)!=null ||
            profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,positiveId,allowMixed:true)?.MixedChain!=pair)
            throw new InvalidOperationException("Mixed route not held behind exact V5 selection.");
        var namedCatalog=profile.Store.LoadHttpAdvancedChains();var removed=profile.Store.SaveHttpAdvancedChains(namedCatalog,[wrongPair]);
        if(profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,positiveId,allowMixed:true)!=null)throw new InvalidOperationException("Deleted named mixed route admitted.");
        profile.Store.SaveHttpAdvancedChains(removed,[pair,wrongPair]);
        var oldNodes=profile.Store.LoadManagedProxyNodes();var changed=profile.Store.SaveManagedProxyNodes(oldNodes,[good with {Name="Changed protected exit"},bad]);
        if(profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,positiveId,allowMixed:true)!=null)throw new InvalidOperationException("Changed protected exit admitted.");
        profile.Store.SaveManagedProxyNodes(changed,[good,bad]);
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};app.Resources.MergedDictionaries.Add(resources);
        try
        {
            foreach(var scenario in cases)
            {
                profile.Session.SelectedSpaceId=scenario.Space;profile.Flush();
                await CheckCase(scenario.Space,scenario.Tab,scenario.Folder,scenario.Mode);
            }
        }
        finally{app.Resources.MergedDictionaries.Remove(resources);}
        await using(var after=new ExclusivePersistentSpaceSmoke.View())
        {
            await after.OpenAsync(cases[0].Folder,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(after.Core,cases[0].Folder))throw new InvalidOperationException("Mixed post-retirement UDF changed.");
            await ExclusivePersistentSpaceSmoke.CheckAsync(after.Core,seedMarker,seedAddress,token);
        }
        var durable=profile.Store.LoadSession();var positive=durable.Spaces.Single(space=>space.Id==positiveId);
        if(!profile.Store.GetHistory(positiveId).Any(row=>row.Url==seedAddress) || !positive.Tabs.Any(tab=>tab.Id==cases[0].Tab))throw new InvalidOperationException("Mixed history or logical tab lost.");
        profile.Store.DisableManagedSpaceOnRestart(durable,profile.Store.LoadSettings(),positiveId,positive.Preferences[ManagedSpaceIntent.Preference],entry);
        if(ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single(space=>space.Id==positiveId).Preferences))throw new InvalidOperationException("Mixed recovery stayed held.");
        Console.WriteLine("PASS canonical V5 HTTP entry to protected VLESS exit, exact owned marker, entry-refusal zero exit, wrong exit auth no origin, frozen named/credential changes held, same UDF and explicit recovery.");
        await CheckMixedNamedManagerAsync(root,good,enabled,token);

        SavedManagedProxyNode Node(string credential,string label)
        {
            using var secret=new SecureString();foreach(char c in credential)secret.AppendChar(c);
            using var route=new ManagedProtocolRoute(ManagedProtocol.Vless,authority,"127.0.0.1",null,secret,peer.Ca);
            return route.ProtectForReuse(label,Guid.NewGuid());
        }
        async Task CheckCase(Guid id,Guid tabId,string folder,int mode)
        {
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            bool rejectEntry=mode==1,reject=mode!=0,verified=false;int entryCount=0,exitCount=0;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);CancellationToken ct=stop.Token;
            Task firstTask=ListenAsync(first,async client=>{
                using var stream=client.GetStream();string? request=await ReadMixedHeaderAsync(stream,ct);
                if(request is null)return; // a proven empty EOF only
                if(!request.StartsWith("CONNECT "+authority+" HTTP/1.1\r\n",StringComparison.Ordinal) || !request.Contains("Host: "+authority+"\r\n",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Mixed entry saw the wrong CONNECT authority.");
                Interlocked.Increment(ref entryCount);
                if(rejectEntry){await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),ct);return;}
                using var downstream=new TcpClient(AddressFamily.InterNetwork);await downstream.ConnectAsync(IPAddress.Loopback,bridgePort,ct);
                await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(),ct);
                await RelayAsync(stream,downstream.GetStream(),ct);
            },ct);
            Task bridgeTask=ListenAsync(bridge,async client=>{
                Interlocked.Increment(ref exitCount);using var downstream=new TcpClient(AddressFamily.InterNetwork);
                await downstream.ConnectAsync(IPAddress.Loopback,peer.Port,ct);await RelayAsync(client.GetStream(),downstream.GetStream(),ct);
            },ct);
            var window=new MainWindow(profile);var surface=(TabSurface)window.FindName("Surface");Task? marker=null;Task<TcpClient>? unexpected=null;
            try
            {
                window.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(surface.IsVisible || profile.HasRequestedSpaceEnvironment(id) || ((Button)window.FindName("PickHeldManagedArchive")).IsEnabled!=enabled || entryCount!=0 || exitCount!=0)
                    throw new InvalidOperationException("Held V5 had a renderer or premature connection.");
                bool started=await window.StartHeldManagedSpaceAsync(id,archive,token);
                if(!enabled)
                {
                    if(started || window.HasManagedPersistentLatch)throw new InvalidOperationException("Disabled mixed product gate admitted.");
                    var bridgeMethod=typeof(MainWindow).GetMethod("StartHeldManagedSpaceCoreAsync",hidden)!;
                    started=await (Task<bool>)bridgeMethod.Invoke(window,[id,archive,token,null,null,false,false,true])!;
                }
                if(!started)throw new InvalidOperationException("Exact canonical V5 failed startup.");
                var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2!;
                if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(core,folder)||!window.HasManagedPersistentLatch||!window.ExcludesPublicIntegrations||entryCount!=0||exitCount!=0)
                    throw new InvalidOperationException("Mixed route opened wrong profile or premature traffic.");
                await ExclusivePersistentSpaceSmoke.CheckCookieAsync(core,seedMarker,seedAddress,token);
                string address=reject?$"https://{peer.Host}/wrong-mixed-{mode}":$"http://{peer.Host}{peer.Path}";
                if(reject)unexpected=peer.Origin.AcceptTcpClientAsync(ct).AsTask();else marker=ManagedAdvancedProtocolSmoke.ServeMarkerAsync(peer.Origin,peer.Host,peer.Path,peer.Title,ct);
                var observed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(TabPageState page)
                {
                    if(page.SpaceId!=id.ToString()||page.TabId==tabId.ToString()||page.IsLoading)return;
                    if(page.Url==address&&page.Title==peer.Title)observed.TrySetResult(true);else if(page.Error is {Length:>0})observed.TrySetResult(false);
                }
                surface.PageChanged+=Observe;
                try
                {
                    typeof(MainWindow).GetMethod("OpenUrl",hidden)!.Invoke(window,[address,null]);
                    Task firstFinished=await Task.WhenAny(observed.Task,firstTask,bridgeTask).WaitAsync(token);
                    if(firstFinished!=observed.Task)await firstFinished;
                    if(await observed.Task.WaitAsync(token)==reject)throw new InvalidOperationException("Wrong mixed chain browser result.");
                    if(marker is not null)await marker.WaitAsync(token);
                    if(entryCount<1 || (rejectEntry?exitCount!=0:exitCount<1) || unexpected?.IsCompleted==true)
                        throw new InvalidOperationException("Mixed wire did not prove exact hop admission/refusal.");
                    verified=true;
                    Console.WriteLine($"Mixed case {mode}: exact native browser/wire result observed before retirement (entry={entryCount}, exit={exitCount}).");
                }
                finally{surface.PageChanged-=Observe;}
                var tab=profile.Session.Spaces.Single(space=>space.Id==id).Tabs.Single(row=>row.Id==tabId);
                typeof(MainWindow).GetMethod("SelectTab",hidden)!.Invoke(window,[tab]);
            }
            finally
            {
                try{window.Close();await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));}
                finally
                {
                    stop.Cancel();
                    try {await DrainMixedRelayAsync(firstTask,verified);}
                    finally {await DrainMixedRelayAsync(bridgeTask,verified);}
                    if(marker is not null)try{await marker;}catch(OperationCanceledException) when(stop.IsCancellationRequested){}
                    if(unexpected is not null)try{using var received=await unexpected;throw new InvalidOperationException("Failed mixed route contacted origin.");}catch(OperationCanceledException) when(stop.IsCancellationRequested){}
                }
            }
            if(rejectEntry && exitCount!=0)throw new InvalidOperationException("Entry refusal reached exit after browser completion.");
            Console.WriteLine($"PASS mixed case {mode}, entry={entryCount}, exit={exitCount}.");
        }
    }
    private static async Task CheckMixedNamedManagerAsync(string root,SavedManagedProxyNode exitNode,bool enabled,CancellationToken token)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        string database=Path.Combine(root,"mixed-named-manager-fixture.db");string name="Owned manager mixed pair";
        using var unreachable=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};unreachable.Bind(new IPEndPoint(IPAddress.Loopback,0));
        var entry=new SavedProxyProfile(Guid.NewGuid(),"Manager owned HTTP",$"http://{unreachable.LocalEndPoint}");Guid id,tabId;
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;settings.SavedProxies=[entry];seed.SaveSettings(settings);
            var session=seed.LoadSession();var space=session.Spaces.Single();id=space.Id;
            var tab=new TabState{Url="about:blank",Title="Owned prior tab"};space.Tabs.Add(tab);space.SelectedTabId=tabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=entry.Id.ToString("D");seed.SaveSession(session);seed.SaveManagedProxyNodes(seed.LoadManagedProxyNodes(),[exitNode]);
        }
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};Application.Current.Resources.MergedDictionaries.Add(resources);
        using var profile=new BrowserProfile(database);var owner=new MainWindow(profile);
        try
        {
            owner.Show();var surface=(TabSurface)owner.FindName("Surface");
            bool Ready()=>surface.HasReadyDocument(id.ToString(),tabId.ToString(),"about:blank") && !profile.HasPendingNativeSpaceWork(id)&&!surface.HasPendingNativeWork(id.ToString());
            await Until(Ready);
            foreach(bool save in new[]{false,true})
            {
                var known=owner.OwnedWindows.Cast<Window>().ToHashSet();
                var automate=owner.Dispatcher.InvokeAsync(()=>{
                    var modal=owner.OwnedWindows.Cast<Window>().Single(window=>!known.Contains(window)&&window.IsVisible);
                    try
                    {
                        var first=Find<ComboBox>(modal,"MixedChainEntry");var second=Find<ComboBox>(modal,"MixedChainExit");
                        if(first.SelectedIndex!=-1||second.SelectedIndex!=-1)throw new InvalidOperationException("Mixed pair was implicitly selected.");
                        Find<TextBox>(modal,"MixedChainName").Text=name;first.SelectedIndex=0;second.SelectedIndex=0;
                        Click(Find<Button>(modal,"MixedChainAdd"));
                        if(Find<ListBox>(modal,"MixedChainList").Items.Count!=1||profile.Store.LoadHttpAdvancedChains().Chains.Count!=0)
                            throw new InvalidOperationException("Named mixed draft wrote before Save or failed to add.");
                        Click(Find<Button>(modal,save?"MixedChainSave":"MixedChainCancel"));
                    }
                    finally{if(modal.IsVisible)modal.Close();}
                },DispatcherPriority.Background);
                try{if(enabled)owner.OpenSavedMixedChains(owner);else SavedHttpAdvancedChainsDialog.Manage(owner,profile.Store);}
                finally{if(automate.Status==DispatcherOperationStatus.Pending)automate.Abort();}
                await automate.Task;
                if(profile.Store.LoadHttpAdvancedChains().Chains.Count!=(save?1:0))throw new InvalidOperationException("Mixed manager Cancel/Save boundary failed.");
            }
            var chain=profile.Store.LoadHttpAdvancedChains().Chains.Single();
            if(chain.Name!=name||chain.EntryId!=entry.Id||chain.ExitId!=exitNode.Id|| ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences))
                throw new InvalidOperationException("Named pair changed the route or had wrong identity.");
            nint hwnd=new WindowInteropHelper(owner).Handle;
            bool proved=false;
            for(int attempt=0;attempt<3&&!proved;attempt++)
            {
                await Until(Ready);ContextMenu? popup=null;Action invoke;
                if(enabled)
                {
                    var more=((StackPanel)owner.FindName("ToolbarActions")).Children.OfType<Button>().Single();more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>(popup=PresentationSource.CurrentSources.Cast<PresentationSource>().Select(source=>source.RootVisual).OfType<Visual>()
                        .SelectMany(VisualTree).OfType<ContextMenu>().SingleOrDefault(item=>item.IsOpen && ReferenceEquals(item.PlacementTarget,more))) is not null);
                    var submenu=NativeMenuTree.Items(popup!).Single(item=>Equals(item.Header,MainWindow.L("Reserve a saved HTTP/VLESS pair","预留已保存 HTTP/VLESS 双跳链")));
                    var selected=submenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,name));
                    NativeMenuTree.Reveal(popup!,selected);invoke=()=>selected.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                else
                {
                    var selection=(System.Collections.IEnumerable)typeof(MainWindow).GetMethod("ReservableMixedChains",hidden)!.Invoke(owner,[true])!;
                    object choice=selection.Cast<object>().Single();var action=typeof(MainWindow).GetMethod("ReserveCurrentManagedMixed",hidden)!;invoke=()=>action.Invoke(owner,[choice,true]);
                }
                var invocation=owner.Dispatcher.InvokeAsync(invoke);
                try
                {
                    nint dialog=0;await Until(()=>(dialog=OwnReserveDialog(hwnd))!=0||invocation.Task.IsCompleted);
                    if(dialog==0){await invocation.Task;if(popup is not null)popup.IsOpen=false;continue;}
                    string body=string.Join("\n",StaticReserveTexts(dialog));int firstAt=body.IndexOf(entry.Endpoint,StringComparison.Ordinal);int exitAt=body.IndexOf(exitNode.Name,StringComparison.Ordinal);
                    if(firstAt<0||exitAt<=firstAt||!body.Contains(name,StringComparison.Ordinal)||(ReserveSendMessage(dialog,0x400,0,0).ToInt64()&0xffff)!=7)
                        throw new InvalidOperationException("Mixed reserve confirmation did not show ordered exact pair and default No.");
                    proved=true;
                }
                finally
                {
                    if(OwnReserveDialog(hwnd) is var dialogOwned && dialogOwned!=0)ReservePostMessage(dialogOwned,0x111,7,0);
                    if(invocation.Status==DispatcherOperationStatus.Pending)invocation.Abort();
                }
                await invocation.Task.WaitAsync(token);if(popup is not null)popup.IsOpen=false;
            }
            if(!proved||!owner.IsVisible||owner.HasManagedPersistentLatch||profile.IsManagedSpaceReserved(id)||
                ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences))throw new InvalidOperationException("Mixed reserve decline changed state or never appeared.");
            Console.WriteLine("PASS actual named HTTP/VLESS manager Add/Cancel/Save and ordered reserve confirmation default No, no live or durable reservation.");
        }
        finally{owner.Close();Application.Current.Resources.MergedDictionaries.Remove(resources);}
        async Task Until(Func<bool> condition){using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);budget.CancelAfter(TimeSpan.FromSeconds(15));while(!condition())await Task.Delay(40,budget.Token);}
        static void Click(Button item)=>item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static T Find<T>(DependencyObject start,string automationId) where T:DependencyObject=>LogicalTree(start).OfType<T>().Single(item=>AutomationProperties.GetAutomationId(item)==automationId);
        static IEnumerable<DependencyObject> LogicalTree(DependencyObject start){yield return start;foreach(var kid in LogicalTreeHelper.GetChildren(start).OfType<DependencyObject>())foreach(var nested in LogicalTree(kid))yield return nested;}
        static IEnumerable<DependencyObject> VisualTree(DependencyObject start){yield return start;for(int i=0;i<VisualTreeHelper.GetChildrenCount(start);i++)foreach(var child in VisualTree(VisualTreeHelper.GetChild(start,i)))yield return child;}
    }

    private static async Task ListenAsync(TcpListener listener,Func<TcpClient,Task> handle,CancellationToken token)
    {
        var tasks=new List<Task>();
        try
        {
            while(!token.IsCancellationRequested)
            {
                var client=await listener.AcceptTcpClientAsync(token);
                tasks.Add(OwnAsync(client));
                if(tasks.Count>32)throw new InvalidOperationException("Too many mixed test connections.");
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        finally
        {
            var complete=Task.WhenAll(tasks);
            try{await complete;}catch{if(complete.Exception is { } errors)throw errors.Flatten();throw;}
        }
        async Task OwnAsync(TcpClient client){using(client)try{await handle(client);}catch(OperationCanceledException) when(token.IsCancellationRequested){}}
    }
    private static async Task<string?> ReadMixedHeaderAsync(NetworkStream stream,CancellationToken token)
    {
        byte[] bytes=new byte[8192];for(int i=0;i<bytes.Length;i++)
        {
            int n=await stream.ReadAsync(bytes.AsMemory(i,1),token);if(n==0){if(i==0)return null;throw new InvalidOperationException("Truncated mixed CONNECT header.");}
            if(i>=3&&bytes.AsSpan(i-3,4).SequenceEqual("\r\n\r\n"u8))return Encoding.ASCII.GetString(bytes,0,i+1);
        }
        throw new InvalidOperationException("Oversize mixed CONNECT header.");
    }
    // A reset on an already-established TLS relay is a stream termination,
    // NOT an empty accept or a proof of refusal. Only after independent exact
    // browser marker/error and hop counters succeeded may this closure be
    // retired; a partial CONNECT or any other failure still fails the run.
    private sealed class MixedRelayResetException(IOException cause):IOException("Established mixed TLS relay was reset.",cause) {}
    private static async Task DrainMixedRelayAsync(Task relay,bool verified)
    {
        try{await relay.WaitAsync(TimeSpan.FromSeconds(5));}
        catch(AggregateException error) when(verified && error.Flatten().InnerExceptions.All(cause=>cause is MixedRelayResetException))
        {Console.WriteLine("Observed established relay reset during retirement after independently verified exact result.");}
    }
    private static async Task RelayAsync(NetworkStream a,NetworkStream b,CancellationToken token)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        var one=a.CopyToAsync(b,lifetime.Token);var two=b.CopyToAsync(a,lifetime.Token);
        await Task.WhenAny(one,two);lifetime.Cancel();
        var both=Task.WhenAll(one,two);
        try{await both;}
        catch
        {
            if(both.Exception is { } errors)
            {
                var causes=errors.Flatten().InnerExceptions;
                if(causes.Count>0 && causes.All(error=>error is IOException{InnerException:SocketException{SocketErrorCode:SocketError.ConnectionReset}}))
                    throw new MixedRelayResetException((IOException)causes[0]);
                throw errors.Flatten();
            }
            if(!lifetime.IsCancellationRequested)throw;
        }
    }
}
