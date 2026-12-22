using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

internal static class Program
{
    const uint Cookie=0x2112a442;
    [STAThread]
    static int Main(string[] args)
    {
        // Explicit local mode creates a GUID-owned fixture under the designated
        // local temp root; it does not launch the user browser or touch its data.
        bool local=args is ["--local"];
        if((!local&&(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"))||
            !Environment.UserInteractive||HasOverrides())
        { Console.WriteLine("UNSUPPORTED: disposable hosted runtime or explicit local fixture without overrides required.");return 78; }
        if(args is ["--settings"]) return SettingsProof.Run();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var grid=new Grid();
        var win=new Window{Width=580,Height=360,Content=grid,ShowActivated=false,Title="Synthetic Lino WebRTC profile privacy"};
        win.Loaded+=async (_,_)=>{
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(400));
            int result=1;
            try {await RunAsync(grid,deadline.Token);result=0;}
            catch(Exception error)
            {
                Console.Error.WriteLine($"FAIL: {error.GetType().Name} (0x{error.HResult:X8})");
                if(error is FixtureFailure)Console.Error.WriteLine(error.Message);
            }
            finally{app.Shutdown(result);}
        };
        return app.Run(win);
    }

    static async Task RunAsync(Grid grid,CancellationToken token)
    {
        var root=Directory.CreateTempSubdirectory("Lino-WebRtcNative-");
        Console.WriteLine("Owned fixture directory="+root.FullName);
        string profileRoot=Path.Combine(root.FullName,"Profiles");
        var a=new SpaceState{Name="Owned A"};
        var b=new SpaceState{Name="Owned B"};
        var unknown=new SpaceState{Name="Owned unrelated extension"};
        var incompatible=new SpaceState{Name="Owned incompatible extension"};
        string aId=a.Id.ToString(),bId=b.Id.ToString(),unknownId=unknown.Id.ToString(),incompatibleId=incompatible.Id.ToString();
        var extensions=new ControlledExtensionStore(Path.Combine(root.FullName,"Extensions"));
        var benignPath=Directory.CreateDirectory(Path.Combine(root.FullName,"Benign")).FullName;
        File.WriteAllText(Path.Combine(benignPath,"manifest.json"),"""{"manifest_version":3,"name":"Owned harmless all-URLs fixture","version":"1.0","content_scripts":[{"matches":["<all_urls>"],"js":["fixture.js"],"run_at":"document_start"}]}""");
        // The old public-marker DOM proof is deliberately spoofable by an all-URLs
        // publisher. The new proof must be on the built-in extension origin.
        File.WriteAllText(Path.Combine(benignPath,"fixture.js"),"""(()=>{const apply=()=>{if(document.documentElement){document.documentElement.dataset.fixtureExtension="present";document.documentElement.setAttribute("data-lino-webrtc-policy","applied");}else setTimeout(apply,10);};apply();})();""");
        var benignPreview=await extensions.PreviewInstallAsync(benignPath,token);
        var benign=await extensions.InstallAsync(benignPath,benignPreview.SourceFingerprint,token);
        var badPath=Directory.CreateDirectory(Path.Combine(root.FullName,"BadPermission")).FullName;
        File.WriteAllText(Path.Combine(badPath,"manifest.json"),"""{"manifest_version":3,"name":"Owned incompatible fixture","version":"1.0","optional_permissions":["privacy"]}""");
        var badPreview=await extensions.PreviewInstallAsync(badPath,token);
        var badPackage=await extensions.InstallAsync(badPath,badPreview.SourceFingerprint,token);
        Require(WebRtcProfileExtension.IsCompatible(benign)&&!WebRtcProfileExtension.IsCompatible(badPackage),
            "Required/optional extension policy permission classification failed.");
        var requested=new Dictionary<string,IReadOnlyCollection<string>>{[bId]=[benign.PackageId],[incompatibleId]=[badPackage.PackageId]};
        var prefs=new Dictionary<string,Dictionary<string,string>>();
        using var store=new BrowserStore(Path.Combine(root.FullName,"Synthetic.sqlite"));
        void Save(bool enabled)
        {
            if(enabled)b.Preferences[BrowserWebRtcPolicy.Preference]="true";
            else b.Preferences.Remove(BrowserWebRtcPolicy.Preference);
            unknown.Preferences[BrowserWebRtcPolicy.Preference]="true";
            incompatible.Preferences[BrowserWebRtcPolicy.Preference]="true";
            var state=store.LoadSession();state.Spaces=[a,b,unknown,incompatible];state.SelectedSpaceId=a.Id;
            store.SaveSession(state);
            prefs=store.LoadSession().Spaces.ToDictionary(space=>space.Id.ToString(),space=>space.Preferences);
            Require(!BrowserWebRtcPolicy.IsEnabled(prefs[aId])&&BrowserWebRtcPolicy.IsEnabled(prefs[bId])==enabled,
                "Space policy did not persist independently.");
        }
        Save(true);

        using var origin=new TcpListener(IPAddress.Loopback,0);
        origin.Server.ExclusiveAddressUse=true;origin.Start();
        int httpPort=((IPEndPoint)origin.LocalEndpoint).Port;
        var routes=new ConcurrentDictionary<string,(int Stun,string Seed)>();
        var requests=new ConcurrentDictionary<string,int>();
        using var httpStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var serve=ServeAsync(httpStop.Token);
        try
        {
            await FreshInventoryCanaryAsync();
            await SeedLegacyGuardAsync();
            await ArmAsync(aId,"A default",false,"","a-owned");
            await ArmAsync(bId,"B protected",true,"","b-owned");
            await ArmAsync(aId,"A unchanged after protected B",false,"a-owned","a-owned");
            Save(false);
            await ArmAsync(bId,"B same UDF disabled",false,"b-owned","b-owned");
            Save(true);
            await ArmAsync(bId,"B same UDF re-enabled",true,"b-owned","b-owned");
            await RejectUnknownExtensionAsync();
            await RejectIncompatiblePermissionAsync();
            Console.WriteLine("PASS ordinary profile startup admits the first page only after native restriction, independent Space unchanged, same-UDF disable/re-enable and storage retained, unrelated extension refused.");
        }
        finally{httpStop.Cancel();try{await serve;}catch(OperationCanceledException)when(httpStop.IsCancellationRequested){}}

        TabSurface NewSurface()=>new()
        {
            ProfileRoot=profileRoot,
            ControlledExtensions=extensions,
            UserExtensionPackagesForSpace=id=>requested.GetValueOrDefault(id,Array.Empty<string>()),
            RestrictNonProxiedWebRtcForSpace=id=>BrowserWebRtcPolicy.IsEnabled(prefs[id])
        };

        async Task ArmAsync(string id,string arm,bool restricted,string before,string seed)
        {
            using var udp=new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ExclusiveAddressUse=true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Loopback,0));
            int port=((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            string path="/sample-"+Guid.NewGuid().ToString("N"),url=$"http://127.0.0.1:{httpPort}{path}";
            routes[path]=(port,seed);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            int bindings=0;
            var receiver=ReceiveAsync(udp,()=>Interlocked.Increment(ref bindings),stop.Token);
            using var surface=NewSurface();
            grid.Children.Add(surface);
            Process? process=null;
            string? failed=null;
            surface.PageChanged+=page=>{if(page.Error!=null)failed=page.Error;};
            try
            {
                Require(await surface.ShowAsync(id,"tab",url).WaitAsync(token),arm+": admission refused.");
                Require(failed==null,arm+": "+failed);
                var view=((Panel)surface.Content).Children.OfType<WebView2>().Single();
                var core=view.CoreWebView2??throw new FixtureFailure(arm+": missing browser.");
                process=Process.GetProcessById((int)core.BrowserProcessId);
                Require(string.Equals(Path.GetFullPath(core.Environment.UserDataFolder),
                    Path.Combine(profileRoot,Guid.Parse(id).ToString("N")),StringComparison.OrdinalIgnoreCase),arm+": wrong UDF.");
                using var per=CancellationTokenSource.CreateLinkedTokenSource(token);
                per.CancelAfter(TimeSpan.FromSeconds(25));
                while(true)
                {
                    await Task.Delay(80,per.Token);
                    Require(failed==null,arm+": "+failed);
                    if(core.Source!=url)continue;
                    using var data=JsonDocument.Parse(await core.ExecuteScriptAsync("globalThis.iceReport").WaitAsync(per.Token));
                    var r=data.RootElement;
                    if(r.ValueKind!=JsonValueKind.Object || !r.GetProperty("completed").GetBoolean())continue;
                    await Task.Delay(200,per.Token);
                    bool numeric=r.GetProperty("numeric").GetBoolean();
                    int observed=Volatile.Read(ref bindings);
                    Require(r.GetProperty("previous").GetString()==before,arm+": wrong prior owned page storage.");
                    using(var history=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory","{}").WaitAsync(per.Token)))
                    {
                        Require(history.RootElement.GetProperty("entries").EnumerateArray().All(entry=>
                            entry.GetProperty("url").GetString() is "about:blank" ||
                            entry.GetProperty("url").GetString()==url),arm+": privacy control marker entered the user tab history.");
                    }
                    Require(requests.GetValueOrDefault(path)==1,arm+": unexpected first-page navigation count.");
                    if(id==bId)
                    {
                        var inventory=await core.Profile.GetBrowserExtensionsAsync();
                        Require(inventory.Any(e=>e.Id==benign.ExpectedExtensionId&&e.IsEnabled),arm+": benign extension was not retained.");
                        Require(JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.documentElement.dataset.fixtureExtension"))=="present",
                            arm+": verified user extension did not execute alongside privacy policy.");
                        Require(inventory.Any(e=>e.Id==WebRtcProfileExtension.Id&&e.IsEnabled)==restricted,
                            arm+": native policy registration did not match requested state.");
                    }
                    // Owned Speculation Rules target; not a DNS wire test. The
                    // official networkPredictionEnabled preference does not cover
                    // document-initiated link rel=dns-prefetch or preconnect.
                    int predicted=requests.GetValueOrDefault(path+"-prefetch");
                    Console.WriteLine($"{arm}: bindings={observed} numeric={numeric} protected={restricted} previousStorageMatched=true speculativeRequests={predicted}");
                    if(restricted)
                    {
                        var check=new WebView2{Width=1,Height=1,Visibility=Visibility.Hidden};
                        grid.Children.Add(check);
                        try
                        {
                            var opts=core.Environment.CreateCoreWebView2ControllerOptions();
                            opts.ProfileName=core.Profile.ProfileName;opts.IsInPrivateModeEnabled=false;
                            await check.EnsureCoreWebView2Async(core.Environment,opts).WaitAsync(per.Token);
                            string probe="chrome-extension://"+WebRtcProfileExtension.Id+"/probe.html";
                            check.CoreWebView2.Navigate(probe);
                            while(true)
                            {
                                await Task.Delay(100,per.Token);
                                if(check.CoreWebView2.Source!=probe)continue;
                                var prediction=JsonSerializer.Deserialize<string>(await check.CoreWebView2.ExecuteScriptAsync("document.documentElement?.getAttribute(\u0027data-lino-network-prediction\u0027)??null"));
                                if(!string.IsNullOrEmpty(prediction)){Console.WriteLine("Native network prediction proof: "+prediction);break;}
                            }
                        }
                        finally{grid.Children.Remove(check);check.Dispose();}
                    }
                    if(restricted)
                        Require(observed==0&&!numeric&&r.GetProperty("host").GetInt32()==0&&r.GetProperty("srflx").GetInt32()==0,
                            arm+": direct WebRTC owned sentinel still reachable or candidates present.");
                    else
                        Require(observed>0&&numeric,arm+": default owned UDP control did not demonstrate reachability.");
                    break;
                }
            }
            finally
            {
                surface.Dispose();grid.Children.Remove(surface);
                stop.Cancel();try{await receiver;}catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                if(process!=null){using(process)await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(25),token);}
            }
        }

        async Task SeedLegacyGuardAsync()
        {
            // The exact pre-1.1.0 guard source is seeded into an owned profile
            // before product restart. The new probe page is absent in this copy.
            string legacyDir=Directory.CreateDirectory(Path.Combine(profileRoot,"LinoWebRtcPolicy-v1","Extension")).FullName;
            File.WriteAllText(Path.Combine(legacyDir,"manifest.json"),LegacyManifest);
            File.WriteAllText(Path.Combine(legacyDir,"worker.js"),LegacyWorker);
            File.WriteAllText(Path.Combine(legacyDir,"signal.js"),LegacySignal);
            string udf=Path.Combine(profileRoot,b.Id.ToString("N"));
            var view=new WebView2{Width=1,Height=1,Visibility=Visibility.Hidden};
            grid.Children.Add(view);
            Process? process=null;
            try
            {
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:udf,
                    options:new CoreWebView2EnvironmentOptions{AreBrowserExtensionsEnabled=true,
                    ScrollBarStyle=SystemParameters.HighContrast?CoreWebView2ScrollbarStyle.Default:CoreWebView2ScrollbarStyle.FluentOverlay}).WaitAsync(token);
                await view.EnsureCoreWebView2Async(env).WaitAsync(token);
                process=Process.GetProcessById((int)view.CoreWebView2.BrowserProcessId);
                var previous=await view.CoreWebView2.Profile.AddBrowserExtensionAsync(legacyDir).WaitAsync(token);
                Require(previous.Id==WebRtcProfileExtension.Id&&previous.IsEnabled,"Exact old WebRTC guard did not seed.");
                Console.WriteLine("Seeded original v1 privacy guard for native same-ID migration.");
            }
            finally
            {
                grid.Children.Remove(view);view.Dispose();
                if(process!=null){using(process)await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(40),token);}
            }
        }
        async Task FreshInventoryCanaryAsync()
        {
            // Reproduce the original WebView2 enumeration API on a fresh raw
            // profile with the same options as TabSurface. No extensions
            // are installed by this canary and no website is navigated.
            var view=new WebView2 { Width=1,Height=1,Visibility=Visibility.Hidden };
            grid.Children.Add(view);
            Process? process=null;
            string phase="fresh raw runtime";
            try
            {
                var udf=Path.Combine(root.FullName,"InventoryCanary");
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:udf,
                    options:new CoreWebView2EnvironmentOptions{
                        ExclusiveUserDataFolderAccess=false,AreBrowserExtensionsEnabled=true,
                        ScrollBarStyle=SystemParameters.HighContrast?CoreWebView2ScrollbarStyle.Default:CoreWebView2ScrollbarStyle.FluentOverlay
                    }).WaitAsync(token);
                Require(string.Equals(env.UserDataFolder,udf,StringComparison.OrdinalIgnoreCase),"Inventory canary UDF mismatch.");
                var opts=env.CreateCoreWebView2ControllerOptions();opts.IsInPrivateModeEnabled=false;
                await view.EnsureCoreWebView2Async(env,opts).WaitAsync(token);
                process=Process.GetProcessById((int)view.CoreWebView2.BrowserProcessId);
                phase="fresh raw enumeration";
                var rows=await view.CoreWebView2.Profile.GetBrowserExtensionsAsync().WaitAsync(token);
                phase="fresh raw count";
                Console.WriteLine($"Fresh raw native inventory count={rows.Count}; runtime {env.BrowserVersionString}; no fixture extension installed.");
                Require(rows.Count==2&&Enumerable.Range(0,rows.Count).Any(i=>rows[i].Id=="dgiklkfkllikcanfonkcabmbdfmgleag"&&rows[i].Name=="Microsoft Clipboard Extension"&&rows[i].IsEnabled)&&
                    Enumerable.Range(0,rows.Count).Any(i=>rows[i].Id=="mhjfbmdgcfjbbpaeojofohoefgiehjai"&&rows[i].Name=="Microsoft Edge PDF Viewer"&&rows[i].IsEnabled),"Fresh native inventory did not match the two exact enabled runtime components.");
                // This is an owned disposable profile, never an actual user
                // profile. Print only the runtime's components' public IDs,
                // names and enabled status, plus numeric storage location if
                // present, not any profile paths/preferences or browsing data.
                string exactProfile=Path.GetFullPath(view.CoreWebView2.Profile.ProfilePath);
                string relative=Path.GetRelativePath(udf,exactProfile);
                Require(!Path.IsPathRooted(relative)&&relative!=".."&&
                    !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal),
                    "Inventory diagnostic profile escaped its disposable UDF.");
                for(int i=0;i<rows.Count;i++)
                {
                    var item=rows[i];
                    Console.WriteLine("Fresh runtime extension: "+JsonSerializer.Serialize(new
                    {
                        id=item.Id,name=item.Name,enabled=item.IsEnabled,
                        storedLocation=ComponentLocation(exactProfile,item.Id)
                    }));
                }
            }
            catch(Exception error)
            {
                // This auxiliary observation cannot override the actual product
                // arm; the product must still independently pass every guard.
                Console.WriteLine($"Fresh raw native inventory observation: {phase}; {error.GetType().Name} 0x{error.HResult:X8}.");
                throw;
            }
            finally
            {
                grid.Children.Remove(view);view.Dispose();
                if(process!=null){using(process)await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(25),token);}
            }
        }

        async Task RejectUnknownExtensionAsync()
        {
            // Seed an inert unrelated extension only in a synthetic disposable UDF.
            var dir=Directory.CreateDirectory(Path.Combine(root.FullName,"FixtureExtension")).FullName;
            File.WriteAllText(Path.Combine(dir,"manifest.json"),"""{"manifest_version":3,"name":"Unrelated fixture","version":"1.0.0"}""");
            string udf=Path.Combine(profileRoot,unknown.Id.ToString("N"));
            var view=new WebView2();
            grid.Children.Add(view);
            Process? process=null;
            try
            {
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:udf,options:new CoreWebView2EnvironmentOptions{AreBrowserExtensionsEnabled=true}).WaitAsync(token);
                Require(Path.GetFullPath(env.UserDataFolder)==udf,"Unknown fixture UDF mismatch.");
                await view.EnsureCoreWebView2Async(env).WaitAsync(token);
                process=Process.GetProcessById((int)view.CoreWebView2.BrowserProcessId);
                var installed=await view.CoreWebView2.Profile.AddBrowserExtensionAsync(dir).WaitAsync(token);
                Require(installed.IsEnabled,"Unknown fixture extension not installed.");
                var inventory=await view.CoreWebView2.Profile.GetBrowserExtensionsAsync().WaitAsync(token);
                Require(inventory.Count==3 && Enumerable.Range(0,inventory.Count).Any(i=>
                    inventory[i].Id==installed.Id && inventory[i].IsEnabled),"Native inventory did not contain the fixture's enabled unrelated extension.");
            }
            finally
            {
                grid.Children.Remove(view);view.Dispose();
                if(process!=null){using(process)await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(25),token);}
            }
            using var surface=NewSurface();
            grid.Children.Add(surface);
            string? error=null;
            surface.PageChanged+=p=>error=p.Error;
            string path="/sample-"+Guid.NewGuid().ToString("N");
            routes[path]=(1,"must-not-open"); // No STUN listener; HTTP itself must remain zero.
            try
            {
                Require(await surface.ShowAsync(unknownId,"unknown",$"http://127.0.0.1:{httpPort}{path}").WaitAsync(token),"Unknown test admission did not enter startup.");
                Require(error?.Contains("unknown extension",StringComparison.OrdinalIgnoreCase)==true&&
                    requests.GetValueOrDefault(path)==0,"Unrelated installed extension did not fail closed at inventory admission before first navigation.");
                Console.WriteLine("PASS unrelated extension refused without page request.");
            }
            finally{surface.Dispose();grid.Children.Remove(surface);}
        }

        async Task RejectIncompatiblePermissionAsync()
        {
            using var surface=NewSurface();
            grid.Children.Add(surface);
            try
            {
                bool rejected=false;
                string? error=null;
                surface.PageChanged+=p=>error=p.Error;
                try{rejected=!await surface.ShowAsync(incompatibleId,"bad",null).WaitAsync(token)||error!=null;}
                catch(InvalidOperationException){rejected=true;}
                Require(rejected&&!Directory.Exists(Path.Combine(profileRoot,incompatible.Id.ToString("N"))),
                    "Optional privacy permission was not refused before native environment creation.");
                Console.WriteLine("PASS optional privacy permission refused before profile creation.");
            }
            finally {grid.Children.Remove(surface);}
        }

        async Task ServeAsync(CancellationToken stop)
        {
            while(true)
            {
                using var client=await origin.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                using var per=CancellationTokenSource.CreateLinkedTokenSource(stop);per.CancelAfter(TimeSpan.FromSeconds(3));
                using var stream=client.GetStream();
                try
                {
                    var bytes=new byte[8192];int used=0;string? path=null;
                    while(used<bytes.Length)
                    {
                        int n=await stream.ReadAsync(bytes.AsMemory(used),per.Token);if(n==0)break;used+=n;
                        string header=Encoding.ASCII.GetString(bytes,0,used);
                        if(!header.Contains("\r\n\r\n",StringComparison.Ordinal))continue;
                        var first=header[..header.IndexOf("\r\n",StringComparison.Ordinal)].Split(' ');
                        if(first is ["GET",var target,"HTTP/1.1"])path=target;
                        break;
                    }
                    (int Stun,string Seed) route=default;
                    bool speculative=path?.EndsWith("-prefetch",StringComparison.Ordinal)==true&&routes.ContainsKey(path[..^9]);
                    if(speculative)requests.AddOrUpdate(path!,1,(_,n)=>n+1);
                    bool known=path!=null&&routes.TryGetValue(path,out route);
                    if(known)requests.AddOrUpdate(path!,1,(_,n)=>n+1);
                    string body=known?Page(route.Stun,route.Seed ?? throw new FixtureFailure("Owned route seed missing."),path!):speculative?"<!doctype html><p>Owned speculative target</p>":"";
                    string response="HTTP/1.1 "+(known||speculative?"200 OK":"404 Not Found")+
                        "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Security-Policy: default-src 'self'; script-src 'unsafe-inline' 'inline-speculation-rules'"+
                        $"\r\nConnection: close\r\nCache-Control: no-store\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n"+body;
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(response),per.Token);
                }
                catch(IOException){}
                catch(OperationCanceledException)when(!stop.IsCancellationRequested){}
            }
        }
    }

    static string Page(int port,string seed,string path)=>$$"""
        <!doctype html><script type="speculationrules">{"prefetch":[{"source":"list","urls":["{{path}}-prefetch"],"eagerness":"immediate"}]}</script><script>
        (async()=>{
          const previous=localStorage.getItem("fixture")||"";
          localStorage.setItem("fixture","{{seed}}");
          const report=globalThis.iceReport={completed:false,numeric:false,host:0,srflx:0,previous};
          const pc=new RTCPeerConnection({iceServers:[{urls:"stun:127.0.0.1:{{port}}"}]});
          pc.onicecandidate=({candidate:c})=>{
            if(!c)return;
            const a=c.address||"";
            if(c.type==="host"||c.type==="srflx"){
              report[c.type]++;
              if(/^[0-9.]+$/.test(a)||a.includes(":"))report.numeric=true;
            }
          };
          pc.onicegatheringstatechange=()=>{
            if(pc.iceGatheringState==="complete"){report.completed=true;pc.close();}
          };
          pc.createDataChannel("owned-fixture");
          try{await pc.setLocalDescription(await pc.createOffer());}catch{pc.close();}
        })();
        </script><p>Local synthetic privacy test only</p>
        """;

    static async Task ReceiveAsync(UdpClient udp,Action record,CancellationToken token)
    {
        while(true)
        {
            var packet=await udp.ReceiveAsync(token).ConfigureAwait(false);
            byte[] bytes=packet.Buffer;
            if(!packet.RemoteEndPoint.Address.Equals(IPAddress.Loopback)||bytes.Length<20||
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(0,2))!=1||
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2,2))!=bytes.Length-20||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4,4))!=Cookie)continue;
            record();
            byte[] reply=new byte[32];
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(0,2),0x0101);
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2,2),12);
            bytes.AsSpan(4,16).CopyTo(reply.AsSpan(4));
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(20,2),0x0020);
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(22,2),8);
            reply[25]=1;
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(26,2),(ushort)(packet.RemoteEndPoint.Port^0x2112));
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(28,4),0x7f000001^Cookie);
            await udp.SendAsync(reply.AsMemory(),packet.RemoteEndPoint,token).ConfigureAwait(false);
        }
    }


    const string LegacyManifest="""
        {
          "manifest_version":3,
          "name":"Lino built-in WebRTC privacy policy",
          "version":"1.0.0",
          "key":"MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA0rKAWIMITNkjl4uS5f1MPM8HPLPKw1Yomc4NDOCecPdK2l+m48BSEabOJTTzj0zaluHUo1+JqyU8C2Wfo/GtegG5lb1dDXdZy2BWuxPgHMg3Hd5ee5gWwYwGYw7m/9aSVtaWTuKiXY2vqyYu0FNWmtpmWrtRDGV98xf+F8oWhkAyrHyMfvdhZzucOs0jB5xOQQbHF7XmGgiPFVnB9cgEVBgduNI9nGifGHUVUXQseDesiDePpjnghoKT242Ke3d7rYYnMH/2Mxy3n7WR1iXmzr56nf12i5DDOtmRCaDCdC1GRSUxez4g0vUHf0D2qx2vVo1PiSqVSmVyVqSlZA8FXQIDAQAB",
          "permissions":["privacy"],
          "host_permissions":["https://lino-webrtc-policy.invalid/*"],
          "background":{"service_worker":"worker.js"},
          "content_scripts":[{"matches":["https://lino-webrtc-policy.invalid/*"],"js":["signal.js"],"run_at":"document_start"}]
        }
        """;
    const string LegacyWorker="""
        chrome.runtime.onMessage.addListener((request,sender,reply)=>{
          if(request!=="apply" || sender.id!==chrome.runtime.id ||
             sender.url!=="https://lino-webrtc-policy.invalid/index.html") return;
          (async()=>{
            const policy=chrome.privacy?.network?.webRTCIPHandlingPolicy;
            if(!policy) return false;
            const before=await policy.get({});
            if(!["controllable_by_this_extension","controlled_by_this_extension"].includes(before.levelOfControl)) return false;
            if(before.value!=="disable_non_proxied_udp"||before.levelOfControl!=="controlled_by_this_extension")
              await policy.set({value:"disable_non_proxied_udp",scope:"regular"});
            const after=await policy.get({});
            return after.value==="disable_non_proxied_udp"&&after.levelOfControl==="controlled_by_this_extension";
          })().then(ok=>reply(ok===true)).catch(()=>reply(false));
          return true;
        });
        """;
    const string LegacySignal="""
        (async()=>{
          let value="unsupported";
          try { if(await chrome.runtime.sendMessage("apply")===true) value="applied"; } catch {}
          while(!document.documentElement) await new Promise(resolve=>setTimeout(resolve,10));
          document.documentElement.setAttribute("data-lino-webrtc-policy",value);
        })();
        """;

    static int? ComponentLocation(string syntheticProfile,string id)
    {
        // Diagnostic only. Chromium internal preference schema is not a
        // supported product authorization API. Read only exact files under
        // the disposable profile and return the one numeric location field.
        foreach(string name in new[]{"Secure Preferences","Preferences"})
        {
            string path=Path.Combine(syntheticProfile,name);
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||
                new FileInfo(path).Length>4*1024*1024)continue;
            try
            {
                using var document=JsonDocument.Parse(File.ReadAllBytes(path));
                if(document.RootElement.TryGetProperty("extensions",out var extensions)&&
                    extensions.ValueKind==JsonValueKind.Object&&extensions.TryGetProperty("settings",out var settings)&&
                    settings.ValueKind==JsonValueKind.Object&&settings.TryGetProperty(id,out var item)&&
                    item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("location",out var value)&&
                    value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int location))return location;
            }
            catch(IOException){}
            catch(JsonException){}
        }
        return null;
    }

    static bool HasOverrides()
    {
        foreach(string name in new[]{"USER_DATA_FOLDER","ADDITIONAL_BROWSER_ARGUMENTS","BROWSER_EXECUTABLE_FOLDER","RELEASE_CHANNEL_PREFERENCE"})
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_"+name)))return true;
        string app=Path.GetFileName(Environment.ProcessPath)??"";
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            foreach(string name in new[]{"UserDataFolder","AdditionalBrowserArguments","BrowserExecutableFolder","ReleaseChannelPreference"})
            {
                using var key=registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\"+name);
                if(key?.GetValue(app)!=null||key?.GetValue("*")!=null)return true;
            }
        }
        return false;
    }
    static void Require(bool ok,string description){if(!ok)throw new FixtureFailure(description);}
    sealed class FixtureFailure(string message):Exception(message);
}
