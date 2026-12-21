// Requires a real interactive Windows desktop with the Evergreen runtime. Does not use the user's profile.
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using Lino.Windows.Engine;
using Lino.Core.Privacy;

namespace Lino.Engine.WindowsSmoke;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args is [ManagedTemporarySpaceWindowSmoke.HostedHttpsTrustSwitch,var httpsArchive])
            return ManagedTemporarySpaceWindowSmoke.RunHostedHttpsTrust(httpsArchive);
        if(args is [ManagedAdvancedProtocolSmoke.Switch,var protocolArchive,var protocolName])
            return ManagedAdvancedProtocolSmoke.Run(protocolArchive,protocolName);
        if(args is [PinnedSingBoxAcquisitionSmoke.Switch])
            return PinnedSingBoxAcquisitionSmoke.RunAsync().GetAwaiter().GetResult();
        if(args is [AdvancedSubscriptionHostedSmoke.Switch]) return AdvancedSubscriptionHostedSmoke.Run();
        if(args is [SavedSubscriptionHostedSmoke.Switch]) return SavedSubscriptionHostedSmoke.Run();
        if(args is [CanonicalManagedProfileSmoke.AdvancedReserveSwitch]) return CanonicalManagedProfileSmoke.RunAdvancedReserve();
        if(args is [CanonicalManagedProfileSmoke.MixedReserveSwitch]) return CanonicalManagedProfileSmoke.RunMixedReserve();
        if(args is [CanonicalManagedProfileSmoke.MixedSwitch,var mixedArchive]) return CanonicalManagedProfileSmoke.RunMixed(mixedArchive);
        if(args is [CanonicalManagedProfileSmoke.AdvancedSwitch,var canonicalAdvancedArchive])
            return CanonicalManagedProfileSmoke.RunAdvanced(canonicalAdvancedArchive);
        if(args is [CanonicalManagedProfileSmoke.HttpChainSwitch,var chainArchive])
            return CanonicalManagedProfileSmoke.RunHttpChain(chainArchive);
        if(args is [CanonicalManagedProfileSmoke.Switch]) return CanonicalManagedProfileSmoke.Run();
        if(args is [MediaCardPictureInPictureSmoke.Switch]) return MediaCardPictureInPictureSmoke.Run();
        if(args is [LocalPasswordVaultSmoke.Switch]) return LocalPasswordVaultSmoke.Run();
        if(args is [ExclusiveWebViewUdfSmoke.ChildSwitch,var udfRoot])
            return ExclusiveWebViewUdfSmoke.RunChild(udfRoot);
        if(args is [ExclusiveWebViewPeerSmoke.ChildSwitch,var peerPort])
            return ExclusiveWebViewPeerSmoke.RunChild(peerPort);
        bool singBox=args is ["--disposable-sing-box-fixture",_];
        if (!singBox && args is not ([] or ["--proxy-only"] or ["--permissions-only"] or ["--pip-probe"] or
            [SpaceIsolationSmoke.Switch] or [ExclusiveWebViewUdfSmoke.Switch] or [PasswordAutofillSmoke.Switch]))
        {
            Console.Error.WriteLine("Expected no arguments, --proxy-only, --permissions-only, --pip-probe, --space-isolation, --exclusive-webview-udf, --password-autofill-probe, or --disposable-sing-box-fixture <pinned zip>.");
            return 2;
        }
        var folder = Path.Combine(Path.GetTempPath(),"Lino-Native-Smoke-"+Guid.NewGuid().ToString("N"));
        using var fixture = new Fixture(passwordProbe:args is [PasswordAutofillSmoke.Switch]);
        var downloads=Directory.CreateDirectory(Path.Combine(folder,"downloads")).FullName;
        using var surface = new TabSurface { ProfileRoot=folder, DefaultDownloadDirectory=downloads };
        var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var window = new Window { Title="Lino native surface smoke · temporary profile",Content=surface,Width=720,Height=480 };
        window.Loaded += async (_,_) =>
        {
            var rc = 0;
            try {
                if (args is ["--pip-probe"]) rc=await CheckPictureInPicture(surface,fixture);
                else if (args is [PasswordAutofillSmoke.Switch]) rc=await PasswordAutofillSmoke.RunAsync(surface,window,fixture);
                else if (args is [SpaceIsolationSmoke.Switch]) await SpaceIsolationSmoke.Run(surface,fixture).WaitAsync(TimeSpan.FromSeconds(90));
                else if (args is [ExclusiveWebViewUdfSmoke.Switch]) {
                    await ExclusiveWebViewUdfSmoke.RunAsync();
                    await ExclusiveWebViewPeerSmoke.RunAsync();
                    await ExclusivePersistentSpaceSmoke.RunAsync(fixture);
                }
                else if (singBox) await SingBoxLiveFixture.RunAsync(surface,fixture,args[1]);
                else await Check(surface,fixture,args.FirstOrDefault()).WaitAsync(TimeSpan.FromSeconds(120));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); rc=1; }
            finally { surface.Dispose(); window.Close(); app.Shutdown(rc); }
        };
        int code=app.Run(window);
        // Only remove this run's unique synthetic profile. WebView2 processes may briefly retain a file.
        for (int i=0;i<12&&Directory.Exists(folder);i++) {
            try { Directory.Delete(folder,recursive:true); }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { break; }
        }
        if (Directory.Exists(folder)) Console.WriteLine("Temporary fixture profile still in use: " + folder);
        return code;
    }

    static async Task<int> CheckPictureInPicture(TabSurface surface,Fixture fixture)
    {
        var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.PageChanged+=page=>{
            if (page.TabId=="pip" && page.Title is "PiP opened" or "PiP unavailable" or "PiP rejected")
                result.TrySetResult(page.Title);
        };
        Console.WriteLine("When the local synthetic clip loads, click its Picture in Picture button yourself. No other URLs or media are loaded.");
        await surface.ShowAsync("pip-probe","pip",fixture.Url+"pip");
        string outcome=await result.Task.WaitAsync(TimeSpan.FromSeconds(90));
        Console.WriteLine(outcome);
        if (outcome=="PiP opened") await Task.Delay(TimeSpan.FromSeconds(5));
        return outcome=="PiP opened" ? 0 : 3;
    }

    private static async Task CheckMediaPermissions(TabSurface surface,CoreWebView2Profile profileA,
        CoreWebView2Profile profileB)
    {
        // These secure origins are stored only; neither is navigated.
        const string origin="https://permission-fixture.invalid";
        const string otherOrigin="https://other-permission-fixture.invalid";
        await profileA.SetPermissionStateAsync(CoreWebView2PermissionKind.Camera,origin,CoreWebView2PermissionState.Deny);
        await profileA.SetPermissionStateAsync(CoreWebView2PermissionKind.Microphone,origin,CoreWebView2PermissionState.Deny);
        await profileA.SetPermissionStateAsync(CoreWebView2PermissionKind.Camera,otherOrigin,CoreWebView2PermissionState.Deny);
        await profileA.SetPermissionStateAsync(CoreWebView2PermissionKind.Geolocation,origin,CoreWebView2PermissionState.Deny);
        await profileB.SetPermissionStateAsync(CoreWebView2PermissionKind.Camera,origin,CoreWebView2PermissionState.Deny);
        var rows=await surface.ReadSpaceMediaPermissionsAsync("space-A");
        var matches=rows.Where(p=>p.Kind==CoreWebView2PermissionKind.Camera &&
            Uri.TryCreate(p.Origin,UriKind.Absolute,out var returned) &&
            returned.GetLeftPart(UriPartial.Authority)==origin).ToArray();
        if (matches.Length!=1)
            throw new Exception($"Expected exactly one synthetic camera permission; got {matches.Length}. Rows: " +
                string.Join(", ",rows.Select(r=>$"{r.Kind}:{r.State}:{r.Origin}")));
        var camera=matches[0];
        if (rows.Count!=3 || camera.State!=CoreWebView2PermissionState.Deny ||
            await surface.ResetSpaceMediaPermissionAsync("space-A",camera with { State=CoreWebView2PermissionState.Allow }) ||
            !await surface.ResetSpaceMediaPermissionAsync("space-A",camera) ||
            await surface.ResetSpaceMediaPermissionAsync("space-A",camera))
            throw new Exception("Only the current selected media permission may be reset.");
        if ((await surface.ReadSpaceMediaPermissionsAsync("space-A")).Count!=2 ||
            !(await surface.ReadSpaceMediaPermissionsAsync("space-B")).Contains(camera) ||
            await surface.ResetSpaceMediaPermissionsAsync("space-A")!=2 ||
            !(await profileA.GetNonDefaultPermissionSettingsAsync()).Select(p=>p.PermissionKind)
                .SequenceEqual([CoreWebView2PermissionKind.Geolocation]) ||
            !(await surface.ReadSpaceMediaPermissionsAsync("space-B")).Contains(camera) ||
            await surface.ResetSpaceMediaPermissionsAsync("space-A")!=0)
            throw new Exception("Reset must preserve other origins, kinds and Spaces.");
        Console.WriteLine("PASS native per-origin and bulk media permission reset, stale rejection, and Space isolation");
    }

    private static async Task CheckCookieDomainClear(TabSurface surface,CoreWebView2Profile profileA,CoreWebView2Profile profileB)
    {
        // Only in disposable profiles. These synthetic names are never navigated.
        const string host="account.cookie-fixture.test";
        var a=profileA.CookieManager;
        var b=profileB.CookieManager;
        void Seed(CoreWebView2CookieManager jar,string name,string domain,string path="/") =>
            jar.AddOrUpdateCookie(jar.CreateCookie(name,"synthetic",domain,path));
        Seed(a,"root",host);
        Seed(a,"nested",host,"/nested");
        Seed(a,"parent",".cookie-fixture.test");
        Seed(a,"child","sub."+host);
        Seed(a,"sibling","other.cookie-fixture.test");
        Seed(b,"secondspace",host);
        if(await surface.ClearSpaceHostCookiesAsync("space-A",host.ToUpperInvariant())!=2 ||
            await surface.ClearSpaceHostCookiesAsync("space-A",host)!=0 ||
            !(await a.GetCookiesAsync("")).Select(cookie=>cookie.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(new[]{"child","parent","sibling"},StringComparer.Ordinal) ||
            !(await b.GetCookiesAsync("")).Any(cookie=>cookie.Name=="secondspace"))
            throw new Exception("Single-host clear must include nested paths, preserve other domains, and never cross Spaces.");
        Console.WriteLine("PASS per-host cookie clearing preserves other domains and Spaces");
    }

    static async Task Check(TabSurface s,Fixture f,string? mode)
    {
        var latest=new Dictionary<string,TabPageState>();
        var media=new Dictionary<string,BrowserMediaState>();
        s.MediaChanged+=(tab,state)=>{if(state!=null)media[tab]=state;else media.Remove(tab);};
        var transfers=new Dictionary<Guid,BrowserDownload>();
        s.DownloadChanged+=d=>transfers[Guid.Parse(d.Id)]=d;
        s.PageChanged+=p=>latest[p.TabId]=p;
        PageFindState? currentFind=null;
        s.FindChanged+=state=>{if(state.TabId=="a")currentFind=state;};
        async Task Wait(string name,Func<bool> done)
        {
            var until=DateTime.UtcNow.AddSeconds(15);
            while(!done() && DateTime.UtcNow<until) await Task.Delay(50);
            if(!done()) throw new Exception(name+": "+string.Join("; ",latest.Values.Select(p=>$"{p.TabId}: {p.Url} | {p.Title} | {p.Error}")));
            Console.WriteLine("PASS "+name);
        }
        bool At(string tab,string title,string? address=null) => latest.TryGetValue(tab,out var state) &&
            (address==null || state.Url==address) && !state.IsLoading && state.Error==null && state.Title==title;
        async Task<string> GetCache(string tab,string request)
        {
            var address = f.Url+"cache-page?"+request;
            s.Navigate(address);
            await Wait("HTTP cache fixture "+request,()=>latest.TryGetValue(tab,out var state) &&
                state.Url==address && !state.IsLoading && state.Error==null && state.Title.StartsWith("cache-result:",StringComparison.Ordinal));
            return latest[tab].Title;
        }

        async Task CheckProxyRoutes()
        {
            using (var routeA = new ProxyFixture("Lino route A"))
            using (var routeB = new ProxyFixture("Lino route B"))
            using (var closed = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                // Reserve a port without listening so the negative case cannot accidentally
                // reach some other service on a recently recycled port.
                closed.ExclusiveAddressUse = true;
                closed.Bind(new IPEndPoint(IPAddress.Loopback,0));
                var closedEndPoint = $"http://127.0.0.1:{((IPEndPoint)closed.LocalEndPoint!).Port}";
                // Use a listener configuration like the one the pinned macOS build writes.
                // The protocol fixture is synthetic: this verifies Lino's adapter and real WebView2,
                // not how sing-box executes its configuration.
                using var singBoxConfig=new MemoryStream(Encoding.UTF8.GetBytes($$$"""
                    {"inbounds":[{"type":"mixed","listen":"127.0.0.1","listen_port":{{{routeA.Port}}}}]}
                    """));
                var profileA=SingBoxListenerImport.Read(singBoxConfig,[]).Profiles.Single();
                var profileB=SavedProxyProfiles.Create("route B",routeB.Endpoint,[profileA]);
                SavedProxyProfile[] catalog=[profileA,profileB];
                var bindings=new Dictionary<string,Dictionary<string,string>> {
                    ["proxy-space-A"]=new() { [SavedProxyProfiles.Preference]=profileA.Id.ToString() },
                    ["proxy-space-B"]=new() { [SavedProxyProfiles.Preference]=profileB.Id.ToString() },
                    ["proxy-space-closed"]=new() { [ProxyEndpoint.Preference]=closedEndPoint },
                    ["proxy-space-missing"]=new() { [SavedProxyProfiles.Preference]=Guid.NewGuid().ToString(), [ProxyEndpoint.Preference]=routeA.Endpoint }
                };
                s.ProxyForSpace=space=>bindings.TryGetValue(space,out var assignment) ? SavedProxyProfiles.Resolve(assignment,catalog) : null;
                string destinationA = ProxyFixture.Origin+"/route?space=A";
                string destinationB = ProxyFixture.Origin+"/route?space=B";
                string destinationAgain = ProxyFixture.Origin+"/route?space=A-again";
                await s.ShowAsync("proxy-space-A","route-A",destinationA);
                await Wait("imported sing-box listener route receives absolute-form request",()=>At("route-A","Lino route A")&&routeA.Received(destinationA));
                await s.ShowAsync("proxy-space-B","route-B",destinationB);
                await Wait("same origin through a distinct fixed proxy B",()=>At("route-B","Lino route B")&&routeB.Received(destinationB));
                await s.ShowAsync("proxy-space-A","route-A",null);
                s.Navigate(destinationAgain);
                await Wait("switch back retains the original Space route",()=>At("route-A","Lino route A",destinationAgain)&&routeA.Received(destinationAgain));
                if (routeA.Received(destinationB)||routeB.Received(destinationA)||routeB.Received(destinationAgain))
                    throw new Exception("A fixed proxy saw traffic for a different Space.");
                await s.ShowAsync("proxy-space-closed","route-closed",ProxyFixture.FailureOrigin+"/route");
                await Wait("unreachable fixed proxy is a navigation error",()=>latest.TryGetValue("route-closed",out var failed)&&
                    !failed.IsLoading && !string.IsNullOrEmpty(failed.Error));
                if (latest["route-closed"].Error!.StartsWith("Cannot start this tab:",StringComparison.Ordinal))
                    throw new Exception("The negative fixture must fail on navigation, not before WebView initialization.");
                string missing=ProxyFixture.Origin+"/route?space=missing-catalog";
                await s.ShowAsync("proxy-space-missing","route-missing",missing);
                await Wait("missing named route fails before the renderer can use a stale inline proxy",()=>
                    latest.TryGetValue("route-missing",out var unavailable) && !unavailable.IsLoading
                    && unavailable.Error?.Contains("missing or invalid saved proxy",StringComparison.Ordinal)==true);
                if (routeA.Received(missing)||routeB.Received(missing)) throw new Exception("Missing profile fell back to a prior route.");
                s.CloseTab("route-A");s.CloseTab("route-B");s.CloseTab("route-closed");s.CloseTab("route-missing");
                s.ProxyForSpace=null;
            }
        }

        if (mode=="--proxy-only")
        {
            await CheckProxyRoutes();
            await ProxyProfileTransitionSmoke.RunAsync(s.ProfileRoot);
            await DirectSocks5Smoke.RunAsync(s);
            await FixedProxyExceptionSmoke.RunAsync(s.ProfileRoot,Window.GetWindow(s));
            return;
        }
        if (mode=="--permissions-only")
        {
            await s.ShowAsync("space-A","a",f.Url+"probe");
            await Wait("first temporary profile loaded",()=>At("a","empty:none"));
            var permissionViewerA=Guest(s);
            await s.ShowAsync("space-B","b",f.Url+"probe");
            await Wait("second temporary profile loaded",()=>At("b","empty:none"));
            var permissionViewerB=Guest(s,except:permissionViewerA);
            await CheckMediaPermissions(s,permissionViewerA.CoreWebView2.Profile,permissionViewerB.CoreWebView2.Profile);
            await CheckCookieDomainClear(s,permissionViewerA.CoreWebView2.Profile,permissionViewerB.CoreWebView2.Profile);
            return;
        }
        s.PasswordAutosaveForSpace = id => id == "space-A";
        s.GeneralAutofillForSpace = id => id != "space-A";
        bool strictA = true;
        s.TrackingLevel = id => id == "space-A" && strictA ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.Balanced;
        await s.ShowAsync("space-A","a",f.Url+"seed");
        await Wait("real document and script",()=>At("a","seed"));
        s.Navigate(f.Url+"probe");
        await Wait("same Space cookie and localStorage",()=>At("a","A:present"));
        await s.HighlightFindAsync("FIND-ME");
        await Wait("native find highlights two matches without Enter",()=>currentFind is {Count:2,Index:1});
        await s.HighlightFindAsync("FIND-ME");
        if(currentFind?.Index!=1)throw new Exception("Reapplying live find highlight incorrectly advanced the match.");
        await s.FindAsync("FIND-ME");
        await Wait("native find steps forward",()=>currentFind is {Count:2,Index:2});
        await s.FindAsync("FIND-ME",backwards:true);
        await Wait("native find steps backward",()=>currentFind is {Count:2,Index:1});
        var oldQuery=s.HighlightFindAsync("FIND");
        var latestQuery=s.HighlightFindAsync("NO-FIXTURE-MATCH");
        await Task.WhenAll(oldQuery,latestQuery);
        await Wait("latest native find query owns the result",()=>currentFind is {Text:"NO-FIXTURE-MATCH",Count:0,Index:0,Available:true});
        s.StopFind();
        await Wait("stop clears native finder state",()=>currentFind is {Text:"",Count:0,Index:0});
        s.Back(); await Wait("back retains history",()=>At("a","seed")&&latest["a"].CanGoForward);
        s.Forward(); await Wait("forward retains history",()=>At("a","A:present",f.Url+"probe"));
        var viewerA = Guest(s);
        s.Navigate(f.Url+"probe#marker");
        await Wait("fragment navigation updates the active tab address",()=>At("a","A:present",f.Url+"probe#marker"));
        s.Back();
        await Wait("back from a fragment stays in the original document",()=>At("a","A:present",f.Url+"probe"));
        s.Forward();
        await Wait("forward recovers the fragment address",()=>At("a","A:present",f.Url+"probe#marker"));
        s.Back();
        await Wait("back returns to the unfragmented page",()=>At("a","A:present",f.Url+"probe"));
        await s.ShowAsync("space-B","b",f.Url+"probe");
        var viewerB = Guest(s,except:viewerA);
        CheckGuestRouting(s,viewerA,viewerB);
        var profileA = viewerA.CoreWebView2.Profile; var profileB = viewerB.CoreWebView2.Profile;
        if (!profileA.IsPasswordAutosaveEnabled || profileA.IsGeneralAutofillEnabled ||
            profileB.IsPasswordAutosaveEnabled || !profileB.IsGeneralAutofillEnabled)
            throw new Exception("Password saving and form autofill must honor each Space independently.");
        Console.WriteLine("PASS per-Space browser password and form preferences");
        if (profileA.PreferredTrackingPreventionLevel!=CoreWebView2TrackingPreventionLevel.Strict ||
            profileB.PreferredTrackingPreventionLevel!=CoreWebView2TrackingPreventionLevel.Balanced)
            throw new Exception("Spaces did not use independent tracking prevention levels.");
        strictA=false;
        await CheckMediaPermissions(s,profileA,profileB);
        await Wait("same origin isolated between Spaces",()=>At("b","empty:none"));
        await s.ShowAsync("space-A","a",null);
        await Wait("reactivating a tab does not navigate",()=>At("a","A:present")&&latest["a"].CanGoBack);
        await s.ShowAsync("space-A","a2",f.Url+"probe");
        await Wait("new tab shares its own Space profile",()=>At("a2","A:present"));
        s.TypedBlockRequest=(_,top,url,kind)=>top.StartsWith(f.Url,StringComparison.Ordinal) &&
            url.EndsWith("/denied",StringComparison.Ordinal) && kind==ResourceKind.Fetch;
        s.Navigate(f.Url+"filter");
        await Wait("native request interception",()=>At("a2","filtered-403"));
        if(f.DeniedHits!=0) throw new Exception("Blocked request reached fixture.");
        s.Navigate("file:///should-not-open");
        await Wait("non-web scheme not opened",()=>latest["a2"].Error!=null);
        // Start with both Spaces seeded at the same origin. Clear the inactive profile,
        // never the active renderer chosen by accident.
        await s.ShowAsync("space-B","b",null);
        s.Navigate(f.Url+"seed?B");
        await Wait("other Space seeded independently",()=>At("b","seed"));
        var cacheB = await GetCache("b","B-initial");
        await s.ShowAsync("space-A","a2",null);
        var cacheA = await GetCache("a2","A-initial");
        if (cacheA==cacheB) throw new Exception("Same-origin cache resource unexpectedly shared across Spaces.");
        if (await GetCache("a2","A-warm")!=cacheA) throw new Exception("Fixture never established a warm HTTP cache.");
        await s.ShowAsync("space-B","b",null);
        await s.ClearSpaceDataAsync("space-A",cookies:false,cache:true);
        if (await GetCache("b","B-after-A-cache-clear")!=cacheB) throw new Exception("Clearing A affected B's warmed cache.");
        await s.ShowAsync("space-A","a2",null);
        var refreshedA = await GetCache("a2","A-after-clear");
        if (refreshedA==cacheA) throw new Exception("Clearing A did not fetch a new asset from the local server.");
        s.Navigate(f.Url+"probe?A-cache-only");
        await Wait("cache-only clear preserves Space cookies and DOM storage",()=>At("a2","A:present",f.Url+"probe?A-cache-only"));
        if (profileA.PreferredTrackingPreventionLevel!=CoreWebView2TrackingPreventionLevel.Balanced ||
            profileB.PreferredTrackingPreventionLevel!=CoreWebView2TrackingPreventionLevel.Balanced)
            throw new Exception("Changing tracking preference did not apply on Space A's next navigation.");
        Console.WriteLine("PASS WebView2 tracking protection follows each Space on navigation");
        await s.ShowAsync("space-B","b",null);
        await s.ClearSpaceDataAsync("space-A",cookies:true,cache:false);
        s.Navigate(f.Url+"probe?B-after-A-cookie-clear");
        await Wait("inactive cookie clear does not affect the active Space",()=>At("b","A:present",f.Url+"probe?B-after-A-cookie-clear"));
        await s.ShowAsync("space-A","a2",null);
        s.Navigate(f.Url+"probe?A-cookie-only");
        await Wait("cookie-only clear leaves the target localStorage intact",()=>At("a2","A:none",f.Url+"probe?A-cookie-only"));
        if (await GetCache("a2","A-cache-after-cookie-clear")!=refreshedA)
            throw new Exception("Cookie-only clear also flushed the target HTTP cache.");
        Console.WriteLine("PASS clearing one Space cache and cookies independently");

        // Restore A's cookie/DOM fixture so a storage-only clear can prove
        // what it removes and what it leaves intact in an inactive Space.
        s.Navigate(f.Url+"seed?A-before-storage-clear");
        await Wait("restore A fixture",()=>At("a2","seed",f.Url+"seed?A-before-storage-clear"));
        s.Navigate(f.Url+"probe?A-before-storage-clear");
        await Wait("A has both storage and cookie before storage-only clear",()=>At("a2","A:present",f.Url+"probe?A-before-storage-clear"));
        await s.ShowAsync("space-B","b",null);
        await s.ClearSpaceDataAsync("space-A",CoreWebView2BrowsingDataKinds.AllDomStorage);
        s.Navigate(f.Url+"probe?B-after-A-storage-clear");
        await Wait("inactive storage clear leaves the active Space's storage and cookie",()=>At("b","A:present",f.Url+"probe?B-after-A-storage-clear"));
        await s.ShowAsync("space-A","a2",null);
        s.Navigate(f.Url+"probe?A-storage-only");
        await Wait("storage-only clear removes A's localStorage but keeps its cookie",()=>At("a2","empty:present",f.Url+"probe?A-storage-only"));
        if (await GetCache("a2","A-cache-after-storage-clear")!=refreshedA)
            throw new Exception("Website-storage clearing also flushed A's network cache.");
        Console.WriteLine("PASS selected Space website storage can be cleared without touching cookies, network cache, or another Space");

        await s.ClearSiteDataAsync();
        s.Navigate(f.Url+"probe?after-clear");
        await Wait("native per-Space site-data clearing",()=>At("a2","empty:none"));
        s.Navigate(f.Url+"download");
        await Wait("native download start",()=>transfers.Any(x=>x.Value.BytesReceived>0 && s.GetDownloadControls(x.Key).CanPause));
        var transferId=transfers.Single().Key;
        if (!s.TryDownloadAction(transferId,DownloadAction.Pause)) throw new Exception("Pause rejected by native download.");
        await Wait("native paused and resumable",()=>transfers[transferId].State=="Paused" && s.GetDownloadControls(transferId).CanResume);
        if (!s.TryDownloadAction(transferId,DownloadAction.Resume)) throw new Exception("Resume rejected by native download.");
        await Wait("native download completed",()=>transfers[transferId].State=="Completed");
        var downloaded=File.ReadAllBytes(transfers[transferId].Path);
        if (downloaded.Length!=Fixture.FileSize || downloaded.Any(x=>x!=(byte)'x') || s.GetDownloadControls(transferId)!=default)
            throw new Exception("Resumed download corrupt or controls remained after completion.");
        s.Navigate(f.Url+"download-cancel");
        await Wait("second download start",()=>transfers.Keys.Any(id=>id!=transferId && s.GetDownloadControls(id).CanCancel));
        var other=transfers.Keys.Single(id=>id!=transferId);
        if(!s.TryDownloadAction(other,DownloadAction.Cancel)) throw new Exception("Native cancel rejected.");
        await Wait("native download canceled",()=>transfers[other].State=="Canceled" && s.GetDownloadControls(other)==default);
        // Use the same physical environment and origin as A to prove controller-level InPrivate, not just directory naming.
        await s.ShowAsync("space-A","a",null);
        s.Navigate(f.Url+"seed?private-test"); await Wait("persistent profile seeded",()=>At("a","seed"));
        s.IsEphemeralSpace = _ => true;
        await s.ShowAsync("space-A","private-tab",f.Url+"probe");
        await Wait("native InPrivate does not inherit persistent Space data",()=>At("private-tab","empty:none"));
        var privateProfile = ((System.Windows.Controls.Grid)s.Content).Children.OfType<WebView2>()
            .Select(v=>v.CoreWebView2?.Profile).Single(p=>p?.IsInPrivateModeEnabled == true)!;
        if (privateProfile.IsPasswordAutosaveEnabled || privateProfile.IsGeneralAutofillEnabled ||
            !profileA.IsPasswordAutosaveEnabled || profileA.IsGeneralAutofillEnabled)
            throw new Exception("Private tab toggled settings on the normal Space or enabled private autofill.");
        Console.WriteLine("PASS private tab does not save passwords or forms or modify the normal profile");
        s.CloseTab("private-tab"); s.IsEphemeralSpace = null;
        await s.ShowAsync("space-B","video",f.Url+"video");
        await Wait("real HTML video playback",()=>media.TryGetValue("video",out var m)&&m.Playing&&m.HasVideo);
        if(media["video"].CanSeek) throw new Exception("The live capture fixture must not expose seek.");
        await Wait("website registers only a next-track handler",()=>media.TryGetValue("video",out var m)&&
            m.CanNextTrack&&!m.CanPreviousTrack&&m.DocumentToken!=null);
        string firstDocument=media["video"].DocumentToken!;
        // Background control must address this exact media session, not the
        // selected WebView, an OS-global session, or another Space.
        await s.ShowAsync("space-A","a",null);
        if(await s.ChangeMediaTrackAsync("video",firstDocument,false) ||
           await s.ChangeMediaTrackAsync("video","0123456789abcdef0123456789abcdef",true))
            throw new Exception("Unsupported or stale track control was admitted.");
        if(!await s.ChangeMediaTrackAsync("video",firstDocument,true))
            throw new Exception("The real next-track handler did not run.");
        await Wait("next track callback registered previous and removed next",()=>At("video","track-next:1")&&
            media.TryGetValue("video",out var m)&&m.CanPreviousTrack&&!m.CanNextTrack);
        if(await s.ChangeMediaTrackAsync("video",firstDocument,true) ||
           !await s.ChangeMediaTrackAsync("video",firstDocument,false))
            throw new Exception("A removed handler still ran, or the registered previous track did not.");
        await Wait("previous track callback removed both handlers",()=>At("video","track-previous:1")&&
            media.TryGetValue("video",out var m)&&!m.CanPreviousTrack&&!m.CanNextTrack);
        Console.WriteLine("PASS real MediaSession callbacks, registration removal, background targeting, unsupported and stale token");
        await s.SkipMediaAsync("video",true);
        byte[]? preview=await s.ReadMediaPreviewAsync("video");
        if(preview is not [0xff,0xd8,..] || preview.Length>49152) throw new Exception("Expected a real bounded JPEG from a permitted local video.");
        await s.ShowAsync("space-A","a",null);
        await s.PauseMediaAsync("video");
        await Wait("native background media card pauses source",()=>media.TryGetValue("video",out var m)&&!m.Playing);
        await s.SetMediaVolumeAsync("video", .25);
        await Wait("native media card volume reaches source",()=>media.TryGetValue("video",out var m)&&Math.Abs(m.Volume-.25)<.01);
        // This fixture starts muted for browser autoplay; test both element states
        // independently of volume and of the browser's whole-tab mute.
        await s.SetMediaMutedAsync("video",false);
        await Wait("element unmutes without changing volume",()=>media.TryGetValue("video",out var m)&&
            !m.Muted&&!m.TabMuted&&Math.Abs(m.Volume-.25)<.01);
        await s.SetMediaMutedAsync("video",true);
        await Wait("element mute is independent of volume",()=>media.TryGetValue("video",out var m)&&
            m.Muted&&!m.TabMuted&&Math.Abs(m.Volume-.25)<.01);
        s.SetMuted("video",true);
        await Wait("native tab mute remains separate from the element",()=>media.TryGetValue("video",out var m)&&m.TabMuted);
        await s.SetMediaMutedAsync("video",false);
        s.SetMuted("video",false);
        await Wait("media command does not bypass the muted tab",()=>media.TryGetValue("video",out var m)&&m.Muted&&!m.TabMuted);

        await s.ToggleMediaAsync("video");
        await Wait("native background media card resumes source",()=>media.TryGetValue("video",out var m)&&m.Playing);
        s.CloseTab("video");
        await Wait("media card clears on tab close",()=>!media.ContainsKey("video"));

        await s.ShowAsync("space-B","delayed-video",f.Url+"delayed-video");
        await Wait("delayed media page loaded without playing",()=>At("delayed-video","Delayed media fixture"));
        if(media.ContainsKey("delayed-video")) throw new Exception("A tab without started media appeared as playing.");
        await s.ShowAsync("space-A","a",null);
        f.StartDelayedMedia();
        await Wait("real muted playback discovered without reselecting its tab",
            ()=>media.TryGetValue("delayed-video",out var m)&&m.Playing&&m.HasVideo&&m.Title=="Fixture track name");
        if(media["delayed-video"].CanPreviousTrack || media["delayed-video"].CanNextTrack)
            throw new Exception("A page without registered track handlers must not expose track controls.");
        s.CloseTab("delayed-video");
        await Wait("delayed media clears on tab close",()=>!media.ContainsKey("delayed-video"));

        await CheckProxyRoutes();

        var localeA = new Dictionary<string,string> { [BrowserLanguage.Preference]="ja" };
        var localeB = new Dictionary<string,string> { [BrowserLanguage.Preference]="fr" };
        s.LanguageForSpace=space=>space switch {
            "locale-A" => BrowserLanguage.Resolve(localeA),
            "locale-B" => BrowserLanguage.Resolve(localeB),
            _ => null
        };
        string langA=f.Url+"language?A", langB=f.Url+"language?B", langAgain=f.Url+"language?A-again";
        await s.ShowAsync("locale-A","lang-A",langA);
        await Wait("website language A is sent to the loopback server",()=>At("lang-A","language",langA)&&f.SendsLanguage("/language?A","ja"));
        await s.ShowAsync("locale-B","lang-B",langB);
        await Wait("website language B is independent",()=>At("lang-B","language",langB)&&f.SendsLanguage("/language?B","fr"));
        await s.ShowAsync("locale-A","lang-A",null);
        s.Navigate(langAgain);
        await Wait("switching back retains the original website language",()=>At("lang-A","language",langAgain)&&f.SendsLanguage("/language?A-again","ja"));
        s.CloseTab("lang-A");s.CloseTab("lang-B");

        var pending=s.ShowAsync("space-C","closed-during-init",f.Url+"seed");
        s.CloseTab("closed-during-init");
        await pending.WaitAsync(TimeSpan.FromSeconds(8));
        if(latest.ContainsKey("closed-during-init")) throw new Exception("Closed tab emitted a stale callback.");
        Console.WriteLine("PASS close during initialization");
    }
    static WebView2 Guest(DependencyObject node,WebView2? except=null)
    {
        IEnumerable<WebView2> Views(DependencyObject root)
        {
            if (root is WebView2 view) yield return view;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach (var child in Views(VisualTreeHelper.GetChild(root,i))) yield return child;
        }
        return Views(node).Single(v=>v!=except && v.CoreWebView2!=null);
    }

    static void CheckGuestRouting(TabSurface surface,WebView2 inactive,WebView2 active)
    {
        var original = surface.HandleShortcut;
        var calls = new List<(string Id,Key Key)>();
        var root = Window.GetWindow(surface);
        int hostCalls = 0;
        KeyEventHandler routeHost = (_,ev)=>
        {
            if(!ev.Handled && !surface.IsGuestShortcutSource(ev.OriginalSource ?? ev.Source) && ev.Key==Key.F6)
            { hostCalls++; ev.Handled=true; }
        };
        root.PreviewKeyDown+=routeHost;
        try
        {
            surface.HandleShortcut=(id,k,_)=>{calls.Add((id,k));return k==Key.F6;};
            KeyEventArgs Raise(UIElement element,Key key,RoutedEvent route)
            {
                var source = PresentationSource.FromVisual(element) ?? throw new Exception("Input has no presentation source.");
                var ev = new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,key) { RoutedEvent=route };
                element.RaiseEvent(ev);
                return ev;
            }

            if (!surface.IsGuestShortcutSource(active)||!surface.IsGuestShortcutSource(inactive)||surface.IsGuestShortcutSource(root))
                throw new Exception("Host/guest source classification is wrong.");
            // Manually raised WPF preview events do not generate the bubbling event.
            var guest = Raise(active,Key.F6,Keyboard.PreviewKeyDownEvent);
            if (guest.Handled || hostCalls!=0 || calls.Count!=0)
                throw new Exception("The host claimed a command coming from the active guest.");
            guest.RoutedEvent=Keyboard.KeyDownEvent;
            active.RaiseEvent(guest);
            if (!guest.Handled || hostCalls!=0 || calls.Count!=1 || calls[0]!=("b",Key.F6))
                throw new Exception("The guest tunneling/bubbling pair didn't claim the command only once for its own tab.");
            if (!Raise(root,Key.F6,Keyboard.PreviewKeyDownEvent).Handled || hostCalls!=1 || calls.Count!=1)
                throw new Exception("A host keyboard event was rerouted into web content.");
            if (Raise(active,Key.A,Keyboard.KeyDownEvent).Handled || calls.Count!=2 || calls[1]!=("b",Key.A))
                throw new Exception("Unbound guest input was intercepted.");
            if (Raise(inactive,Key.F6,Keyboard.KeyDownEvent).Handled || calls.Count!=2)
                throw new Exception("An inactive guest dispatched a host shortcut.");
            Console.WriteLine("PASS hosted WPF guest routing (synthetic routed events, not native keyboard injection)");
        }
        finally { root.PreviewKeyDown-=routeHost; surface.HandleShortcut=original; }
    }

}

sealed class Fixture : IDisposable
{
    public const int FileSize=512*1024;
    readonly TcpListener server=new(IPAddress.Loopback,0);
    readonly CancellationTokenSource stop=new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> languages=new();
    int denied, cacheRequests;
    readonly TaskCompletionSource delayedMedia = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void StartDelayedMedia() => delayedMedia.TrySetResult();
    public string Url {get;}
    public int DeniedHits=>Volatile.Read(ref denied);
    public bool SendsLanguage(string target,string language) =>
        languages.TryGetValue(target,out var actual) &&
        string.Equals(actual.Split(',')[0].Trim(),language,StringComparison.OrdinalIgnoreCase);
    readonly bool passwordProbe;
    public Fixture(bool passwordProbe=false)
    {
        this.passwordProbe=passwordProbe;
        server.Start();
        Url="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/";
        _=Serve(stop.Token);
    }
    async Task Serve(CancellationToken token)
    {
        try { while(!token.IsCancellationRequested) { var c=await server.AcceptTcpClientAsync(token); _=Respond(c,token); } }
        catch(OperationCanceledException) { }
        catch(SocketException) when(token.IsCancellationRequested) { }
    }
    async Task Respond(TcpClient client,CancellationToken token)
    {
        try
        {
            using(client) using(var stream=client.GetStream())
            {
                using var r=new StreamReader(stream,Encoding.ASCII,false,1024,leaveOpen:true);
                var line=await r.ReadLineAsync(token);
                if(line==null) return;
                long offset=0;
                string acceptLanguage="";
                while(await r.ReadLineAsync(token) is { Length:>0 } headerLine)
                {
                    if(headerLine.StartsWith("Range: bytes=",StringComparison.OrdinalIgnoreCase)) long.TryParse(headerLine[13..].Split('-')[0],out offset);
                    if(headerLine.StartsWith("Accept-Language:",StringComparison.OrdinalIgnoreCase)) acceptLanguage=headerLine["Accept-Language:".Length..].Trim();
                }

                string target=line.Split(' ').ElementAtOrDefault(1)??"";
                string path=target.Split('?')[0];
                if(path=="/language") languages[target]=acceptLanguage;
                if(path is "/download" or "/download-cancel") {
                    offset=Math.Clamp(offset,0,FileSize-1);
                    var status=offset>0?"206 Partial Content":"200 OK";
                    var range=offset>0?$"Content-Range: bytes {offset}-{FileSize-1}/{FileSize}\r\n":"";
                    var hdr=$"HTTP/1.1 {status}\r\nAccept-Ranges: bytes\r\nETag: \"lino-native-v1\"\r\nLast-Modified: Wed, 01 Jan 2025 00:00:00 GMT\r\n{range}Content-Type: text/plain\r\nContent-Disposition: attachment; filename=fixture-{path[1..]}.txt\r\nContent-Length: {FileSize-offset}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(hdr),token);
                    byte[] part=Enumerable.Repeat((byte)'x',4096).ToArray();
                    while(offset<FileSize) {int n=(int)Math.Min(part.Length,FileSize-offset); await stream.WriteAsync(part.AsMemory(0,n),token); offset+=n; await Task.Delay(20,token);}
                    return;
                }
                if(path=="/pip-probe.webm")
                {
                    using var media=typeof(Fixture).Assembly.GetManifestResourceStream("Lino.Engine.WindowsSmoke.PipVideo")
                        ?? throw new InvalidOperationException("Missing synthetic fixture video.");
                    var mediaHeader=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: video/webm\r\nContent-Length: {media.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(mediaHeader,token);
                    await media.CopyToAsync(stream,token);
                    return;
                }
                if(path=="/start-delayed-media") await delayedMedia.Task.WaitAsync(token);
                if(path=="/denied") Interlocked.Increment(ref denied);
                if(path=="/cached-resource")
                {
                    var bytes = Encoding.ASCII.GetBytes(Interlocked.Increment(ref cacheRequests).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var cacheHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: public, max-age=600\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(cacheHeader,token);
                    await stream.WriteAsync(bytes,token);
                    return;
                }
                string html=passwordProbe && PasswordAutofillSmoke.TryGetPage(line.Split(' ')[0],path,out var passwordPage)
                    ? passwordPage : path switch {
                    "/seed"=>"<title>seed</title><script>localStorage.setItem('sample','A');document.cookie='sample=A; Path=/; SameSite=Lax';</script>",
                    "/probe"=>"<title>waiting</title><p>FIND-ME and FIND-ME</p><script>document.title=(localStorage.getItem('sample')||'empty')+':'+(document.cookie.includes('sample=A')?'present':'none');</script>",
                    "/filter"=>"<title>loading</title><script>fetch('/denied').then(r=>document.title='filtered-'+r.status);</script>",
                    "/language"=>"<title>language</title>",
                    "/cache-page"=>"<title>cache-loading</title><script>fetch('/cached-resource',{cache:'force-cache'}).then(r=>r.text()).then(t=>document.title='cache-result:'+t);</script>",
                    "/pip"=>"""
                        <title>Lino native PiP probe</title>
                        <h1>Native Picture in Picture (synthetic clip)</h1>
                        <video id="clip" src="/pip-probe.webm" autoplay muted loop controls playsinline width="320"></video>
                        <p><button type="button" id="open">Picture in Picture</button></p>
                        <p id="status">Click the button yourself after the video starts.</p>
                        <script>
                          const clip=document.getElementById('clip'), status=document.getElementById('status');
                          if(location.search==='?disabled') {
                            clip.disablePictureInPicture=true; document.title='fixture-pip-disabled';
                          }
                          clip.addEventListener('enterpictureinpicture',()=>{
                            if(document.pictureInPictureElement===clip) document.title='fixture-native-pip-enter';
                          });
                          clip.addEventListener('leavepictureinpicture',()=>{
                            if(document.pictureInPictureElement===null) document.title='fixture-native-pip-leave';
                          });
                          document.getElementById('open').addEventListener('click',async ev=>{
                            if (!ev.isTrusted) return;
                            function finish(result) { document.title=result; status.textContent=result; }
                            if (!document.pictureInPictureEnabled || typeof clip.requestPictureInPicture!=='function') {
                              finish('PiP unavailable'); return;
                            }
                            if (clip.readyState<1) { status.textContent='Still loading. Try again after the first frame.'; return; }
                            try { await clip.requestPictureInPicture(); finish('PiP opened'); }
                            catch { finish('PiP rejected'); }
                          });
                        </script>
                        """,
                    "/delayed-video"=>"""
                        <title>Delayed media fixture</title>
                        <video src="/pip-probe.webm" muted loop playsinline></video>
                        <script>
                        if (navigator.mediaSession && typeof MediaMetadata === 'function')
                            navigator.mediaSession.metadata=new MediaMetadata({title:'Fixture track name'});
                        fetch('/start-delayed-media').then(()=>document.querySelector('video').play());
                        </script>
                        """,
                    "/video"=>"""
                        <title>Lino synthetic video</title><video muted playsinline></video><script>
                        const c=document.createElement('canvas');c.width=320;c.height=180;
                        const x=c.getContext('2d');let frame=0;
                        setInterval(()=>{x.fillStyle=frame++ % 2?'#216040':'#462d91';x.fillRect(0,0,320,180);},50);
                        const v=document.querySelector('video');v.muted=true;v.srcObject=c.captureStream(20);v.play();
                        let nextCalls=0, previousCalls=0;
                        if (navigator.mediaSession) navigator.mediaSession.setActionHandler('nexttrack', details=>{
                            if (details.action!=='nexttrack') throw new Error('wrong track action');
                            document.title='track-next:'+ ++nextCalls;
                            navigator.mediaSession.setActionHandler('nexttrack',null);
                            navigator.mediaSession.setActionHandler('previoustrack', prior=>{
                                if(prior.action!=='previoustrack') throw new Error('wrong track action');
                                document.title='track-previous:'+ ++previousCalls;
                                navigator.mediaSession.setActionHandler('previoustrack',null);
                            });
                        });
                        </script>
                        """,
                    _=>""
                };
                byte[] body=Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8>"+html);
                byte[] header=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header,token);
                await stream.WriteAsync(body,token);
            }
        }
        catch(OperationCanceledException) { }
        catch(IOException) { /* Browser cancellation closes the loopback socket. */ }
    }
    public void Dispose() { stop.Cancel(); server.Stop(); stop.Dispose(); }
}
