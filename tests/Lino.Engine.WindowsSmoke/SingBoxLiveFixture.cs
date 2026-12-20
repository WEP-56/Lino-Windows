using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Win32.SafeHandles;

namespace Lino.Engine.WindowsSmoke;

// Explicit disposable Windows test only; never reachable from the app.
internal static class SingBoxLiveFixture
{
    private const string AssetRoot="sing-box-1.14.7-windows-amd64/";
    private const string AssetSha256="61b1041bf371c8c275fca15987419110a1a4f4fae3221d89b40c6b4b84cb9924";
    private const string SyntheticHost="lino-sing-box-fixture.invalid";
    private const string Space="sing-box-disposable";
    private const string Tab="sing-box-probe";
    private const string BlockedTab="sing-box-reject";
    private const int TableOwnerPidListener=3, TableOwnerPidAll=5, TcpEstablished=5, Inet4=2;
    private const uint InsufficientBuffer=122;
    private static readonly TimeSpan StartTimeout=TimeSpan.FromSeconds(12);

    internal static async Task RunAsync(TabSurface surface,Fixture origin,string archivePath)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive || RuntimeInformation.OSArchitecture!=Architecture.X64)
            throw new InvalidOperationException("Requires a disposable, interactive Windows x64 session with Evergreen WebView2.");

        var directory=Directory.CreateTempSubdirectory("Lino-SingBox-Fixture-");
        try
        {
            // Verify and extract from the same read-only, write-denying handle.
            string exe;
            using (var file=File.Open(archivePath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (file.Length>40_000_000 || !Convert.ToHexString(SHA256.HashData(file)).Equals(AssetSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The official pinned sing-box Windows x64 archive SHA-256 did not match.");
                file.Position=0;
                using var zip=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true);
                exe=ExtractExact(zip,directory.FullName,"sing-box.exe",84_000_000);
                ExtractExact(zip,directory.FullName,"libcronet.dll",10_500_000);
            }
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

            using var job=CreateKillOnCloseJob();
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
                if(!AssignProcessToJobObject(job,child.SafeHandle))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "Could not assign the pinned fixture child to its Windows Job before providing config; this runner may restrict nested Jobs.");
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
                    var proof=await ProbeConnectorAsync(child,guardPort,ReadOnlyMemory<byte>.Empty,ready.Token);
                    if(!proof.Allowed || proof.Owner!=child.Id)
                        throw new InvalidOperationException("The connector rejected the expected live child.");
                }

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
        }
        finally { await DeleteFixtureAsync(directory); }
    }

    private static SafeFileHandle CreateKillOnCloseJob()
    {
        var job=CreateJobObjectW(IntPtr.Zero,null);
        if(job.IsInvalid)
        {
            int error=Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error,"Could not create the owned fixture Job.");
        }
        var limits=new JobExtendedLimits { Basic=new JobBasicLimits { Flags=0x2000 } }; // KILL_ON_JOB_CLOSE
        if(SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<JobExtendedLimits>())) return job;
        int setError=Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(setError,"Could not configure kill-on-close for the owned fixture Job.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimits
    {
        public JobBasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,string? name);

    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref JobExtendedLimits limits,uint length);

    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);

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

    private static string ExtractExact(ZipArchive archive,string directory,string name,long maximumBytes)
    {
        var entry=archive.GetEntry(AssetRoot+name)??throw new InvalidDataException("Pinned archive layout changed.");
        if(entry.Length<1 || entry.Length>maximumBytes)throw new InvalidDataException("Pinned archive entry size is invalid.");
        string path=Path.Combine(directory,name);
        using var input=entry.Open();
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        input.CopyTo(output);
        if(output.Length!=entry.Length)throw new InvalidDataException("Pinned archive entry length did not match.");
        return path;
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
        int clientPort=((IPEndPoint)client.LocalEndPoint!).Port;
        int? owner;
        // Observe the connected peer's tuple, even when the expected process
        // is dead, so the negative control cannot pass without actual reuse.
        while((owner=LoopbackOwner(TableOwnerPidAll,port,clientPort)) is null)
            await Task.Delay(25,cancellationToken);
        if(owner.Value!=expected.Id || expected.HasExited) return (false,owner.Value);
        if(!probe.IsEmpty) await client.SendAsync(probe,SocketFlags.None,cancellationToken);
        return (true,owner.Value);
    }

    private static bool OwnsListener(int port,int pid) => LoopbackOwner(TableOwnerPidListener,port)==pid;

    private static int? LoopbackOwner(int tableClass,int port,int? peerPort=null)
    {
        uint size=0;
        if(GetExtendedTcpTable(IntPtr.Zero,ref size,false,Inet4,tableClass,0)!=InsufficientBuffer ||
            size<4 || size>4*1024*1024) return null;
        var table=Marshal.AllocHGlobal((int)size);
        try
        {
            if(GetExtendedTcpTable(table,ref size,false,Inet4,tableClass,0)!=0)return null;
            // MIB_TCPTABLE_OWNER_PID contains a count and 24-byte IPv4 rows.
            int rows=Marshal.ReadInt32(table);
            if(rows<0 || rows>(size-4)/24) return null;
            for(int row=4,i=0;i<rows;i++,row+=24)
                if(Marshal.ReadInt32(table,row+4)==0x0100007f &&
                   BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(table,row+8))==port &&
                   (peerPort is null ||
                    (Marshal.ReadInt32(table,row)==TcpEstablished &&
                     Marshal.ReadInt32(table,row+12)==0x0100007f &&
                     BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(table,row+16))==peerPort.Value)))
                    return Marshal.ReadInt32(table,row+20);
            return null;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref uint size,[MarshalAs(UnmanagedType.Bool)] bool sort,
        int family,int type,uint reserved);
}
