using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

// One independently runnable native protocol acceptance. Both peers and the
// origin are owned localhost fixtures. No real trust-store changes, external
// origin, DNS lookup of destination, browser profile, or credentials.
internal static class ManagedAdvancedProtocolSmoke
{
    internal const string Switch="--hosted-managed-protocol";
    private const string Workflow="WEP-56/Lino-Windows/.github/workflows/windows-managed-protocol.yml@refs/heads/main";
    internal static int Run(string archive,string name)
    {
        if(!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=Workflow ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="workflow_dispatch")
            throw new InvalidOperationException("Protocol proof requires its dedicated disposable GitHub-hosted Windows workflow.");
        if(!Enum.TryParse<ManagedProtocol>(name,ignoreCase:false,out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException("Expected the exact fixture protocol.");
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            int rc=0;
            try {await CheckAsync(archive,kind);}
            catch(Exception error){Console.Error.WriteLine(error);rc=1;}
            finally {app.Shutdown(rc);}
        };
        return app.Run();
    }

    internal sealed record CanonicalPeer(int Port,string Secret,string Wrong,string Ca,TcpListener Origin,string Host,string Path,string Title);
    internal static async Task CheckAsync(string archive,ManagedProtocol kind,Func<CanonicalPeer,CancellationToken,Task>? canonical=null)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(canonical is null?3:5));
        var token=deadline.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        listener.Start();
        int originPort=((IPEndPoint)listener.LocalEndpoint).Port;
        string marker=Guid.NewGuid().ToString("N"),host=$"lino-protocol-{marker}.invalid";
        string title="Owned native protocol marker "+marker, path="/"+marker;
        bool ss=kind==ManagedProtocol.Shadowsocks;
        bool udp=kind==ManagedProtocol.Hysteria2;
        string secret=(kind is ManagedProtocol.Vless or ManagedProtocol.VMess)?Guid.NewGuid().ToString("D"):Guid.NewGuid().ToString("N");
        string wrong=(kind is ManagedProtocol.Vless or ManagedProtocol.VMess)?Guid.NewGuid().ToString("D"):Guid.NewGuid().ToString("N");
        using var caKey=RSA.Create(2048);
        var now=DateTimeOffset.UtcNow;
        var rootRequest=new CertificateRequest("CN=Lino owned protocol CA "+marker,caKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey,false));
        using var root=rootRequest.CreateSelfSigned(now.AddMinutes(-5),now.AddHours(1));
        using var leafKey=RSA.Create(2048);
        var leafRequest=new CertificateRequest("CN=127.0.0.1",leafKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        leafRequest.CertificateExtensions.Add(san.Build());
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new("1.3.6.1.5.5.7.3.1")},true));
        using var leaf=leafRequest.Create(root,now.AddMinutes(-4),now.AddMinutes(30),RandomNumberGenerator.GetBytes(16));

        int upstreamPort;
        using(var reserve=new Socket(AddressFamily.InterNetwork,udp?SocketType.Dgram:SocketType.Stream,
            udp?ProtocolType.Udp:ProtocolType.Tcp))
        {
            reserve.ExclusiveAddressUse=true;
            reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));
            upstreamPort=((IPEndPoint)reserve.LocalEndPoint!).Port;
        }
        var inbound=new Dictionary<string,object>
        {
            ["type"]=kind.ToString().ToLowerInvariant(),["tag"]="owned-protocol",
            ["listen"]="127.0.0.1",["listen_port"]=upstreamPort
        };
        if(ss)
        {
            inbound["method"]="aes-128-gcm";
            inbound["password"]=secret;
            inbound["network"]="tcp";
        }
        else
        {
            inbound["users"]=kind switch
            {
                ManagedProtocol.Vless => new object[]{new {name="owned",uuid=secret}},
                ManagedProtocol.VMess => new object[]{new {name="owned",uuid=secret,alterId=0}},
                _ => new object[]{new {name="owned",password=secret}}
            };
            inbound["tls"]=new
            {
                enabled=true,certificate=new[]{leaf.ExportCertificatePem(),root.ExportCertificatePem()},
                key=new[]{leafKey.ExportPkcs8PrivateKeyPem()}
            };
        }
        byte[] config=JsonSerializer.SerializeToUtf8Bytes(new
        {
            log=new {level="warn"},
            inbounds=new[]{inbound},
            outbounds=new[]{new {type="direct",tag="owned-origin"}},
            route=new {rules=new object[]{
                new {domain=new[]{host},port=new[]{80,443},action="route",outbound="owned-origin",
                    override_address="127.0.0.1",override_port=originPort},
                new {action="reject"}
            }}
        });
        var directory=Directory.CreateTempSubdirectory("Lino-Protocol-Fixture-");
        try
        {
            string exe=PinnedSingBoxRelease.VerifyAndExtract(archive,directory);
            using var job=OwnedProcessJob.Create();
            var start=new ProcessStartInfo(exe)
            {
                WorkingDirectory=directory.FullName,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            string system=Environment.SystemDirectory;
            start.Environment.Clear();
            start.Environment["SystemRoot"]=Path.GetDirectoryName(system)!;
            start.Environment["WINDIR"]=Path.GetDirectoryName(system)!;
            start.Environment["PATH"]=system;
            start.Environment["TEMP"]=directory.FullName;
            start.Environment["TMP"]=directory.FullName;
            start.ArgumentList.Add("run");start.ArgumentList.Add("-c");start.ArgumentList.Add("stdin");
            using var child=Process.Start(start)??throw new InvalidOperationException("Owned upstream could not start.");
            var drain=Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(Stream.Null),child.StandardError.BaseStream.CopyToAsync(Stream.Null));
            bool enrolled=false;
            try
            {
                job.EnrollChild(child);
                enrolled=true;
                await child.StandardInput.BaseStream.WriteAsync(config,token);
                CryptographicOperations.ZeroMemory(config);
                child.StandardInput.Close();
                using(var ready=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    ready.CancelAfter(TimeSpan.FromSeconds(15));
                    while(true)
                    {
                        ready.Token.ThrowIfCancellationRequested();
                        if(child.HasExited) throw new InvalidOperationException($"Owned {kind} test upstream exited before listening.");
                        if(udp)
                        {
                            if(OwnsUdpListener(upstreamPort,child.Id)) break;
                        }
                        else
                        {
                            try
                            {
                                using var probe=await OwnedLoopbackConnection.ConnectAsync(child,upstreamPort,ready.Token);
                                probe.LingerState=new LingerOption(true,0);
                                break;
                            }
                            catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionRefused) {}
                        }
                        await Task.Delay(50,ready.Token);
                    }
                }

                if(canonical is not null)
                {
                    await canonical(new(upstreamPort,secret,wrong,root.ExportCertificatePem(),listener,host,path,title),token);
                    return;
                }
                var resources=new ResourceDictionary {Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
                Application.Current.Resources.MergedDictionaries.Add(resources);
                var settings=new BrowserSettings {OnboardingComplete=true,Language="en"};
                using var parent=new BrowserProfile(":memory:",settings);
                var owner=new MainWindow(parent);
                owner.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                try
                {
                    using var draft=NewRoute(secret,ss?null:root.ExportCertificatePem(),ss?null:"127.0.0.1");
                    var savedNode=draft.ProtectForReuse("Owned protected "+kind,Guid.NewGuid());
                    var catalog=parent.Store.SaveManagedProxyNodes(parent.Store.LoadManagedProxyNodes(),[savedNode]);
                    var current=parent.Store.LoadManagedProxyNodes().Nodes.Single();
                    if(current!=savedNode) throw new InvalidOperationException("Protected node catalog did not roundtrip.");
                    try
                    {
                        using var copied=ManagedProtocolRoute.OpenSaved(current with {Endpoint="https://127.0.0.1:1"});
                        throw new InvalidOperationException("A copied proxy ciphertext opened for a changed authority.");
                    }
                    catch(CryptographicException) {}
                    // Validate that a now-deleted protected selection cannot
                    // start the actual MainWindow/child, even with a decrypted
                    // in-memory route object from before the deletion.
                    using(var stale=ManagedProtocolRoute.OpenSaved(current))
                    {
                        var removed=parent.Store.SaveManagedProxyNodes(catalog,[]);
                        var staleWindow=await owner.OpenManagedTemporarySpaceAsync(new(stale.Profile,archive,Protocol:stale,SavedNode:current),token);
                        if(staleWindow is not null)
                        {
                            staleWindow.Close();
                            await staleWindow.ManagedTemporaryRetirement.WaitAsync(token);
                            throw new InvalidOperationException("A deleted protected node opened a window.");
                        }
                        catalog=parent.Store.SaveManagedProxyNodes(removed,[savedNode]);
                    }
                    using var positive=ManagedProtocolRoute.OpenSaved(catalog.Nodes.Single());
                    using var positiveStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                    var serve=ServeMarkerAsync(listener,host,path,title,positiveStop.Token);
                    try
                    {
                        await BrowseAsync(owner,positive,$"http://{host}{path}",title,serverTask:serve);
                        await serve.WaitAsync(token);
                    }
                    finally
                    {
                        positiveStop.Cancel();
                        try {await serve;} catch(OperationCanceledException) when(positiveStop.IsCancellationRequested) {}
                    }
                    Console.WriteLine($"PASS actual {kind} managed MainWindow carried its owned origin marker using the protected saved node; changed/deleted node refused.");

                    using var watch=CancellationTokenSource.CreateLinkedTokenSource(token);
                    var unexpected=listener.AcceptTcpClientAsync(watch.Token).AsTask();
                    try
                    {
                        using var invalid=NewRoute(wrong,ss?null:root.ExportCertificatePem(),ss?null:"127.0.0.1");
                        await BrowseAsync(owner,invalid,$"https://{host}/wrong-auth",null,serverTask:null);
                        if(unexpected.IsCompleted) throw new InvalidOperationException("Wrong credentials reached the owned origin.");
                        if(!ss)
                        {
                            using var wrongName=NewRoute(secret,root.ExportCertificatePem(),"wrong-name.invalid");
                            await BrowseAsync(owner,wrongName,$"https://{host}/wrong-name",null,serverTask:null);
                            if(unexpected.IsCompleted) throw new InvalidOperationException("Invalid TLS server name reached the owned origin.");
                            using var unknownCa=NewRoute(secret,null,"127.0.0.1");
                            await BrowseAsync(owner,unknownCa,$"https://{host}/untrusted",null,serverTask:null);
                            if(unexpected.IsCompleted) throw new InvalidOperationException("Untrusted TLS CA reached the owned origin.");
                        }
                    }
                    finally
                    {
                        watch.Cancel();
                        try
                        {
                            using var reached=await unexpected.WaitAsync(TimeSpan.FromSeconds(3));
                            throw new InvalidOperationException("A rejected protocol connection reached the origin.");
                        }
                        catch(OperationCanceledException) when(watch.IsCancellationRequested) {}
                    }
                    Console.WriteLine($"PASS actual {kind} bad credentials{(ss?"":", wrong host and untrusted certificate")} failed without reaching the owned origin.");
                    if(settings.SavedProxies.Count!=0 || !parent.Store.LoadManagedProxyNodes().Nodes.SequenceEqual([savedNode]) || parent.Session.Spaces.Any(space=>parent.Store.GetHistory(space.Id).Count!=0))
                        throw new InvalidOperationException("Session-only route leaked into normal catalog or history.");
                }
                finally
                {
                    owner.Close();
                    Application.Current.Resources.MergedDictionaries.Remove(resources);
                }
            }
            finally
            {
                job.Dispose();
                if(!enrolled && !child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await drain.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(config);
            // The exact child Job has been closed and its process exited above.
            // Windows can retain an executable section briefly after process
            // exit. Retry only this newly created fixture directory; failure
            // after the bounded release delay still fails the acceptance.
            for(int retry=0;;retry++)
            {
                try {directory.Delete(recursive:true);break;}
                catch(Exception error) when(retry<19 && error is IOException or UnauthorizedAccessException)
                {await Task.Delay(200);}
            }
        }

        ManagedProtocolRoute NewRoute(string key,string? ca,string? name)
        {
            using var secure=new SecureString();
            foreach(char c in key) secure.AppendChar(c);
            return new(kind,$"127.0.0.1:{upstreamPort}",name,ss?"aes-128-gcm":null,secure,ca);
        }

        async Task BrowseAsync(MainWindow owner,ManagedProtocolRoute route,string address,string? expectedTitle,Task? serverTask)
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(35));
            MainWindow? window=null;
            bool closed=false;
            try
            {
                window=await owner.OpenManagedTemporarySpaceAsync(new(route.Profile,archive,Protocol:route,SavedNode:route.SavedNodeOrigin),limit.Token)
                    ?? throw new InvalidOperationException("The actual protocol route returned no managed window.");
                window.Closed+=(_,_)=>closed=true;
                if(!window.IsPrivateWindow || window.IsLocalAgentListening || window.ManagedTemporaryPortForFixture is not int port)
                    throw new InvalidOperationException("Protocol route was not an independently owned private window.");
                try {route.RequireFor(route.Profile);throw new InvalidOperationException("One-shot credential remained reusable.");}
                catch(FormatException) {}
                var surface=(TabSurface)window.FindName("Surface");
                var observed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnPage(TabPageState page)
                {
                    if(page.IsLoading) return;
                    if(expectedTitle is not null && page.Url==address && page.Title==expectedTitle)
                        observed.TrySetResult();
                    else if(expectedTitle is null && page.Error is {Length:>0})
                        observed.TrySetResult();
                }
                surface.PageChanged+=OnPage;
                try
                {
                    typeof(MainWindow).GetMethod("OpenUrl",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[address,null]);
                    if(serverTask is not null)
                    {
                        Task first=await Task.WhenAny(observed.Task,serverTask).WaitAsync(limit.Token);
                        if(first==serverTask) await serverTask;
                    }
                    await observed.Task.WaitAsync(limit.Token);
                    if(expectedTitle is null && ((UIElement)window.FindName("ErrorBox")).Visibility!=Visibility.Visible)
                        throw new InvalidOperationException("Rejected protocol route did not produce visible native navigation error.");
                }
                finally {surface.PageChanged-=OnPage;}
                window.Close();
                await window.ManagedTemporaryRetirement.WaitAsync(limit.Token);
                using var connection=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try {await connection.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),limit.Token);}
                catch(SocketException error) when(error.SocketErrorCode==SocketError.ConnectionRefused) {return;}
                throw new InvalidOperationException("Managed protocol frontend did not retire.");
            }
            finally
            {
                if(window is not null && !closed) window.Close();
                if(window is not null) await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
            }
        }
    }

    internal static async Task ServeMarkerAsync(TcpListener listener,string host,string path,string title,CancellationToken token)
    {
        using var client=await listener.AcceptTcpClientAsync(token);
        using var stream=client.GetStream();
        byte[] header=new byte[8192];
        string? value=null;
        for(int n=1;n<=header.Length;n++)
        {
            await stream.ReadExactlyAsync(header.AsMemory(n-1,1),token);
            if(n>=4 && header.AsSpan(n-4,4).SequenceEqual("\r\n\r\n"u8)) {value=Encoding.ASCII.GetString(header,0,n);break;}
        }
        if(value is null || !value.StartsWith("GET "+path+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
            !value.Contains("Host: "+host+"\r\n",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected owned protocol origin request.");
        string body=$"<html><title>{title}</title><link rel=\"icon\" href=\"data:,\"></html>";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),token);
    }

    // MIB_UDPROW_OWNER_PID: listen IPv4 address, port (network order), owning PID.
    private static bool OwnsUdpListener(int port,int pid)
    {
        int bytes=0;
        uint rc=GetExtendedUdpTable(IntPtr.Zero,ref bytes,false,2,1,0);
        if(rc!=122 || bytes is <4 or >4*1024*1024) return false;
        IntPtr p=Marshal.AllocHGlobal(bytes);
        try
        {
            rc=GetExtendedUdpTable(p,ref bytes,false,2,1,0);
            if(rc!=0) return false;
            int rows=Marshal.ReadInt32(p);
            if(rows<0 || rows>(bytes-4)/12) return false;
            int matches=0;
            for(int i=0;i<rows;i++)
            {
                int offset=4+i*12;
                if(Marshal.ReadInt32(p,offset)==0x0100007f &&
                    BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt32(p,offset+4))==port &&
                    Marshal.ReadInt32(p,offset+8)==pid) matches++;
            }
            return matches==1;
        }
        finally {Marshal.FreeHGlobal(p);}
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table,ref int size,bool order,int family,int tableClass,uint reserved);
}
