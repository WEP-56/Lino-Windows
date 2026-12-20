using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

// Explicit disposable Windows test only; never reachable from the app.
internal static class SingBoxLiveFixture
{
    private const string SyntheticHost="lino-sing-box-fixture.invalid";
    private const string Space="sing-box-disposable";
    private const string Tab="sing-box-probe";
    private const string BlockedTab="sing-box-reject";
    private const int TableOwnerPidListener=3, Inet4=2;
    private const uint InsufficientBuffer=122;
    private static readonly TimeSpan StartTimeout=TimeSpan.FromSeconds(12);

    internal static async Task RunAsync(TabSurface surface,Fixture origin,string archivePath)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.OSArchitecture!=Architecture.X64)
            throw new InvalidOperationException("Requires a disposable, interactive Windows x64 session with Evergreen WebView2.");

        CheckManagedConfig();
        CheckManagedTwoHopConfig();
        var directory=Directory.CreateTempSubdirectory("Lino-SingBox-Fixture-");
        try
        {
            string exe=PinnedSingBoxRelease.VerifyAndExtract(archivePath,directory);
            PinnedSingBoxLeaseSmoke.Run(archivePath,directory);
            int proxyPort, guardPort;
            using (var proxyReservation=ReserveLoopback())
            using (var guardReservation=ReserveLoopback())
            {
                proxyPort=((IPEndPoint)proxyReservation.LocalEndPoint!).Port;
                guardPort=((IPEndPoint)guardReservation.LocalEndPoint!).Port;
            }

            int originPort=new Uri(origin.Url).Port;
            // The sole allowed destination is one synthetic host at the test
            // origin's port. Even that request is routed to the owned loopback
            // server, not DNS. The catch-all rejects external/background traffic.
            var config=new {
                log=new { level="warn", timestamp=false },
                inbounds=new[]{
                    new { type="mixed",tag="fixture-in",listen="127.0.0.1",listen_port=proxyPort },
                    new { type="mixed",tag="guard-in",listen="127.0.0.1",listen_port=guardPort }
                },
                outbounds=new[]{new { type="direct",tag="loopback-only" }},
                route=new { rules=new object[]{
                    new { inbound=new[]{"fixture-in"},domain=new[]{SyntheticHost},port=new[]{originPort},
                        action="route",outbound="loopback-only",override_address="127.0.0.1",override_port=originPort },
                    new { action="reject" }
                }}
            };
            byte[] configBytes=JsonSerializer.SerializeToUtf8Bytes(config);
            SavedProxyProfile profile;
            using(var input=new MemoryStream(configBytes,writable:false))
                profile=SingBoxListenerImport.Read(input,[]).Profiles.Single(p=>new Uri(p.Endpoint).Port==proxyPort);

            using var job=OwnedProcessJob.Create();
            var start=new ProcessStartInfo(exe){WorkingDirectory=directory.FullName,UseShellExecute=false,
                CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,RedirectStandardInput=true,
                StandardInputEncoding=new System.Text.UTF8Encoding(false)};
            // In the pinned source, "-c stdin" reads to EOF before parsing or starting listeners.
            start.ArgumentList.Add("run");start.ArgumentList.Add("-c");start.ArgumentList.Add("stdin");
            using var child=Process.Start(start)??throw new InvalidOperationException("Could not start the pinned fixture runtime.");
            var errors=child.StandardError.ReadToEndAsync();
            var output=child.StandardOutput.ReadToEndAsync();
            bool enrolled=false, routingProven=false;
            try
            {
                job.EnrollChild(child);
                enrolled=true;
                using(var inputTimeout=new CancellationTokenSource(StartTimeout))
                    await child.StandardInput.BaseStream.WriteAsync(configBytes.AsMemory(),inputTimeout.Token);
                child.StandardInput.Close();
                var until=DateTime.UtcNow+StartTimeout;
                while(!child.HasExited && DateTime.UtcNow<until &&
                      (!OwnsListener(proxyPort,child.Id) || !OwnsListener(guardPort,child.Id)))
                    await Task.Delay(50);
                if(child.HasExited)
                    throw new InvalidOperationException("Pinned sing-box exited before listening: "+await errors);
                if(!OwnsListener(proxyPort,child.Id) || !OwnsListener(guardPort,child.Id))
                    throw new InvalidOperationException("The pinned sing-box PID did not own both loopback TCP listeners.");
                Console.WriteLine("PASS checksum-pinned sing-box process owns its loopback listener");

                // Positive control: demand the exact established server-side row,
                // not merely a listener at the expected address.
                using (var ready=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    using var verified=await OwnedLoopbackConnection.ConnectAsync(child,guardPort,ready.Token);
                    // Byte-free positive check: an abortive close avoids TIME_WAIT on the guard port.
                    verified.LingerState=new LingerOption(true,0);
                }
                await OwnedConnectorSmoke.VerifyWrongPeerAsync(child);

                var prefs=new Dictionary<string,string>{{SavedProxyProfiles.Preference,profile.Id.ToString()}};
                surface.ProxyForSpace=id=>id==Space?SavedProxyProfiles.Resolve(prefs,[profile]):null;
                string url=$"http://{SyntheticHost}:{originPort}/seed";
                await Probe(surface,Tab,url,p=>!p.IsLoading&&p.Url==url&&p.Error==null&&p.Title=="seed");
                if(child.HasExited || !OwnsListener(proxyPort,child.Id))
                    throw new InvalidOperationException("The pinned listener was lost during WebView2 navigation.");
                Console.WriteLine("PASS imported route reached the synthetic origin through actual sing-box and WebView2");

                string rejected=$"http://lino-sing-box-denied.invalid:{originPort}/seed";
                await Probe(surface,BlockedTab,rejected,p=>!p.IsLoading&&!string.IsNullOrEmpty(p.Error));
                Console.WriteLine("PASS catch-all denied a non-fixture destination");
                routingProven=true;
            }
            finally
            {
                try
                {
                    surface.CloseTab(Tab);
                    surface.CloseTab(BlockedTab);
                    surface.ProxyForSpace=null;
                }
                finally
                {
                    bool liveAtClose=!child.HasExited;
                    job.Dispose(); // Only the fixture owns this unnamed, non-inheritable handle.
                    try
                    {
                        if(routingProven && !liveAtClose)
                            throw new InvalidOperationException("The pinned fixture child exited before the Job was closed.");
                        if(!enrolled && liveAtClose) child.Kill();
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    catch
                    {
                        // Do not let a cleanup fallback turn a failed Job check into a pass.
                        if(!child.HasExited) child.Kill();
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        throw;
                    }
                    await Task.WhenAll(errors,output).WaitAsync(TimeSpan.FromSeconds(5));
                    if (OwnsListener(proxyPort,child.Id) || OwnsListener(guardPort,child.Id))
                        throw new InvalidOperationException("Pinned fixture listener still exists after shutdown.");
                }
            }
            Console.WriteLine("PASS closing the fixture Job terminated the live pinned process and released both listeners");
            await VerifyReplacementAsync(child,guardPort);
            await ManagedConfigRouteSmoke.RunAsync(exe);
            await ManagedConfigRouteSmoke.RunTwoHopAsync(exe);
            await ManagedConfigRouteSmoke.RunSocks5Async(exe);
            await ManagedConfigRouteSmoke.RunWebViewFrontendAsync(archivePath);
            await ManagedConfigRouteSmoke.RunPinnedLaunchAsync(archivePath);
            await ManagedTemporarySpaceWindowSmoke.RunAsync(archivePath);
            await ManagedPersistentProfileSmoke.RunAsync(archivePath,origin);
            await ManagedPersistentProfileSmoke.RunMainWindowAsync(archivePath,origin,System.Windows.Window.GetWindow(surface) ?? throw new InvalidOperationException("No owned fixture host."));
            await ManagedConfigRouteSmoke.RunMutualTlsAsync(exe);
            await ManagedConfigRouteSmoke.RunHttpUpstreamAuthAsync(exe);
            await ManagedConfigRouteSmoke.RunHttpsUpstreamAuthAsync(exe);
        }
        finally { await DeleteFixtureAsync(directory); }
    }

    private static void CheckManagedTwoHopConfig()
    {
        const int ingress=29150;
        var entry=new SavedProxyProfile(Guid.NewGuid(),"First","socks5://127.0.0.1:29151");
        var exit=new SavedProxyProfile(Guid.NewGuid(),"Second","https://127.0.0.1:29152");
        using var document=JsonDocument.Parse(ManagedSingBoxConfig.Build(entry,exit,ingress));
        var root=document.RootElement;
        var hops=root.GetProperty("outbounds").EnumerateArray().ToArray();
        var route=root.GetProperty("route");
        var listen=root.GetProperty("inbounds").EnumerateArray().Single();
        if(hops.Length!=2 ||
           listen.GetProperty("listen").GetString()!="127.0.0.1" ||
           listen.GetProperty("listen_port").GetInt32()!=ingress ||
           route.EnumerateObject().Count()!=1 ||
           route.GetProperty("final").GetString()!=hops[1].GetProperty("tag").GetString() ||
           hops[1].GetProperty("detour").GetString()!=hops[0].GetProperty("tag").GetString() ||
           hops[0].TryGetProperty("detour",out _) ||
           hops[0].GetProperty("server_port").GetInt32()!=29151 ||
           hops[1].GetProperty("server_port").GetInt32()!=29152 ||
           hops[0].GetProperty("type").GetString()!="socks" ||
           hops[0].GetProperty("version").GetString()!="5" ||
           hops[0].GetProperty("network").GetString()!="tcp" ||
           hops[1].GetProperty("type").GetString()!="http" ||
           hops[1].GetProperty("tls").EnumerateObject().Count()!=1 ||
           !hops[1].GetProperty("tls").GetProperty("enabled").GetBoolean())
            throw new InvalidOperationException("Managed chain must select the strict-TLS exit through only the specified first hop.");

        foreach(var (first,second) in new[]{
            (entry,entry),
            (entry,exit with { Id=entry.Id }),
            (entry,exit with { Endpoint="http://127.0.0.1:29151" }),
            (entry,exit with { Endpoint="http://[::ffff:127.0.0.1]:29151" }),
            (entry with { Endpoint="http://127.0.0.1:29150" },exit),
            (entry,exit with { Endpoint="https://proxy.example.test:29150" }),
            (entry,exit with { Endpoint="http://user:pass@127.0.0.1:29152" })
        })
        {
            try { _=ManagedSingBoxConfig.Build(first,second,ingress); }
            catch(FormatException) { continue; }
            throw new InvalidOperationException("Managed chain unexpectedly accepted a duplicate, invalid or self-looping hop.");
        }
        Console.WriteLine("PASS typed two-hop managed config selects the exit through the first hop and rejects duplicate/self-looping hops");
    }

    private static void CheckManagedConfig()
    {
        const int ingress=29150;
        foreach(var (endpoint,type,host,port,https,socks) in new[]{
            ("http://127.0.0.1:29151","http","127.0.0.1",29151,false,false),
            ("https://proxy.example.test","http","proxy.example.test",443,true,false),
            ("socks5://[::1]:29152","socks","::1",29152,false,true)
        })
        {
            using var document=JsonDocument.Parse(ManagedSingBoxConfig.Build(new(Guid.NewGuid(),"Owned fixture",endpoint),ingress));
            var root=document.RootElement;
            var incoming=root.GetProperty("inbounds").EnumerateArray().Single();
            var outgoing=root.GetProperty("outbounds").EnumerateArray().Single();
            if(root.EnumerateObject().Count()!=4 ||
               incoming.EnumerateObject().Count()!=4 ||
               incoming.GetProperty("type").GetString()!="http" ||
               incoming.GetProperty("listen").GetString()!="127.0.0.1" ||
               incoming.GetProperty("listen_port").GetInt32()!=ingress ||
               outgoing.EnumerateObject().Count()!=4+(https?1:0)+(socks?2:0) ||
               outgoing.GetProperty("type").GetString()!=type ||
               outgoing.GetProperty("server").GetString()!=host ||
               outgoing.GetProperty("server_port").GetInt32()!=port ||
               root.GetProperty("route").GetProperty("final").GetString()!=outgoing.GetProperty("tag").GetString())
                throw new InvalidOperationException("Managed config must expose only loopback HTTP and a single explicit standard upstream.");
            if(https)
            {
                var tls=outgoing.GetProperty("tls");
                if(tls.EnumerateObject().Count()!=1 || !tls.GetProperty("enabled").GetBoolean())
                    throw new InvalidOperationException("Managed HTTPS must enable TLS without overriding normal verification.");
            }
            if(socks && (outgoing.GetProperty("version").GetString()!="5" || outgoing.GetProperty("network").GetString()!="tcp"))
                throw new InvalidOperationException("Managed SOCKS must use SOCKS5 over TCP.");
        }
        foreach(string invalid in new[]{
            "http://127.0.0.1:29150","http://proxy.example.test:29150","http://127.0.0.1:0",
            "http://user:pass@127.0.0.1:29151","http://0.0.0.0:29151","socks5://[::]:29151",
            "http://127.0.0.1:29151/config","file://localhost:29151"
        })
        {
            try { _=ManagedSingBoxConfig.Build(new(Guid.NewGuid(),"Rejected fixture",invalid),ingress); }
            catch(FormatException) { continue; }
            throw new InvalidOperationException("Managed config unexpectedly accepted an invalid or self-looping upstream.");
        }
        foreach(int invalid in new[]{0,65536})
        {
            try { _=ManagedSingBoxConfig.Build(new(Guid.NewGuid(),"Owned fixture","http://127.0.0.1:29151"),invalid); }
            catch(ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException("Managed config unexpectedly accepted an invalid ingress port.");
        }
        Console.WriteLine("PASS typed managed config has one explicit standard upstream and rejects invalid/self-looping endpoints");
    }

    private static async Task DeleteFixtureAsync(DirectoryInfo directory)
    {
        // Windows may briefly retain an executable mapping after process exit.
        // Retry only this owned temporary directory; persistent failures still fail CI.
        for (int attempt=0;;attempt++)
        {
            try { directory.Delete(recursive:true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (attempt<19 && ex is (IOException or UnauthorizedAccessException))
            {
                await Task.Delay(250);
            }
        }
    }

    private static async Task Probe(TabSurface surface,string id,string address,Func<TabPageState,bool> finished)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Page(TabPageState state) { if(state.TabId==id&&finished(state))completion.TrySetResult(); }
        surface.PageChanged+=Page;
        try { await surface.ShowAsync(Space,id,address).WaitAsync(TimeSpan.FromSeconds(30));
              await completion.Task.WaitAsync(TimeSpan.FromSeconds(25)); }
        finally { surface.PageChanged-=Page; }
    }

    private static Socket ReserveLoopback()
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            socket.ExclusiveAddressUse=true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private static async Task VerifyReplacementAsync(Process child,int port)
    {
        // Ownership has changed to the fixture host PID, not another thread
        // belonging to the child. Reuse the separate, unused browser guard port.
        var replacement=new TcpListener(IPAddress.Loopback,port) { ExclusiveAddressUse=true };
        try
        {
            replacement.Start();
            using var time=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var attempt=ProbeConnectorAsync(child,port,"GET /seed HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray(),time.Token);
            using var accepted=await replacement.AcceptTcpClientAsync(time.Token);
            var proof=await attempt;
            var bytes=new byte[1];
            int received=await accepted.Client.ReceiveAsync(bytes.AsMemory(),SocketFlags.None,time.Token);
            if(proof.Allowed || proof.Owner!=Environment.ProcessId || received!=0)
                throw new InvalidOperationException("A different PID acquired the backend port; the connector must reject it and send zero bytes.");
            Console.WriteLine("PASS the reused loopback port has a different established owner; refused before any request bytes");
        }
        finally { replacement.Stop(); }
    }

    private static async Task<(bool Allowed,int Owner)> ProbeConnectorAsync(Process expected,int port,
        ReadOnlyMemory<byte> probe,CancellationToken cancellationToken)
    {
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        // The byte-free positive control uses an abortive close to avoid leaving
        // TIME_WAIT on the guard listener before the deliberate rebind.
        if(probe.IsEmpty) client.LingerState=new LingerOption(true,0);
        await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),cancellationToken);
        int? owner;
        // Observe the connected peer's tuple, even when the expected process
        // is dead, so the negative control cannot pass without actual reuse.
        while((owner=LoopbackTcpOwner.TryGetPeerProcessId(client)) is null)
            await Task.Delay(25,cancellationToken);
        if(owner.Value!=expected.Id || expected.HasExited) return (false,owner.Value);
        if(!probe.IsEmpty) await client.SendAsync(probe,SocketFlags.None,cancellationToken);
        return (true,owner.Value);
    }

    private static bool OwnsListener(int port,int pid)
    {
        uint size=0;
        if(GetExtendedTcpTable(IntPtr.Zero,ref size,false,Inet4,TableOwnerPidListener,0)!=InsufficientBuffer ||
            size<4 || size>4*1024*1024) return false;
        var table=Marshal.AllocHGlobal((int)size);
        try
        {
            if(GetExtendedTcpTable(table,ref size,false,Inet4,TableOwnerPidListener,0)!=0)return false;
            // MIB_TCPTABLE_OWNER_PID contains a count and 24-byte IPv4 rows.
            int rows=Marshal.ReadInt32(table);
            if(rows<0 || rows>(size-4)/24) return false;
            for(int row=4,i=0;i<rows;i++,row+=24)
                if(Marshal.ReadInt32(table,row+4)==0x0100007f &&
                   BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(table,row+8))==port &&
                   Marshal.ReadInt32(table,row+20)==pid)
                    return true;
            return false;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref uint size,[MarshalAs(UnmanagedType.Bool)] bool sort,
        int family,int type,uint reserved);
}
