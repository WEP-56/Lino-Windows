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

/// <summary>One explicitly selected, disposable managed proxy. No normal-profile or fallback path.</summary>
internal sealed class ManagedTemporaryProxySession : IAsyncDisposable
{
    private const string FolderPrefix="Lino-Managed-Temporary-";
    private readonly WebView2 anchor;
    private readonly string folder;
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

    private ManagedTemporaryProxySession(WebView2 anchor,string folder,PinnedSingBoxChild child,int port,
        Action<int,Func<int?>,CancellationToken>? observeDeniedFixture)
    {
        this.anchor=anchor;
        this.folder=folder;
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

    internal static string FreshTemporaryFolder()=>
        Path.Combine(Path.GetTempPath(),FolderPrefix+Guid.NewGuid().ToString("N"));

    // Takes ownership of the anchor on entry on its owning Dispatcher.
    // Optional callbacks exist solely for native fixture assertions. They receive
    // no transferable grant, payload or browser/controller replacement API.
    internal static async Task<ManagedTemporaryProxySession> StartAsync(WebView2 anchor,string freshFolder,
        string archivePath,SavedProxyProfile selected,CancellationToken caller,
        Action? assertNoUpstreamFixture=null,Action<int,Func<int?>,CancellationToken>? observeDeniedFixture=null,
        Func<Socket,CancellationToken,Task>? assertBackendRejectsPlainFixture=null,
        ManagedUpstreamCredentials? credentials=null,SavedProxyProfile? secondHop=null)
    {
        anchor.Dispatcher.VerifyAccess();
        PinnedSingBoxChild? child=null;
        ManagedTemporaryProxySession? session=null;
        bool anchorAdopted=false;
        try
        {
            if(!anchor.IsLoaded || PresentationSource.FromVisual(anchor) is null || anchor.CoreWebView2 is not null ||
                anchor.Source is not null)
                throw new InvalidOperationException("A fresh realized, blank WebView2 anchor is required.");
            string folder=ValidateFreshFolder(freshFolder);
            var profile=SavedProxyProfiles.Create(selected.Name,selected.Endpoint,[],selected.Id);
            if(secondHop is not null)
            {
                if(credentials is not null) throw new FormatException("Two-hop launch does not accept upstream credentials.");
                secondHop=SavedProxyProfiles.Create(secondHop.Name,secondHop.Endpoint,[],secondHop.Id);
                ManagedSingBoxConfig.RequireHttpChain(profile,secondHop);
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
            child=await Task.Run(()=>PinnedSingBoxChild.StartAsync(archivePath,profile,port,token,credentials,secondHop),token);
            await WaitForOwnedIngressAsync(child,port,token);
            if(assertBackendRejectsPlainFixture is not null)
            {
                using var rejected=await OwnedLoopbackConnection.ConnectAsync(child.Process,port,token);
                await assertBackendRejectsPlainFixture(rejected,token);
            }
            token.ThrowIfCancellationRequested();
            session=new ManagedTemporaryProxySession(anchor,folder,child,port,observeDeniedFixture);
            session.lifetime.OwnController(anchor);
            anchorAdopted=true;
            if(secondHop is not null && (new Uri(profile.Endpoint).Port==session.relay.Port ||
                new Uri(secondHop.Endpoint).Port==session.relay.Port))
                throw new FormatException("A chain endpoint cannot share the browser's managed listener port.");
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
                    else if(child is not null) await child.DisposeAsync();
                }
                finally {if(!anchorAdopted) anchor.Dispose();}
            }
            catch(Exception cleanup)
            {throw new AggregateException("Managed startup failed and cleanup also failed.",error,cleanup);}
            throw;
        }
    }

    private async Task InitializeAsync(CancellationToken token,Action? assertNoUpstreamFixture)
    {
        process.Exited+=OnChildExited;
        process.EnableRaisingEvents=true;

        // Do not borrow a persisted UDF and do not change user/system settings.
        ValidateFreshFolder(folder);
        var options=new CoreWebView2EnvironmentOptions {
            ExclusiveUserDataFolderAccess=true,
            // Chromium manual proxy defaults bypass loopback/link-local/unspecified hosts.
            // Subtract implicit exceptions; the native smoke must prove no direct HTTP fallback.
            AdditionalBrowserArguments=$"--proxy-server=http://127.0.0.1:{relay.Port} --proxy-bypass-list=<-loopback>"
        };
        environment=await lifetime.BeginNative<CoreWebView2Environment>(
            ()=>CoreWebView2Environment.CreateAsync(null,folder,options)).WaitAsync(token);
        RequireFolder(environment);
        var controller=CreateOptions(environment);
        await lifetime.BeginNative(()=>anchor.EnsureCoreWebView2Async(environment,controller)).WaitAsync(token);
        var core=anchor.CoreWebView2 ?? throw new InvalidOperationException("No managed WebView anchor.");
        browserId=core.BrowserProcessId;
        RequireCore(core);
        lifetime.WatchExactBrowser(core,folder,browserId);
        var probe=new ManagedWebViewStartupProbe(anchor,folder,browserId,lifetime.StopAdmission);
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
            throw new InvalidOperationException("Managed WebView retirement was uncertain; the deny-only front remains reserved.");
        if(Directory.Exists(folder) && (File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0)
            try {Directory.Delete(folder,recursive:true);}
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
    }

    internal bool CanNavigate()
    {
        anchor.Dispatcher.VerifyAccess();
        return ready && !lifetime.IsStopping && !process.HasExited && startup?.CanNavigate()==true;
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
        RequireFolder(core.Environment);
        if(browserId==0 || core.BrowserProcessId!=browserId || !core.Profile.IsInPrivateModeEnabled)
            throw new InvalidOperationException("Managed WebView opened a different browser or profile mode.");
    }

    private void RequireFolder(CoreWebView2Environment env)
    {
        if(!string.Equals(Normalize(env.UserDataFolder),folder,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Managed WebView opened a different user data folder.");
    }

    private static CoreWebView2ControllerOptions CreateOptions(CoreWebView2Environment env)
    {
        var options=env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled=true;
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

    private static string ValidateFreshFolder(string path)
    {
        if(!Path.IsPathFullyQualified(path)) throw new ArgumentException("A dedicated temporary path is required.");
        string full=Normalize(path);
        string name=Path.GetFileName(full);
        if(!string.Equals(Path.GetDirectoryName(full),Normalize(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(FolderPrefix,StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[FolderPrefix.Length..],"N",out _) || Directory.Exists(full) || File.Exists(full))
            throw new InvalidOperationException("The managed WebView UDF must be a fresh dedicated temporary path.");
        return full;
    }

    private static string Normalize(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
