using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    private const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance;

    internal static async Task RunAsync(string archivePath)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var token=deadline.Token;
        using var upstream=new MarkerUpstream();
        using var stopServer=CancellationTokenSource.CreateLinkedTokenSource(token);
        var server=upstream.ServeAsync(stopServer.Token);
        Exception? firstFailure=null;
        var resources=new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        };
        Application.Current.Resources.MergedDictionaries.Add(resources);
        var ownerDirectory=Directory.CreateTempSubdirectory("Lino-Managed-Owner-");
        MainWindow? owner=null, managed=null;
        bool managedClosed=false;
        var settings=new BrowserSettings { OnboardingComplete=true };
        var proxy=new SavedProxyProfile(Guid.NewGuid(),"Disposable managed Space upstream",$"http://{upstream.Listener.LocalEndpoint}");
        settings.SavedProxies.Add(proxy);
        using var ownerProfile=new BrowserProfile(":memory:",settings);
        // The real docked toolbar is visible only with an active tab. A blank
        // tab exercises chrome without adding a history entry or network request.
        var blank=new TabState { Url="about:blank" };
        var parentSpace=ownerProfile.Session.Spaces.Single();
        parentSpace.Tabs.Add(blank);
        parentSpace.SelectedTabId=blank.Id;
        try
        {
            owner=new MainWindow(ownerProfile);
            ((TabSurface)owner.FindName("Surface")).ConfigureProfileRoot(ownerDirectory.FullName);
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!owner.IsLoaded) throw new InvalidOperationException("The managed Space test owner did not load.");
            await CheckManagedMenuAsync(owner,expected:true,token);
            await CheckManagedChainChooserAsync(owner,expectedEnabled:true);
            // Exercise an enabled parent preference without starting a real
            // same-account pipe. The child must force-disable its independent copy.
            settings.AgentEnabled=true;
            settings.AgentWorkspaceId=parentSpace.Id;
            int originalTabCount=parentSpace.Tabs.Count;
            await RejectInvalidArchiveAsync(owner,proxy,token);
            upstream.RequireNoStartupTraffic();
            if (!owner.IsLoaded || !owner.IsVisible || !settings.AgentEnabled ||
                settings.AgentWorkspaceId!=parentSpace.Id || settings.SavedProxies.Single()!=proxy ||
                parentSpace.Tabs.Count!=originalTabCount || ownerProfile.Store.GetHistory(parentSpace.Id).Count!=0)
                throw new InvalidOperationException("The rejected startup changed the owner window, preferences, tabs or history.");
            Console.WriteLine("PASS invalid pinned archive closed the exact staged managed window without upstream or owner changes");
            await RejectUntrustedHttpsAsync(owner,ownerProfile,archivePath,token);
            await CheckAuthenticatedSocksWindowAsync(owner,ownerProfile,archivePath,token);
            await CheckHttpChainWindowsAsync(owner,ownerProfile,archivePath,token);
            managed=await owner.OpenManagedTemporarySpaceAsync(
                new ManagedTemporarySpaceDialog.Selection(proxy,archivePath),token)
                ?? throw new InvalidOperationException("The staged managed Temporary Space did not open.");
            managed.Closed+=(_,_)=>managedClosed=true;
            if (!managed.IsLoaded || !managed.IsPrivateWindow || ReadField<BrowserSettings>(managed,"settings").AgentEnabled ||
                managed.IsLocalAgentListening)
                throw new InvalidOperationException("The managed child must be a loaded private window with Agent disabled.");
            var exposed=(IEnumerable<MainWindow>)typeof(MainWindow)
                .GetMethod("PublicAgentWindows",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
            var publicWindows=exposed.ToArray();
            if (!publicWindows.Contains(owner) || publicWindows.Contains(managed))
                throw new InvalidOperationException("The same-account Agent window selector exposed a managed private Space.");
            upstream.RequireNoStartupTraffic();

            int front=managed.ManagedTemporaryPortForFixture
                ?? throw new InvalidOperationException("No reserved frontend for the managed window.");
            RequirePortHeld(front);
            var surface=(TabSurface)managed.FindName("Surface");
            var title=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPage(TabPageState page)
            {
                if(page.Url!=upstream.Address || page.IsLoading) return;
                if(page.Error is {Length:>0})
                    title.TrySetException(new InvalidOperationException("Managed first tab failed: "+page.Error));
                else if(page.Title==upstream.Title)
                    title.TrySetResult();
            }
            surface.PageChanged+=OnPage;
            try
            {
                upstream.AllowMarker();
                // Cross the real MainWindow tab path. Direct surface navigation
                // would not exercise the app's layout, profile and history wiring.
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(managed,[upstream.Address,null]);
                await title.Task.WaitAsync(token);
            }
            finally { surface.PageChanged-=OnPage; }
            var visible=((Grid)surface.Content).Children.OfType<WebView2>()
                .Single(view=>view.IsVisible && view.CoreWebView2?.Source==upstream.Address);
            if (visible.CoreWebView2?.Profile.IsInPrivateModeEnabled!=true || upstream.Markers!=1)
                throw new InvalidOperationException("The first user tab did not use its real private WebView/managed upstream.");
            await CheckManagedMenuAsync(managed,expected:false,token);
            var privateProfile=ReadField<BrowserProfile>(managed,"profile");
            var privateSpace=privateProfile.Session.Spaces.Single();
            if (privateProfile.Store.GetHistory(privateSpace.Id).Count!=0 ||
                ownerProfile.Store.GetHistory(parentSpace.Id).Count!=0 ||
                parentSpace.Tabs.Count!=originalTabCount || !settings.AgentEnabled ||
                settings.SavedProxies.Single()!=proxy)
                throw new InvalidOperationException("Managed history, tab state or settings leaked out of the temporary window.");

            managed.Close(); // The actual Closed handler denies the relay synchronously.
            upstream.ObserveAfterStop();
            Task retirement=managed.ManagedTemporaryRetirement;
            if(!retirement.IsCompleted) RequirePortHeld(front);
            await retirement.WaitAsync(token);
            await RequirePortClosedAsync(front,token);
            await upstream.FinishRetirementObservationAsync(server,token);
            Console.WriteLine("PASS managed MainWindow first tab used the private pinned proxy, leaked no history/Agent access, and retired its reserved front");
        }
        catch(Exception error) {firstFailure=error;throw;}
        finally
        {
            try
            {
                if(managed is not null)
                {
                    if(!managedClosed) managed.Close();
                    await managed.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
                }
            }
            catch(Exception) when(firstFailure is not null)
            {Console.Error.WriteLine("Managed-window cleanup also failed; see the original fixture error.");}
            finally
            {
                settings.AgentEnabled=false;
                try { owner?.Close(); }
                finally
                {
                    stopServer.Cancel();
                    try { await WebViewFrontendGateSmoke.DrainServerAsync(server,stopServer.Token); }
                    catch(Exception error) when(firstFailure is not null)
                    {Console.Error.WriteLine("Owned upstream also failed: "+error.Message);}
                    finally
                    {
                        Application.Current.Resources.MergedDictionaries.Remove(resources);
                        DeleteOwnerFixtureProfile(ownerDirectory);
                    }
                }
            }
        }
    }

    private static async Task RejectUntrustedHttpsAsync(MainWindow owner,BrowserProfile ownerProfile,
        string archivePath,CancellationToken token)
    {
        using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        upstream.Start();
        var certificates=ManagedConfigRouteSmoke.CreateFixtureHttpsCertificates();
        using var ca=certificates.Root;
        using var leaf=certificates.Leaf;
        var tls=SslStreamCertificateContext.Create(leaf,new X509Certificate2Collection{ca},offline:true);
        var profile=new SavedProxyProfile(Guid.NewGuid(),"Owned untrusted HTTPS proxy",$"https://{upstream.LocalEndpoint}");
        using var password=new SecureString();
        foreach(char value in Guid.NewGuid().ToString("N")) password.AppendChar(value);
        using var credentials=new ManagedUpstreamCredentials(profile,"fixture-"+Guid.NewGuid().ToString("N"),password);
        var settings=ownerProfile.Settings;
        settings.SavedProxies.Add(profile);
        var catalog=settings.SavedProxies.ToArray();
        var ownerSpace=ownerProfile.Session.Spaces.Single();
        var ownerTabs=ownerSpace.Tabs.Select(tab=>tab.Id).ToArray();
        var ownerPrefs=ownerSpace.Preferences.ToArray();
        var before=Application.Current.Windows.OfType<MainWindow>().ToHashSet();
        MainWindow? window=null;
        bool closed=false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? service=null;
        try
        {
            // Use the actual staged MainWindow entry, with production default
            // trust. This fixture never touches the child's certificate config.
            window=await owner.OpenManagedTemporarySpaceAsync(new(profile,archivePath,credentials),token)
                ?? throw new InvalidOperationException("The explicit HTTPS startup returned no managed window.");
            window.Closed+=(_,_)=>closed=true;
            try
            {
                credentials.RequireFor(profile);
                throw new InvalidOperationException("The startup HTTPS credential was reusable.");
            }
            catch(FormatException) { }
            if(upstream.Pending()) throw new InvalidOperationException("The HTTPS proxy was contacted before a user tab.");
            int front=window.ManagedTemporaryPortForFixture ?? throw new InvalidOperationException("No private managed front.");
            RequirePortHeld(front);

            var tlsRejected=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service=RejectAllAsync(tlsRejected,stop.Token);
            var surface=(TabSurface)window.FindName("Surface");
            var failedTab=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string address=$"https://lino-untrusted-{Guid.NewGuid():N}.invalid/first-tab";
            void OnPage(TabPageState page)
            {
                if(!page.IsLoading && page.Error is {Length:>0}) failedTab.TrySetResult();
            }
            surface.PageChanged+=OnPage;
            try
            {
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(window,[address,null]);
                var proof=Task.WhenAll(failedTab.Task,tlsRejected.Task);
                await (await Task.WhenAny(proof,service).WaitAsync(token));
                if(!proof.IsCompletedSuccessfully || ((UIElement)window.FindName("ErrorBox")).Visibility!=Visibility.Visible)
                    throw new InvalidOperationException("Untrusted HTTPS did not fail visibly before any marker or request succeeded.");
            }
            finally {surface.PageChanged-=OnPage;}

            window.Close();
            var retirement=window.ManagedTemporaryRetirement;
            if(!retirement.IsCompleted) RequirePortHeld(front);
            await retirement.WaitAsync(token);
            await RequirePortClosedAsync(front,token);
            if(!closed || !before.SetEquals(Application.Current.Windows.OfType<MainWindow>()) ||
                !owner.IsVisible || !settings.AgentEnabled || settings.AgentWorkspaceId!=ownerSpace.Id ||
                !settings.SavedProxies.SequenceEqual(catalog) || !ownerSpace.Tabs.Select(tab=>tab.Id).SequenceEqual(ownerTabs) ||
                !ownerSpace.Preferences.SequenceEqual(ownerPrefs) || ownerProfile.Store.GetHistory(ownerSpace.Id).Count!=0)
                throw new InvalidOperationException("Rejected HTTPS changed the owner, its catalog, tabs, routes or history.");
            Console.WriteLine("PASS managed MainWindow discarded one-shot credentials and visibly failed an untrusted HTTPS proxy before credential transmission");
        }
        finally
        {
            try
            {
                if(window is not null && !closed) window.Close();
                if(window is not null) await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally
            {
                stop.Cancel();
                try {if(service is not null) await WebViewFrontendGateSmoke.DrainServerAsync(service,stop.Token);}
                finally {settings.SavedProxies.Remove(profile);}
            }
        }

        async Task RejectAllAsync(TaskCompletionSource observed,CancellationToken cancellation)
        {
            for(int attempt=0;attempt<24;attempt++)
            {
                // Any plaintext first record or TLS success fails the fixture;
                // the handler accepts only a rejected TLS handshake in this case.
                await ManagedConfigRouteSmoke.ServeHttpsAuthFixtureAsync(upstream,tls,"","",false,cancellation);
                observed.TrySetResult();
            }
            throw new InvalidOperationException("Untrusted HTTPS proxy exceeded the fixture retry bound.");
        }
    }

    private static void DeleteOwnerFixtureProfile(DirectoryInfo folder)
    {
        string path=Path.TrimEndingDirectorySeparator(folder.FullName);
        string parent=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if(!string.Equals(Path.GetDirectoryName(path),parent,StringComparison.OrdinalIgnoreCase) ||
            !folder.Name.StartsWith("Lino-Managed-Owner-",StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected disposable owner profile path.");
        try
        {
            if(folder.Exists && (folder.Attributes&FileAttributes.ReparsePoint)==0) folder.Delete(recursive:true);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
    }

    private static async Task CheckManagedMenuAsync(MainWindow window,bool expected,CancellationToken token)
    {
        var more=((StackPanel)window.FindName("ToolbarActions")).Children.OfType<Button>().Single();
        if (!more.IsVisible || !more.IsEnabled) throw new InvalidOperationException("The real toolbar More action is unavailable.");
        ContextMenu? Menu()=>PresentationSource.CurrentSources.Cast<PresentationSource>()
            .Select(source=>source.RootVisual).OfType<Visual>().SelectMany(VisualTree)
            .OfType<ContextMenu>().SingleOrDefault(menu=>menu.IsOpen && ReferenceEquals(menu.PlacementTarget,more));
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ContextMenu? popup=null;
        try
        {
            for (int i=0; i<40 && (popup=Menu()) is null; i++) await Task.Delay(40,token);
            if (popup is null) throw new InvalidOperationException("The actual toolbar More popup did not appear.");
            string title=MainWindow.L("Managed Temporary Space (experimental)","托管临时空间（实验性）");
            if (popup.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,title))!=expected)
                throw new InvalidOperationException("Managed menu exposure did not match the normal/private window boundary.");
            Console.WriteLine($"PASS real toolbar More popup: experimental managed entry visible={expected}");
        }
        finally { if (popup is not null) popup.IsOpen=false; }

        static IEnumerable<DependencyObject> VisualTree(DependencyObject root)
        {
            yield return root;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach (var child in VisualTree(VisualTreeHelper.GetChild(root,i))) yield return child;
        }
    }


    private static async Task RejectInvalidArchiveAsync(MainWindow owner,SavedProxyProfile proxy,CancellationToken token)
    {
        string invalidPath=Path.Combine(Path.GetTempPath(),"Lino-invalid-archive-"+Guid.NewGuid().ToString("N")+".zip");
        bool ownFile=false;
        MainWindow? candidate=null;
        bool closed=false;
        var before=Application.Current.Windows.OfType<MainWindow>().ToHashSet();
        try
        {
            using(var file=File.Open(invalidPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                ownFile=true;
                file.Write("Owned synthetic fixture: this is not a release archive."u8);
            }
            var attempt=owner.OpenManagedTemporarySpaceAsync(new ManagedTemporarySpaceDialog.Selection(proxy,invalidPath),token);
            // The caller is on the same dispatcher: the staged window is shown
            // before the asynchronous verification can retire it on this thread.
            candidate=Application.Current.Windows.OfType<MainWindow>().Single(window=>!before.Contains(window));
            candidate.Closed+=(_,_)=>closed=true;
            try
            {
                _=await attempt;
                throw new InvalidOperationException("An invalid archive did not explicitly fail managed startup.");
            }
            catch(InvalidDataException) { }  // Pinned release rejected the owned fixture before launching.
            if (!closed || candidate.IsVisible || !candidate.ManagedTemporaryRetirement.IsCompletedSuccessfully ||
                !before.SetEquals(Application.Current.Windows.OfType<MainWindow>()))
                throw new InvalidOperationException("Failed managed startup did not retire the exact staged window.");
        }
        finally
        {
            try
            {
                if(candidate is not null && !closed)
                {
                    candidate.Close();
                    await candidate.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
                }
            }
            finally {if(ownFile) File.Delete(invalidPath);}
        }
    }

    private static T ReadField<T>(MainWindow window,string name)=>(T)typeof(MainWindow)
        .GetField(name,Hidden)!.GetValue(window)!;

    private static void RequirePortHeld(int port)
    {
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)
        { ExclusiveAddressUse=true };
        try { socket.Bind(new IPEndPoint(IPAddress.Loopback,port)); }
        catch(SocketException error) when(error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied) { return; }
        throw new InvalidOperationException("The browser's managed port was not reserved.");
    }

    private static async Task RequirePortClosedAsync(int port,CancellationToken token)
    {
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try { await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),token); }
        catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionRefused) { return; }
        throw new InvalidOperationException("Known browser retirement did not close the managed listener.");
    }

    private sealed class MarkerUpstream : IDisposable
    {
        private int _phase, _accepted, _markers, _emptyAfterStop, _resetAfterStop, _barrierPort;
        private readonly string _host, _path;
        internal TcpListener Listener { get; }=new(IPAddress.Loopback,0) { ExclusiveAddressUse=true };
        internal string Address=> $"http://{_host}{_path}";
        internal string Title { get; }=Guid.NewGuid().ToString("N");
        internal int Markers=>Volatile.Read(ref _markers);

        internal MarkerUpstream()
        {
            _host=$"lino-managed-{Title}.invalid";
            _path="/first-user-tab-"+Title;
            Listener.Start();
        }

        internal void RequireNoStartupTraffic()
        {
            if (Volatile.Read(ref _accepted)!=0 || Listener.Pending())
                throw new InvalidOperationException("The managed window reached upstream before opening a user tab.");
        }
        internal void AllowMarker()=>Volatile.Write(ref _phase,1);
        internal void ObserveAfterStop()=>Volatile.Write(ref _phase,2);

        internal async Task FinishRetirementObservationAsync(Task server,CancellationToken token)
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            using var barrier=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            barrier.ExclusiveAddressUse=true;
            barrier.Bind(new IPEndPoint(IPAddress.Loopback,0));
            // Only after exact retirement/Job exit: wake the accept loop behind
            // any queued sockets. This fixture-owned barrier sends no data.
            Volatile.Write(ref _barrierPort,((IPEndPoint)barrier.LocalEndPoint!).Port);
            await barrier.ConnectAsync(Listener.LocalEndpoint,budget.Token);
            await server.WaitAsync(budget.Token);
            if(Listener.Pending()) throw new InvalidOperationException("Unclassified upstream socket remained after the retirement barrier.");
            Console.WriteLine("Post-stop upstream sockets with no observed application bytes: " +
                $"EOF={Volatile.Read(ref _emptyAfterStop)}, reset={Volatile.Read(ref _resetAfterStop)}.");
        }

        public void Dispose()=>Listener.Dispose();

        internal async Task ServeAsync(CancellationToken token)
        {
            for(int i=0;i<24;i++)
            {
                using var peer=await Listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                Interlocked.Increment(ref _accepted);
                int phase=Volatile.Read(ref _phase);
                if(phase==0)
                    throw new InvalidOperationException("The owned upstream was contacted before a user tab.");
                if(phase==2)
                {
                    if(peer.Client.RemoteEndPoint is IPEndPoint source &&
                       source.Port==Volatile.Read(ref _barrierPort) && source.Address.Equals(IPAddress.Loopback))
                    {
                        if(LoopbackTcpOwner.TryGetPeerProcessId(peer.Client)!=Environment.ProcessId)
                            throw new InvalidOperationException("The zero-data retirement barrier had an unexpected owner.");
                        return;
                    }
                    using var lateBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
                    lateBudget.CancelAfter(TimeSpan.FromSeconds(2));
                    int observed;
                    try {observed=await peer.Client.ReceiveAsync(new byte[1].AsMemory(),SocketFlags.Peek,lateBudget.Token);}
                    catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                    {Interlocked.Increment(ref _resetAfterStop);continue;}
                    catch(OperationCanceledException error)
                    {throw new InvalidOperationException("Unclassified upstream socket stayed open after the managed window stopped.",error);}
                    if(observed!=0)
                        throw new InvalidOperationException("The stopped managed window's upstream received application bytes.");
                    Interlocked.Increment(ref _emptyAfterStop);
                    continue;
                }
                using var requestBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
                requestBudget.CancelAfter(TimeSpan.FromSeconds(3));
                var requestToken=requestBudget.Token;
                using var stream=peer.GetStream();
                try
                {
                    string header=await ReadArmedHeaderAsync(stream,requestToken);
                    if(Matches(header,"CONNECT "+_host+":80"))
                    {
                        // Terminate the exact synthetic name locally, never dial
                        // a target, resolve DNS or forward anything elsewhere.
                        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),requestToken);
                        header=await ReadArmedHeaderAsync(stream,requestToken);
                    }
                    else if(!Matches(header,"GET "+Address)) continue;
                    if(!Matches(header,"GET "+_path) && !Matches(header,"GET "+Address)) continue;
                    if(Interlocked.Increment(ref _markers)!=1)
                        throw new InvalidOperationException("Duplicate managed first-tab marker request.");
                    string body=$"<html><title>{Title}</title><link rel=\"icon\" href=\"data:,\"></html>";
                    var response=Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                    await stream.WriteAsync(response,requestToken);
                    if(await stream.ReadAsync(new byte[1].AsMemory(),requestToken)!=0)
                        throw new InvalidOperationException("The marker tunnel carried unexpected trailing application bytes.");
                }
                catch(IOException) { } // Closed partial request or non-marker runtime housekeeping.
                catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
            }
            throw new InvalidOperationException("The managed-window upstream exceeded its fixture connection budget.");
        }

        private async Task<string> ReadArmedHeaderAsync(Stream stream,CancellationToken token)
        {
            var buffer=new byte[4096];
            for(int length=1;length<=buffer.Length;length++)
            {
                if(await stream.ReadAsync(buffer.AsMemory(length-1,1),token)!=1) throw new EndOfStreamException();
                // Attribute even a partial request on a socket accepted
                // while armed, rather than relying only on header completion.
                RequireArmedRequest();
                if(length>=4 && buffer.AsSpan(length-4,4).SequenceEqual("\r\n\r\n"u8))
                    return Encoding.ASCII.GetString(buffer,0,length);
            }
            throw new IOException("The synthetic managed-window header exceeded its bound.");
        }

        private void RequireArmedRequest()
        {
            if(Volatile.Read(ref _phase)!=1)
                throw new InvalidOperationException("An already accepted upstream socket delivered a request after the managed window stopped.");
        }

        private static bool Matches(string header,string exactLine)=>
            header.StartsWith(exactLine+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
            header.StartsWith(exactLine+" HTTP/1.0\r\n",StringComparison.Ordinal);
    }
}
