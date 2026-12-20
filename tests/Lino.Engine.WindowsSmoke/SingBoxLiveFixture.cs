using System.Buffers.Binary;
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
    private const int TableOwnerPidListener=3, Inet4=2;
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
            int proxyPort;
            using (var reservation=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                reservation.ExclusiveAddressUse=true;
                reservation.Bind(new IPEndPoint(IPAddress.Loopback,0));
                proxyPort=((IPEndPoint)reservation.LocalEndPoint!).Port;
            }

            int originPort=new Uri(origin.Url).Port;
            // The sole allowed destination is one synthetic host at the test
            // origin's port. Even that request is routed to the owned loopback
            // server, not DNS. The catch-all rejects external/background traffic.
            var config=new {
                log=new { level="warn", timestamp=false },
                inbounds=new[]{new { type="mixed",tag="fixture-in",listen="127.0.0.1",listen_port=proxyPort }},
                outbounds=new[]{new { type="direct",tag="loopback-only" }},
                route=new { rules=new object[]{
                    new { inbound=new[]{"fixture-in"},domain=new[]{SyntheticHost},port=new[]{originPort},
                        action="route",outbound="loopback-only",override_address="127.0.0.1",override_port=originPort },
                    new { action="reject" }
                }}
            };
            string configPath=Path.Combine(directory.FullName,"fixture.json");
            await File.WriteAllBytesAsync(configPath,JsonSerializer.SerializeToUtf8Bytes(config));
            SavedProxyProfile profile;
            using(var input=File.OpenRead(configPath)) profile=SingBoxListenerImport.Read(input,[]).Profiles.Single();

            var start=new ProcessStartInfo(exe){WorkingDirectory=directory.FullName,UseShellExecute=false,
                CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            start.ArgumentList.Add("run");start.ArgumentList.Add("-c");start.ArgumentList.Add(configPath);
            using var child=Process.Start(start)??throw new InvalidOperationException("Could not start the pinned fixture runtime.");
            var errors=child.StandardError.ReadToEndAsync();
            var output=child.StandardOutput.ReadToEndAsync();
            try
            {
                var until=DateTime.UtcNow+StartTimeout;
                while(!child.HasExited && DateTime.UtcNow<until && !OwnsListener(proxyPort,child.Id))
                    await Task.Delay(50);
                if(child.HasExited)
                    throw new InvalidOperationException("Pinned sing-box exited before listening: "+await errors);
                if(!OwnsListener(proxyPort,child.Id))
                    throw new InvalidOperationException("The pinned sing-box PID did not own the expected loopback TCP listener.");
                Console.WriteLine("PASS checksum-pinned sing-box process owns its loopback listener");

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
                    if(!child.HasExited) child.Kill(entireProcessTree:true);
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    await Task.WhenAll(errors,output).WaitAsync(TimeSpan.FromSeconds(5));
                    if (OwnsListener(proxyPort,child.Id))
                        throw new InvalidOperationException("Pinned fixture listener still exists after shutdown.");
                }
            }
            Console.WriteLine("PASS pinned fixture process and listener shut down");
        }
        finally { await DeleteFixtureAsync(directory); }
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
                   Marshal.ReadInt32(table,row+20)==pid) return true;
            return false;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref uint size,[MarshalAs(UnmanagedType.Bool)] bool sort,
        int family,int type,uint reserved);
}
