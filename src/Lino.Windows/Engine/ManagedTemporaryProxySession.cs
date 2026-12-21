using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using Lino.Core.Privacy;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Engine;

/// <summary>One explicitly selected managed proxy scope. No ordinary renderer fallback.</summary>
internal sealed class ManagedTemporaryProxySession : IAsyncDisposable
{
    private readonly WebView2 anchor;
    private readonly ManagedWebViewProfileTarget target;
    private string Folder=>target.Folder;
    private readonly Process process;
    private readonly ManagedWebViewRetirement lifetime;
    private readonly OwnedLoopbackRelay relay;
    private readonly HashSet<WebView2> tabs=new(),verifiedTabs=new();
    private int transportEnabled;
    private CoreWebView2Environment? environment;
    private ManagedWebViewStartupProbe? startup;
    private uint browserId;
    private bool ready;
    private Task? disposal;

    private ManagedTemporaryProxySession(WebView2 anchor,ManagedWebViewProfileTarget target,PinnedSingBoxChild child,int port,
        Action<int,Func<int?>,CancellationToken>? observeDeniedFixture)
    {
        this.anchor=anchor;
        this.target=target;
        process=child.Process;
        relay=new OwnedLoopbackRelay(process,port,
            pid=>Volatile.Read(ref transportEnabled)==1 && !lifetime!.IsStopping && Volatile.Read(ref startup)?.Allows(pid)==true,
            async (pid,recheck,inspection)=>{
                await anchor.Dispatcher.InvokeAsync(()=>{
                    if(inspection.IsCancellationRequested || lifetime!.IsStopping) return;
                    startup?.ObserveDeniedPeer(pid,recheck,inspection);
                    observeDeniedFixture?.Invoke(pid,recheck,inspection);
                },System.Windows.Threading.DispatcherPriority.Normal,inspection).Task.ConfigureAwait(false);
            },backendTlsOptions:child.CreateBackendTlsOptions);
        lifetime=new ManagedWebViewRetirement(anchor.Dispatcher,relay,child);
    }

    internal static string FreshTemporaryFolder()=>ManagedWebViewProfileTarget.FreshTemporaryFolder();

    // Takes ownership of the anchor on entry on its owning Dispatcher.
    // Optional callbacks exist solely for native fixture assertions. They receive
    // no transferable grant, payload or browser/controller replacement API.
    internal static Task<ManagedTemporaryProxySession> StartAsync(WebView2 anchor,string freshFolder,
        string archivePath,SavedProxyProfile selected,CancellationToken caller,
        Action? assertNoUpstreamFixture=null,Action<int,Func<int?>,CancellationToken>? observeDeniedFixture=null,
        Func<Socket,CancellationToken,Task>? assertBackendRejectsPlainFixture=null,
        ManagedUpstreamCredentials? credentials=null,SavedProxyProfile? secondHop=null,ManagedProtocolRoute? protocol=null) =>
        StartOwnedAsync(anchor,()=>(ManagedWebViewProfileTarget.Temporary(freshFolder),new ManagedStartupRoute(selected,secondHop)),
            archivePath,caller,assertNoUpstreamFixture,observeDeniedFixture,assertBackendRejectsPlainFixture,credentials,protocol);

    // A caller can allow V3, but cannot inject hops, credentials, a path for
    // the profile, or a fixture hook. All product callers still allow only V2.
    internal static Task<ManagedTemporaryProxySession> StartReservedPersistentAsync(WebView2 anchor,Guid spaceId,
        string archivePath,CancellationToken caller,bool allowChain=false,bool allowAdvanced=false,bool allowMixed=false) =>
        StartOwnedAsync(anchor,()=>ManagedWebViewProfileTarget.ReservePersistentPlan(spaceId,allowChain,allowAdvanced,allowMixed),
            archivePath,caller,null,null,null,null);

    internal static Task<ManagedTemporaryProxySession> StartPersistentFixtureAsync(WebView2 anchor,ManagedWebViewProfileTarget target,
        string archivePath,SavedProxyProfile selected,CancellationToken caller,Action assertNoUpstreamFixture) =>
        StartOwnedAsync(anchor,()=>{
            var endpoint=new Uri(ProxyEndpoint.Normalize(selected.Endpoint));
            if (!target.IsPersistentFixture || endpoint.Scheme!=Uri.UriSchemeHttp || endpoint.Host!="127.0.0.1")
                throw new InvalidOperationException("The normal managed fixture is limited to its synthetic profile and IPv4 loopback HTTP upstream.");
            return (target,new ManagedStartupRoute(selected));
        },archivePath,caller,assertNoUpstreamFixture,null,null,null);

    private static async Task<ManagedTemporaryProxySession> StartOwnedAsync(WebView2 anchor,
        Func<(ManagedWebViewProfileTarget Target,ManagedStartupRoute Route)> launchSpec,string archivePath,CancellationToken caller,
        Action? assertNoUpstreamFixture,Action<int,Func<int?>,CancellationToken>? observeDeniedFixture,
        Func<Socket,CancellationToken,Task>? assertBackendRejectsPlainFixture,
        ManagedUpstreamCredentials? credentials,ManagedProtocolRoute? protocol=null)
    {
        anchor.Dispatcher.VerifyAccess();
        PinnedSingBoxChild? child=null;
        ManagedWebViewProfileTarget? target=null;
        ManagedTemporaryProxySession? session=null;
        bool anchorAdopted=false;
        ManagedProtocolRoute? ownedProtocol=null;
        try
        {
            if(!anchor.IsLoaded || PresentationSource.FromVisual(anchor) is null || anchor.CoreWebView2 is not null ||
                anchor.Source is not null)
                throw new InvalidOperationException("A fresh realized, blank WebView2 anchor is required.");
            var launch=launchSpec();
            target=launch.Target;
            target.RequireStartPath();
            var selected=launch.Route.First;var secondHop=launch.Route.Second;
            bool mixed=launch.Route.MixedChain is not null;
            if(launch.Route.AdvancedNode is { } node)
            {
                if(protocol is not null || credentials is not null || (mixed?secondHop is null:secondHop is not null) || !target.HasReservedPersistentLease)
                    throw new InvalidOperationException("Advanced persistent launch requires its exact owned reservation.");
                ownedProtocol=ManagedProtocolRoute.OpenSaved(node);protocol=ownedProtocol;
                if(protocol.SavedNodeOrigin!=node)throw new InvalidOperationException("Protected route identity changed.");
                if(mixed)
                {
                    if(secondHop!=new SavedProxyProfile(node.Id,node.Name,node.Endpoint))throw new InvalidOperationException("Mixed exit changed.");
                    secondHop=protocol.Profile;
                }
                else selected=protocol.Profile;
            }
            else if(mixed)throw new InvalidOperationException("Mixed reservation lost its protected exit.");
            var profile=SavedProxyProfiles.Create(selected.Name,selected.Endpoint,[],selected.Id);
            protocol?.RequireFor(mixed?secondHop!:profile);
            if(protocol is not null && (credentials is not null || secondHop is not null && !mixed))
                throw new FormatException("Advanced chain selection requires its exact persistent reservation.");
            if(secondHop is not null)
            {
                if(credentials is not null)throw new FormatException("Two-hop launch does not accept separate upstream credentials.");
                secondHop=SavedProxyProfiles.Create(secondHop.Name,secondHop.Endpoint,[],secondHop.Id);
                if(mixed)ManagedSingBoxConfig.ValidateHttpAdvancedChain(profile,secondHop,protocol!);
                else ManagedSingBoxConfig.RequireHttpChain(profile,secondHop);
            }
            WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
            int port;
            // The reservation is not a trust check: verify the child at
            // readiness and on each connection before forwarding anything.
            using(var reserve=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                reserve.ExclusiveAddressUse=true;
                reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));
                port=((IPEndPoint)reserve.LocalEndPoint!).Port;
            }
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(caller);
            deadline.CancelAfter(TimeSpan.FromSeconds(35));
            var token=deadline.Token;
            child=await Task.Run(()=>PinnedSingBoxChild.StartAsync(archivePath,profile,port,token,credentials,secondHop,protocol),token);
            await WaitForOwnedIngressAsync(child,port,token);
            if(assertBackendRejectsPlainFixture is not null)
            {
                using var rejected=await OwnedLoopbackConnection.ConnectAsync(child.Process,port,token);
                await assertBackendRejectsPlainFixture(rejected,token);
            }
            token.ThrowIfCancellationRequested();
            session=new ManagedTemporaryProxySession(anchor,target,child,port,observeDeniedFixture);
            session.lifetime.OwnController(anchor);
            anchorAdopted=true;
            if(new Uri(profile.Endpoint).Port==session.relay.Port ||
                (secondHop is not null && new Uri(secondHop.Endpoint).Port==session.relay.Port))
                throw new FormatException("A proxy endpoint cannot share the browser's managed listener port.");
            using var stop=token.Register(session.StopAdmission);
            await session.InitializeAsync(token,assertNoUpstreamFixture);
            token.ThrowIfCancellationRequested();
            session.RequireReady();
            return session;
        }
        catch(Exception error)
        {
            try
            {
                try
                {
                    if(session is not null) await session.DisposeAsync();
                    else
                    {
                        if(child is not null) await child.DisposeAsync();
                        target?.ReleasePersistentLease(); // No session means no native WebView launch.
                    }
                }
                finally {if(!anchorAdopted) anchor.Dispose();}
            }
            catch(Exception cleanup)
            {
                // No scope will be returned. The caller must nevertheless keep
                // its ownership latch closed when cleanup cannot be proven.
                throw new ManagedWebViewRetirementUncertainException(
                    new AggregateException("Managed startup failed and cleanup also failed.",error,cleanup));
            }
            throw;
        }
        finally {ownedProtocol?.Dispose();}
    }

    private async Task InitializeAsync(CancellationToken token,Action? assertNoUpstreamFixture)
    {
        process.Exited+=OnChildExited;
        process.EnableRaisingEvents=true;

        // Recheck the scoped UDF and durable reservation immediately before
        // the native API; test targets remain separate from product targets.
        target.RequireStartPath();
        var options=new CoreWebView2EnvironmentOptions {
            ExclusiveUserDataFolderAccess=true,
            // Chromium manual proxy defaults bypass loopback/link-local/unspecified hosts.
            // Subtract implicit exceptions; the native smoke must prove no direct HTTP fallback.
            AdditionalBrowserArguments=$"--proxy-server=http://127.0.0.1:{relay.Port} --proxy-bypass-list=<-loopback>"
        };
        environment=await lifetime.BeginNative<CoreWebView2Environment>(
            ()=>CoreWebView2Environment.CreateAsync(null,Folder,options)).WaitAsync(token);
        RequireFolder(environment);
        var controller=CreateOptions(environment);
        await lifetime.BeginNative(()=>anchor.EnsureCoreWebView2Async(environment,controller)).WaitAsync(token);
        var core=anchor.CoreWebView2 ?? throw new InvalidOperationException("No managed WebView anchor.");
        browserId=core.BrowserProcessId;
        RequireCore(core);
        lifetime.WatchExactBrowser(core,target,browserId);
        var probe=new ManagedWebViewStartupProbe(anchor,target,browserId,lifetime.StopAdmission);
        Volatile.Write(ref startup,probe);
        await probe.RunAndArmAsync(token,assertNoUpstreamFixture);
        ready=true;
    }

    // No caller gets the environment before readiness. All attached views
    // belong to this scope and are disposed together on retirement. Callers
    // must first add the view to their realized WPF tree and await Loaded if needed.
    internal async Task<CoreWebView2> AttachAsync(WebView2 view,CancellationToken token)
    {
        anchor.Dispatcher.VerifyAccess();
        RequireReady();
        if(ReferenceEquals(view,anchor) || view.Dispatcher!=anchor.Dispatcher ||
            view.CoreWebView2 is not null || view.Source is not null || !view.IsLoaded ||
            PresentationSource.FromVisual(view) is null || tabs.Contains(view))
            throw new InvalidOperationException("A fresh realized tab controller is required.");
        try
        {
            lifetime.OwnController(view);
            tabs.Add(view);
            var exact=environment!;
            var options=CreateOptions(exact);
            await lifetime.BeginNative(()=>view.EnsureCoreWebView2Async(exact,options)).WaitAsync(token);
            if(!tabs.Contains(view)) throw new OperationCanceledException("The managed tab was closed during initialization.");
            RequireReady();
            var core=view.CoreWebView2 ?? throw new InvalidOperationException("No managed tab controller.");
            RequireCore(core);
            if(core.Source is not (null or "" or "about:blank"))
                throw new InvalidOperationException("The managed tab must still be blank at handoff.");
            verifiedTabs.Add(view);
            return core;
        }
        catch
        {
            if(tabs.Contains(view)) StopAdmission();
            throw;
        }
    }

    internal bool ReleaseTab(WebView2 view)
    {
        anchor.Dispatcher.VerifyAccess();
        if(ReferenceEquals(view,anchor) || !tabs.Remove(view)) return false;
        verifiedTabs.Remove(view);
        return lifetime.ReleaseController(view);
    }

    internal bool AdmitNavigation(WebView2 view,string address)
    {
        anchor.Dispatcher.VerifyAccess();
        if(!verifiedTabs.Contains(view) || !Uri.TryCreate(address,UriKind.Absolute,out var uri) ||
            (uri.Scheme!=Uri.UriSchemeHttp && uri.Scheme!=Uri.UriSchemeHttps) || !CanNavigate()) return false;
        Volatile.Write(ref transportEnabled,1);
        return !lifetime.IsStopping;
    }

    // Fixture checks the live reserved address, not a writable relay API.
    internal int HeldPortForFixture=>relay.Port;

    internal bool OwnsPersistentFixtureTarget(ManagedWebViewProfileTarget fixture)
    {
        anchor.Dispatcher.VerifyAccess();
        return fixture.IsPersistentFixture && ReferenceEquals(target,fixture);
    }

    internal bool OwnsReservedPersistentSpace(Guid spaceId)
    {
        anchor.Dispatcher.VerifyAccess();
        return target.OwnsReservedPersistentSpace(spaceId);
    }

    // Subscribers run on the owner's dispatcher. Subscribe then check the
    // post-denial latch if missing a stop before subscription is unsafe.
    internal bool IsAdmissionStopped=>lifetime.IsAdmissionStopped;
    internal event Action? AdmissionStopped
    {
        add {anchor.Dispatcher.VerifyAccess();lifetime.AdmissionStopped+=value;}
        remove {anchor.Dispatcher.VerifyAccess();lifetime.AdmissionStopped-=value;}
    }

    internal void StopAdmission()=>lifetime.StopAdmission();
    private void OnChildExited(object? sender,EventArgs args)=>StopAdmission();

    public ValueTask DisposeAsync()
    {
        anchor.Dispatcher.VerifyAccess();
        StopAdmission();
        return new ValueTask(disposal??=DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        process.Exited-=OnChildExited;
        bool retired=false;
        try {retired=await lifetime.RetireAsync();}
        finally {verifiedTabs.Clear();tabs.Clear();startup?.Dispose();}
        if(!retired)
            throw new ManagedWebViewRetirementUncertainException();
        target.ReleasePersistentLease();
        if(target.DeleteOnRetirement && Directory.Exists(Folder) && (File.GetAttributes(Folder)&FileAttributes.ReparsePoint)==0)
            try {Directory.Delete(Folder,recursive:true);}
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
    }

    internal bool CanNavigate()
    {
        anchor.Dispatcher.VerifyAccess();
        if(!ready || lifetime.IsStopping || process.HasExited || startup?.CanNavigate()!=true) return false;
        // Dispatcher-only tab/navigation authorization, never the relay's
        // per-connection or data-pump checks. Private and fixture targets skip DB I/O.
        if(target.IsReservationCurrent()) return true;
        StopAdmission();
        return false;
    }

    private void RequireReady()
    {
        if(!CanNavigate())
        {
            StopAdmission();
            throw new InvalidOperationException("The managed WebView route is unavailable. No fallback is allowed.");
        }
    }

    private void RequireCore(CoreWebView2 core)
    {
        if(browserId==0 || core.BrowserProcessId!=browserId || !target.Matches(core))
            throw new InvalidOperationException("Managed WebView opened a different browser or profile mode.");
    }

    private void RequireFolder(CoreWebView2Environment env)
    {
        if(!target.Matches(env))
            throw new InvalidOperationException("Managed WebView opened a different user data folder.");
    }

    private CoreWebView2ControllerOptions CreateOptions(CoreWebView2Environment env)
    {
        var options=env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled=target.InPrivate;
        if(target.RequiredProfileName is { } expected && options.ProfileName!=expected)
            throw new InvalidOperationException("The native default profile option must be empty.");
        return options;
    }

    private static async Task WaitForOwnedIngressAsync(PinnedSingBoxChild child,int port,CancellationToken token)
    {
        Socket owned;
        for(;;)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                owned=await OwnedLoopbackConnection.ConnectAsync(child.Process,port,token);
                break;
            }
            catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionRefused)
            {await Task.Delay(40,token);}
        }
        // Ownership alone is not readiness, and a TLS failure is terminal.
        using(owned) await child.VerifyBackendTlsAsync(owned,token);
    }


}

internal sealed class ManagedWebViewRetirementUncertainException(Exception? inner=null)
    : InvalidOperationException("Managed WebView retirement or startup cleanup could not be confirmed.",inner);
