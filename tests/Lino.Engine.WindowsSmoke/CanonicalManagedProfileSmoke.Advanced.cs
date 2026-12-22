using System.IO;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class CanonicalManagedProfileSmoke
{
    internal const string AdvancedSwitch="--canonical-managed-advanced";
    internal static int RunAdvanced(string archive)
    {
        try
        {
            if(!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("LINO_CANONICAL_ADVANCED_RUNNER")!="github-hosted" || Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" || Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
                "WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-advanced.yml@refs/heads/main")
                throw new InvalidOperationException("Canonical advanced proof requires its own disposable GitHub-hosted Windows job.");
            var app=new CanonicalAdvancedApp(ClaimEmptyCanonicalRoot(),archive){ShutdownMode=ShutdownMode.OnExplicitShutdown};
            return app.Run();
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    internal const string AdvancedReserveSwitch="--canonical-managed-advanced-reserve";
    internal static int RunAdvancedReserve()
    {
        if(!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("LINO_CANONICAL_ADVANCED_RUNNER")!="github-hosted" || Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!="WEP-56/Lino-Windows/.github/workflows/windows-canonical-managed-advanced.yml@refs/heads/main")
            throw new InvalidOperationException("Affirmative reservation proof requires the dedicated disposable hosted job.");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>
        {
            try {await VerifyAffirmativeReserveAsync(app);}
            catch(Exception error){Console.Error.WriteLine(error);app.Shutdown(1);}
        };
        return app.Run();
    }

    private static async Task VerifyAffirmativeReserveAsync(Application app,bool mixed=false)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=budget.Token;
        var directory=Directory.CreateTempSubdirectory("Lino-Advanced-Affirm-");
        string database=Path.Combine(directory.FullName,"browser.db");
        using var ordinarySocket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
        ordinarySocket.Bind(new IPEndPoint(IPAddress.Loopback,0));
        using var advancedSocket=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};advancedSocket.Start();
        var ordinary=new SavedProxyProfile(Guid.NewGuid(),"Owned ordinary recovery",$"http://{ordinarySocket.LocalEndPoint}");
        SavedManagedProxyNode node;
        using(var secret=new SecureString())
        {
            foreach(char c in Guid.NewGuid().ToString("D"))secret.AppendChar(c);
            using var route=new ManagedProtocolRoute(ManagedProtocol.Vless,$"{advancedSocket.LocalEndpoint}","127.0.0.1",null,secret,null);
            node=route.ProtectForReuse("Owned affirmative protected node",Guid.NewGuid());
        }
        SavedHttpAdvancedChain? mixedPair=mixed?new(Guid.NewGuid(),"Owned affirmative mixed pair",ordinary.Id,node.Id):null;
        Guid id,tabId;
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;settings.SavedProxies=[ordinary];seed.SaveSettings(settings);
            var session=seed.LoadSession();var space=session.Spaces.Single();id=space.Id;
            var tab=new TabState{Url="about:blank",Title="Owned prior tab"};space.Tabs.Add(tab);space.SelectedTabId=tabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=ordinary.Id.ToString("D");seed.SaveSession(session);
            seed.SaveManagedProxyNodes(seed.LoadManagedProxyNodes(),[node]);
            if(mixedPair is not null)seed.SaveHttpAdvancedChains(seed.LoadHttpAdvancedChains(),[mixedPair]);
        }
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        app.Resources.MergedDictionaries.Add(resources);
        var profile=new BrowserProfile(database);var window=new MainWindow(profile);
        bool sentYes=false;
        app.Exit+=(_,exit)=>
        {
            try
            {
                profile.Dispose();
                using var check=new BrowserStore(database);
                var durable=check.LoadSession();var settings=check.LoadSettings();var space=durable.Spaces.Single();
                var plan=check.ReadManagedStartupRoutePlan(durable,settings,id,allowAdvanced:!mixed,allowMixed:mixed);
                if(!sentYes || exit.ApplicationExitCode!=0 || space.Id!=id || space.SelectedTabId!=tabId ||
                    space.Preferences[SavedProxyProfiles.Preference]!=ordinary.Id.ToString("D") ||
                    plan?.AdvancedNode!=node || plan.MixedChain!=mixedPair ||
                    check.ReadManagedStartupRoutePlan(durable,settings,id,allowChain:true,allowAdvanced:mixed)!=null || advancedSocket.Pending())
                    throw new InvalidOperationException("Affirmative native reserve or exit did not commit only the frozen intent.");
                Console.WriteLine($"PASS actual More menu default-No and explicit Yes saved exact protected {(mixed?"V5":"V4")} reservation, preserved ordinary binding/tab, exited without starting proxy.");
            }
            catch(Exception error){Console.Error.WriteLine(error);exit.ApplicationExitCode=1;}
        };
        window.Show();var surface=(TabSurface)window.FindName("Surface");
        bool Ready()=>surface.HasReadyDocument(id.ToString(),tabId.ToString(),"about:blank") && !profile.HasPendingNativeSpaceWork(id) && !surface.HasPendingNativeWork(id.ToString());
        nint hwnd=new WindowInteropHelper(window).Handle;
        for(int attempt=1;attempt<=3;attempt++)
        {
            await Until(Ready);
            var more=((StackPanel)window.FindName("ToolbarActions")).Children.OfType<Button>().Single();
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));ContextMenu? popup=null;
            await Until(()=>(popup=PresentationSource.CurrentSources.Cast<PresentationSource>().Select(source=>source.RootVisual).OfType<Visual>()
                .SelectMany(Tree).OfType<ContextMenu>().SingleOrDefault(item=>item.IsOpen && ReferenceEquals(item.PlacementTarget,more))) is not null);
            string menuLabel=mixed?MainWindow.L("Reserve a saved HTTP/VLESS pair","预留已保存 HTTP/VLESS 双跳链"):MainWindow.L("Reserve a saved advanced proxy","预留已保存高级代理");
            var submenus=NativeMenuTree.Items(popup!).Where(item=>Equals(item.Header,menuLabel)).Take(2).ToArray();
            var choices=submenus.Length==1?submenus[0].Items.OfType<MenuItem>().Where(item=>item.Header?.ToString()?.Contains(mixedPair?.Name??node.Name,StringComparison.Ordinal)==true).Take(2).ToArray():Array.Empty<MenuItem>();
            if(submenus.Length>1||choices.Length>1)throw new InvalidOperationException("Ambiguous affirmative reserve menu target.");
            if(submenus.Length==0||choices.Length==0)
            {
                if(ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences) || !window.IsVisible || window.HasManagedPersistentLatch || window.ManagedTemporaryPortForFixture is not null || advancedSocket.Pending())
                    throw new InvalidOperationException("No visible reserve choice but state or network changed.");
                const BindingFlags privateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
                var eligibility=(System.Collections.IEnumerable)typeof(MainWindow).GetMethod(mixed?"ReservableMixedChains":"ReservableAdvancedNodes",privateInstance)!.Invoke(window,[true])!;
                int eligibleNow=eligibility.Cast<object>().Count();
                string headers=string.Join(" | ",NativeMenuTree.Items(popup).Select(item=>item.Header?.ToString()));
                Console.WriteLine($"Affirmative actual More attempt {attempt}: expected '{menuLabel}', ready={Ready()}, eligible now={eligibleNow}, named pairs={profile.Store.LoadHttpAdvancedChains().Chains.Count}, actual reachable menu headers={headers}. No consent or marker. Reopening.");
                popup.IsOpen=false;await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await Task.Delay(150,token);continue;
            }
            var choice=choices[0];
            NativeMenuTree.Reveal(popup!,choice);
            var invocation=window.Dispatcher.InvokeAsync(()=>choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
            try
            {
                nint dialog=0;await Until(()=>(dialog=OwnReserveDialog(hwnd))!=0 || invocation.Task.IsCompleted);
                if(dialog==0)
                {
                    await invocation.Task;
                    // A transient native task can make the product refuse the
                    // confirmation between menu open and click. Reopen the
                    // actual menu after settling; no Yes or write occurred.
                    if(ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences) || advancedSocket.Pending() || !window.IsVisible || window.HasManagedPersistentLatch || window.ManagedTemporaryPortForFixture is not null)
                        throw new InvalidOperationException("An unconfirmed reserve action mutated state or started a route.");
                    Console.WriteLine($"Affirmative menu attempt {attempt} returned without modal; ordinary ready={Ready()}. Rechecking the actual menu.");
                    popup.IsOpen=false;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    continue;
                }
                string body=string.Join("\n",StaticReserveTexts(dialog));
                if((ReserveSendMessage(dialog,0x400,0,0).ToInt64()&0xffff)!=7 || !body.Contains(node.Name,StringComparison.Ordinal) ||
                    (mixed && (!body.Contains(mixedPair!.Name,StringComparison.Ordinal)||body.IndexOf(ordinary.Endpoint,StringComparison.Ordinal)<0||body.IndexOf(ordinary.Endpoint,StringComparison.Ordinal)>=body.IndexOf(node.Name,StringComparison.Ordinal))) ||
                    ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences) || advancedSocket.Pending())
                    throw new InvalidOperationException("Before Yes reserve dialog did not default to No or mutated state.");
                sentYes=true;
                if(!ReservePostMessage(dialog,0x111,6,0))throw new InvalidOperationException("Could not affirm this owned fixture dialog.");
                // Actual product Shutdown dispatches App.Exit and terminates
                // this fresh hosted process. No retries after Yes.
                await Task.Delay(TimeSpan.FromSeconds(10),token);
                throw new InvalidOperationException("Affirmative reservation did not exit.");
            }
            finally
            {
                if(!sentYes && OwnReserveDialog(hwnd) is var owned && owned!=0)ReservePostMessage(owned,0x111,7,0);
                if(invocation.Status==DispatcherOperationStatus.Pending)invocation.Abort();
            }
        }
        throw new InvalidOperationException("Actual advanced More-menu action never presented its confirmation.");
        async Task Until(Func<bool> condition)
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(15));
            while(!condition())await Task.Delay(40,limit.Token);
        }
        static IEnumerable<DependencyObject> Tree(DependencyObject visual)
        {
            yield return visual;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++)
                foreach(var child in Tree(VisualTreeHelper.GetChild(visual,i)))yield return child;
        }
    }

    private sealed class CanonicalAdvancedApp(string root,string archive):App
    {
        protected override async void OnStartup(StartupEventArgs args)
        {
            int result=0;
            try {await ManagedAdvancedProtocolSmoke.CheckAsync(archive,ManagedProtocol.Vless,(peer,token)=>VerifyAdvancedAsync(this,root,archive,peer,token));}
            catch(Exception error){Console.Error.WriteLine(error);result=1;}
            finally {Shutdown(result);}
        }
    }

    private static async Task VerifyAdvancedAsync(App app,string root,string archive,ManagedAdvancedProtocolSmoke.CanonicalPeer peer,CancellationToken token)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        bool enabled=typeof(MainWindow).GetField("ManagedPersistentAdvancedEnabled",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) is true;
        using var origin=new Fixture();
        using var recoveryListener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        recoveryListener.Start();
        var recovery=new SavedProxyProfile(Guid.NewGuid(),"Owned explicit recovery",$"http://{recoveryListener.LocalEndpoint}");
        string seedAddress=origin.Url+"probe?advanced-seed",seedMarker="canonical-advanced-"+Guid.NewGuid().ToString("N");
        var good=Node(peer.Secret,"Owned VLESS positive");var bad=Node(peer.Wrong,"Owned VLESS wrong secret");
        string database=Path.Combine(root,"browser.db");
        Guid id,negativeId,tabId,negativeTabId;
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;settings.SavedProxies=[recovery];seed.SaveSettings(settings);
            var session=seed.LoadSession();var original=session.Spaces.Single();id=original.Id;
            var initial=new TabState{Url="about:blank",Title="Owned original"};original.Tabs.Add(initial);original.SelectedTabId=tabId=initial.Id;
            var negative=new SpaceState{Name="Owned negative"};negativeId=negative.Id;
            var negativeTab=new TabState{Url="about:blank",Title="Owned negative tab"};negative.Tabs.Add(negativeTab);negative.SelectedTabId=negativeTabId=negativeTab.Id;
            session.Spaces.Add(negative);seed.SaveSession(session);seed.RecordVisit(id,seedAddress,"Owned pre-existing history");
            var nodes=seed.SaveManagedProxyNodes(seed.LoadManagedProxyNodes(),[good,bad]);
            seed.ReserveManagedAdvancedOnRestart(session,settings,id,nodes,good);
            session=seed.LoadSession();seed.ReserveManagedAdvancedOnRestart(session,settings,negativeId,nodes,bad);
        }
        string udf=Path.Combine(root,"WebView2",id.ToString("N")),negativeUdf=Path.Combine(root,"WebView2",negativeId.ToString("N"));
        foreach(string folder in new[]{udf,negativeUdf})
        {
            await using var before=new ExclusivePersistentSpaceSmoke.View();
            await before.OpenAsync(folder,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(before.Core,folder)) throw new InvalidOperationException("Wrong original profile.");
            await ExclusivePersistentSpaceSmoke.SeedAsync(before.Core,seedMarker,token);
        }
        var profile=app.Profile;
        if(!profile.IsSpaceRendererBlocked(id) || !profile.IsSpaceRendererBlocked(negativeId) ||
            profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id,allowChain:true)!=null ||
            profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id,allowAdvanced:true)?.AdvancedNode!=good)
            throw new InvalidOperationException("Default V2/V3 admission was not blocked or V4 binding changed.");
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        app.Resources.MergedDictionaries.Add(resources);
        try
        {
            // Modify/delete the durable source without modifying the frozen intent.
            var catalog=profile.Store.LoadManagedProxyNodes();
            var modified=profile.Store.SaveManagedProxyNodes(catalog,[good with {Name="Changed identity"},bad]);
            if(profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id,allowAdvanced:true)!=null)
                throw new InvalidOperationException("Modified frozen node was admitted.");
            var deleted=profile.Store.SaveManagedProxyNodes(modified,[bad]);
            if(profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,id,allowAdvanced:true)!=null)
                throw new InvalidOperationException("Deleted frozen node was admitted.");
            profile.Store.SaveManagedProxyNodes(deleted,[good,bad]);
            await StartCase(id,tabId,udf,false);
            // No live ordinary renderer was allowed for either reserved target.
            profile.Session.SelectedSpaceId=negativeId;profile.Flush();
            await StartCase(negativeId,negativeTabId,negativeUdf,true);
            if(!profile.Store.GetHistory(id).Any(row=>row.Url==seedAddress) ||
                !profile.Store.LoadSession().Spaces.Single(s=>s.Id==id).Tabs.Any(t=>t.Id==tabId))
                throw new InvalidOperationException("Canonical Space history or original logical tab lost.");
        }
        finally {app.Resources.MergedDictionaries.Remove(resources);}
        await using(var after=new ExclusivePersistentSpaceSmoke.View())
        {
            await after.OpenAsync(udf,seedAddress,token);
            await ExclusivePersistentSpaceSmoke.CheckAsync(after.Core,seedMarker,seedAddress,token);
            if(!ManagedWebViewProfileTarget.MatchesOrdinaryProfile(after.Core,udf)) throw new InvalidOperationException("Post-retirement UDF changed.");
        }
        var durable=profile.Store.LoadSession();var old=durable.Spaces.Single(s=>s.Id==id);
        profile.Store.DisableManagedSpaceOnRestart(durable,profile.Store.LoadSettings(),id,old.Preferences[ManagedSpaceIntent.Preference],recovery);
        var recovered=profile.Store.LoadSession().Spaces.Single(s=>s.Id==id);
        if(ManagedSpaceIntent.ReservesOrdinaryRenderer(recovered.Preferences) || recovered.Preferences[SavedProxyProfiles.Preference]!=recovery.Id.ToString("D") || recoveryListener.Pending())
            throw new InvalidOperationException("Recovery did not explicitly restore the chosen ordinary route without network.");
        Console.WriteLine("PASS canonical V4 saved VLESS positive and wrong auth, exact Default UDF/storage/history, deleted/modified held, explicit recovery after retirement.");
        await CheckAdvancedReserveNoAsync(root,good,enabled,token);

        SavedManagedProxyNode Node(string credential,string label)
        {
            using var secure=new SecureString();foreach(char c in credential) secure.AppendChar(c);
            using var protocol=new ManagedProtocolRoute(ManagedProtocol.Vless,$"127.0.0.1:{peer.Port}","127.0.0.1",null,secure,peer.Ca);
            return protocol.ProtectForReuse(label,Guid.NewGuid());
        }

        async Task StartCase(Guid spaceId,Guid originalTab,string folder,bool reject)
        {
            var window=new MainWindow(profile);var surface=(TabSurface)window.FindName("Surface");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task? markerTask=null;Task<TcpClient>? unexpected=null;
            try
            {
                window.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var pick=(Button)window.FindName("PickHeldManagedArchive");var start=(Button)window.FindName("StartHeldManagedButton");
                if(surface.IsVisible || pick.IsEnabled!=enabled || start.IsEnabled || profile.HasRequestedSpaceEnvironment(spaceId) || peer.Origin.Pending() || recoveryListener.Pending())
                    throw new InvalidOperationException("Held canonical V4 advertised or started an unexpected renderer/route.");
                bool started=await window.StartHeldManagedSpaceAsync(spaceId,archive,token);
                if(!enabled)
                {
                    if(started || window.HasManagedPersistentLatch)throw new InvalidOperationException("Disabled V4 product gate opened.");
                    var bridge=typeof(MainWindow).GetMethod("StartHeldManagedSpaceCoreAsync",hidden)!;
                    started=await (Task<bool>)bridge.Invoke(window,[spaceId,archive,token,null,null,false,true,false])!;
                }
                if(!started)throw new InvalidOperationException("Canonical protected V4 failed to start.");
                var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2!;
                if(!window.HasManagedPersistentLatch || !window.ExcludesPublicIntegrations || !ManagedWebViewProfileTarget.MatchesOrdinaryProfile(core,folder) ||
                    profile.HasRequestedSpaceEnvironment(spaceId) || peer.Origin.Pending() || recoveryListener.Pending()) throw new InvalidOperationException("Canonical managed ownership failed.");
                await ExclusivePersistentSpaceSmoke.CheckCookieAsync(core,seedMarker,seedAddress,token);
                string address=reject?$"https://{peer.Host}/wrong-auth":$"http://{peer.Host}{peer.Path}";
                if(reject)unexpected=peer.Origin.AcceptTcpClientAsync(stop.Token).AsTask();
                else markerTask=ManagedAdvancedProtocolSmoke.ServeMarkerAsync(peer.Origin,peer.Host,peer.Path,peer.Title,stop.Token);
                var observed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(TabPageState page)
                {
                    if(page.SpaceId!=spaceId.ToString() || page.TabId==originalTab.ToString() || page.IsLoading)return;
                    if(page.Title==peer.Title && page.Url==address) observed.TrySetResult(true);
                    else if(page.Error is {Length:>0}) observed.TrySetResult(false);
                }
                surface.PageChanged+=Observe;
                try
                {
                    typeof(MainWindow).GetMethod("OpenUrl",hidden)!.Invoke(window,[address,null]);
                    if(markerTask is not null)
                    {
                        var first=await Task.WhenAny(observed.Task,markerTask).WaitAsync(token);
                        if(first==markerTask)await markerTask;
                    }
                    if(await observed.Task.WaitAsync(token)==reject)throw new InvalidOperationException("Wrong canonical protocol outcome.");
                    if(markerTask is not null) await markerTask.WaitAsync(token);
                    if(unexpected?.IsCompleted==true || recoveryListener.Pending())throw new InvalidOperationException("Refused route reached a different origin.");
                }
                finally {surface.PageChanged-=Observe;}
                var original=profile.Session.Spaces.Single(s=>s.Id==spaceId).Tabs.Single(t=>t.Id==originalTab);
                typeof(MainWindow).GetMethod("SelectTab",hidden)!.Invoke(window,[original]);
            }
            finally
            {
                try {window.Close();await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));}
                finally
                {
                    stop.Cancel();
                    if(markerTask is not null)try {await markerTask;}catch(OperationCanceledException) when(stop.IsCancellationRequested){}
                    if(unexpected is not null)try {using var accepted=await unexpected;throw new InvalidOperationException("Wrong credentials reached owned origin.");}
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){}
                }
            }
        }
    }

    private static async Task CheckAdvancedReserveNoAsync(string root,SavedManagedProxyNode node,bool enabled,CancellationToken token)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        string database=Path.Combine(root,"ordinary-advanced-menu-fixture.db");Guid id,tabId;
        using var unreachable=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
        unreachable.Bind(new IPEndPoint(IPAddress.Loopback,0));
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;
            var ordinary=new SavedProxyProfile(Guid.NewGuid(),"Owned ordinary fixture",$"http://{unreachable.LocalEndPoint}");settings.SavedProxies=[ordinary];seed.SaveSettings(settings);
            var session=seed.LoadSession();var space=session.Spaces.Single();id=space.Id;
            var tab=new TabState{Url="about:blank",Title="Owned original"};space.Tabs.Add(tab);space.SelectedTabId=tabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=ordinary.Id.ToString("D");seed.SaveSession(session);seed.SaveManagedProxyNodes(seed.LoadManagedProxyNodes(),[node]);
        }
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        Application.Current.Resources.MergedDictionaries.Add(resources);
        using var profile=new BrowserProfile(database);var window=new MainWindow(profile);
        try
        {
            window.Show();var surface=(TabSurface)window.FindName("Surface");
            bool Ready()=>surface.HasReadyDocument(id.ToString(),tabId.ToString(),"about:blank") && !profile.HasPendingNativeSpaceWork(id) && !surface.HasPendingNativeWork(id.ToString());
            bool Unchanged()=>window.IsVisible&&!window.HasManagedPersistentLatch&&window.ManagedTemporaryPortForFixture is null&&!profile.IsManagedSpaceReserved(id)&&
                !ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences);
            nint hwnd=new WindowInteropHelper(window).Handle;bool proved=false;
            for(int attempt=1;attempt<=3&&!proved;attempt++)
            {
                await Until(Ready);ContextMenu? popup=null;Action invokeChoice;
                if(enabled)
                {
                    var more=((StackPanel)window.FindName("ToolbarActions")).Children.OfType<Button>().Single();
                    more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>(popup=PresentationSource.CurrentSources.Cast<PresentationSource>()
                        .Select(source=>source.RootVisual).OfType<Visual>().SelectMany(VisualTree).OfType<ContextMenu>()
                        .SingleOrDefault(item=>item.IsOpen && ReferenceEquals(item.PlacementTarget,more))) is not null);
                    string menuLabel=MainWindow.L("Reserve a saved advanced proxy","预留已保存高级代理");
                    var submenus=NativeMenuTree.Items(popup!).Where(item=>Equals(item.Header,menuLabel)).Take(2).ToArray();
                    var choices=submenus.Length==1?submenus[0].Items.OfType<MenuItem>()
                        .Where(candidate=>candidate.Header?.ToString()?.Contains(node.Name,StringComparison.Ordinal)==true).Take(2).ToArray()
                        :Array.Empty<MenuItem>();
                    if(submenus.Length>1||choices.Length>1)
                        throw new InvalidOperationException("Ambiguous advanced decline reserve menu target.");
                    if(submenus.Length==0||choices.Length==0)
                    {
                        // A native performance/setup operation can begin after
                        // Ready() and before the actual More menu is built.
                        // Match the affirmative fixture: no consent occurred;
                        // retry the actual menu only if the ordinary state is
                        // still unchanged. Never invoke an absent menu choice.
                        if(!Unchanged())
                            throw new InvalidOperationException("No visible advanced reserve choice but ordinary state changed.");
                        var eligibility=(System.Collections.IEnumerable)typeof(MainWindow).GetMethod("ReservableAdvancedNodes",hidden)!
                            .Invoke(window,[true])!;
                        int eligibleNow=eligibility.Cast<object>().Count();
                        string headers=string.Join(" | ",NativeMenuTree.Items(popup).Select(item=>item.Header?.ToString()));
                        Console.WriteLine($"Advanced decline actual More attempt {attempt}: expected '{menuLabel}', ready={Ready()}, eligible now={eligibleNow}, actual reachable menu headers={headers}. No consent or marker. Reopening.");
                        popup.IsOpen=false;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        await Task.Delay(150,token);
                        continue;
                    }
                    var item=choices[0];
                    NativeMenuTree.Reveal(popup!,item);
                    invokeChoice=()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                else
                {
                    var selection=(System.Collections.IEnumerable)typeof(MainWindow).GetMethod("ReservableAdvancedNodes",hidden)!.Invoke(window,[true])!;
                    object choice=selection.Cast<object>().Single();
                    var action=typeof(MainWindow).GetMethod("ReserveCurrentManagedAdvanced",hidden)!;invokeChoice=()=>action.Invoke(window,[choice,true]);
                }
                var invocation=window.Dispatcher.InvokeAsync(invokeChoice);
                try
                {
                    nint dialog=0;await Until(()=>(dialog=OwnReserveDialog(hwnd))!=0||invocation.Task.IsCompleted);
                    if(dialog==0)
                    {
                        await invocation.Task;if(!Unchanged())throw new InvalidOperationException("Unconfirmed advanced menu changed state.");
                        if(popup is not null)popup.IsOpen=false;
                        Console.WriteLine($"Advanced decline attempt {attempt}: no modal, unchanged state; retry actual menu after readiness.");
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);continue;
                    }
                    string body=string.Join("\n",StaticReserveTexts(dialog));
                    if(!body.Contains(node.Name,StringComparison.Ordinal) || !body.Contains(node.Protocol,StringComparison.Ordinal) ||
                        (ReserveSendMessage(dialog,0x400,0,0).ToInt64()&0xffff)!=7)throw new InvalidOperationException("Advanced reserve choice did not default to No or identify correct route.");
                    proved=true;
                }
                finally
                {
                    if(OwnReserveDialog(hwnd) is var owned && owned!=0)ReservePostMessage(owned,0x111,7,0);
                    if(invocation.Status==DispatcherOperationStatus.Pending)invocation.Abort();
                }
                await invocation.Task.WaitAsync(token);if(popup is not null)popup.IsOpen=false;
            }
            if(!proved||!Unchanged())throw new InvalidOperationException("Declining advanced reserve changed the ordinary Space or never showed confirmation.");
            Console.WriteLine("PASS actual advanced reserve confirmation defaults No and cancelling writes no durable or live intent.");
        }
        finally {window.Close();Application.Current.Resources.MergedDictionaries.Remove(resources);}
        static IEnumerable<DependencyObject> VisualTree(DependencyObject rootNode)
        {
            yield return rootNode;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(rootNode);i++)
                foreach(var child in VisualTree(VisualTreeHelper.GetChild(rootNode,i)))yield return child;
        }
        async Task Until(Func<bool> condition)
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);budget.CancelAfter(TimeSpan.FromSeconds(15));
            while(!condition())await Task.Delay(40,budget.Token);
        }
    }
}
