using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    internal const string HostedHttpsTrustSwitch="--hosted-managed-https-trust";

    internal static int RunHostedHttpsTrust(string archive)
    {
        try
        {
            RequireHostedHttpsTrustRunner();
            Console.WriteLine("Hosted HTTPS phase: guarded test process entered; starting WPF dispatcher.");
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async (_,_)=>{
                int result=0;
                try { await CheckHostedHttpsTrustAsync(archive); }
                catch(Exception error){ Console.Error.WriteLine(error); result=1; }
                finally {app.Shutdown(result);}
            };
            return app.Run();
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    private static void RequireHostedHttpsTrustRunner()
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64 ||
           !Environment.UserInteractive || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("LINO_HOSTED_HTTPS_TRUST")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="workflow_dispatch" ||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
           Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
               "WEP-56/Lino-Windows/.github/workflows/windows-managed-https-trust.yml@refs/heads/main")
            throw new InvalidOperationException("This test requires its dedicated disposable GitHub-hosted Windows job.");
        foreach(string setting in new[]{"SSL_CERT_FILE","SSL_CERT_DIR","GODEBUG","HTTPS_PROXY","HTTP_PROXY","ALL_PROXY"})
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(setting)))
                throw new InvalidOperationException("A native environment override would invalidate this default trust test.");
    }

    private static async Task CheckHostedHttpsTrustAsync(string archive)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(105));
        var token=deadline.Token;
        Console.WriteLine("Hosted HTTPS phase: generate synthetic certificates and create a memory-only owner.");
        var generated=ManagedConfigRouteSmoke.CreateFixtureHttpsCertificates();
        using var root=generated.Root;
        using var leaf=generated.Leaf;
        using var profile=new BrowserProfile(":memory:",new BrowserSettings{OnboardingComplete=true,Language="en"});
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        });
        var owner=new MainWindow(profile);
        var serverCertificate=SslStreamCertificateContext.Create(leaf,new X509Certificate2Collection{root},offline:true);
        try
        {
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            RequireHostedHttpsTrustRunner();
            if(root.HasPrivateKey) throw new InvalidOperationException("Only the generated public CA may be installed.");
            byte[] publicDer=root.RawData;
            var temporary=Directory.CreateTempSubdirectory("Lino-HostedHttpsPublicCa-");
            string publicFile=Path.Combine(temporary.FullName,"synthetic-public-ca.cer");
            try
            {
                await File.WriteAllBytesAsync(publicFile,publicDer,token);
                Console.WriteLine("Hosted HTTPS phase: verify this exact synthetic CA was absent from CurrentUser Root.");
                if(await CountOwnedRootsAsync(root.Thumbprint,publicDer)!=0)
                    throw new InvalidOperationException("Synthetic CA already exists; no trust changes were made.");
                try
                {
                    Console.WriteLine("Hosted HTTPS phase: add exact public CA with bounded CurrentUser certutil.");
                    await RunHostedCertutilAsync("-addstore",publicFile);
                    if(await CountOwnedRootsAsync(root.Thumbprint,publicDer)!=1)
                        throw new InvalidOperationException("Could not verify the exact synthetic CA in the hosted account.");
                    Console.WriteLine("Hosted HTTPS phase: start real managed window with default trust.");
                    await VerifyHostedHttpsWindowAsync(owner,profile,archive,serverCertificate,expectedTrusted:true,token);
                }
                finally
                {
                    Console.WriteLine("Hosted HTTPS phase: remove the exact temporary CA and verify absence.");
                    if(await CountOwnedRootsAsync(root.Thumbprint,publicDer)!=0)
                        await RunHostedCertutilAsync("-delstore",root.Thumbprint);
                    if(await CountOwnedRootsAsync(root.Thumbprint,publicDer)!=0)
                        throw new InvalidOperationException("The hosted smoke could not remove its exact temporary CA.");
                }
            }
            finally
            {
                File.Delete(publicFile);
                Directory.Delete(temporary.FullName);
            }
            // A new helper/session must not retain trust after the public root is removed.
            Console.WriteLine("Hosted HTTPS phase: fresh managed window must reject removed CA.");
            await VerifyHostedHttpsWindowAsync(owner,profile,archive,serverCertificate,expectedTrusted:false,token);
            Console.WriteLine("PASS verified actual pinned HTTPS upstream with default Windows trust, exact temporary CA removal, and rejection by a fresh managed window after removal");
        }
        finally {owner.Close();}
    }

    private static Task<int> CountOwnedRootsAsync(string thumbprint,byte[] publicDer) =>
        Task.Run(()=>{
            RequireHostedHttpsTrustRunner();
            using var store=new X509Store(StoreName.Root,StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
            var matches=store.Certificates.Find(X509FindType.FindByThumbprint,thumbprint,validOnly:false);
            try
            {
                if(matches.Cast<X509Certificate2>().Any(certificate=>!certificate.RawData.AsSpan().SequenceEqual(publicDer)))
                    throw new InvalidOperationException("A conflicting hosted trust entry was present; refusing to mutate it.");
                return matches.Count;
            }
            finally {foreach(var certificate in matches)certificate.Dispose();}
        }).WaitAsync(TimeSpan.FromSeconds(8));

    private static async Task RunHostedCertutilAsync(string operation,string exactArgument)
    {
        RequireHostedHttpsTrustRunner();
        if(operation is not ("-addstore" or "-delstore"))throw new ArgumentException("Unsupported test store operation.");
        // Separately owned stock Windows utility. Never queue store mutations
        // on a thread that can outlive the timeout and race exact cleanup.
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"certutil.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true
        };
        start.ArgumentList.Add("-user");
        if(operation=="-addstore")start.ArgumentList.Add("-f");
        start.ArgumentList.Add(operation);
        start.ArgumentList.Add("Root");
        start.ArgumentList.Add(exactArgument);
        using var child=Process.Start(start)??throw new InvalidOperationException("Could not start hosted certutil.");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { await child.WaitForExitAsync(limit.Token); }
        catch(OperationCanceledException) when(limit.IsCancellationRequested)
        {
            if(!child.HasExited)
            {
                try {child.Kill();}
                catch(InvalidOperationException) when(child.HasExited){}
            }
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            throw new TimeoutException($"Hosted CurrentUser Root {operation} did not complete without interaction.");
        }
        if(child.ExitCode!=0)
            throw new InvalidOperationException($"Hosted CurrentUser Root {operation} returned exit code {child.ExitCode}.");
    }

    private static async Task VerifyHostedHttpsWindowAsync(MainWindow owner,BrowserProfile profile,string archive,
        SslStreamCertificateContext certificate,bool expectedTrusted,CancellationToken token)
    {
        using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        upstream.Start();
        string nonce=Guid.NewGuid().ToString("N");
        string host="lino-owned-trust-"+nonce+".invalid";
        var destination=new Uri("http://"+host+"/marker/"+nonce);
        const string title="Owned system-trusted HTTPS upstream marker";
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned hosted HTTPS upstream",$"https://{upstream.LocalEndpoint}");
        string user="fixture-"+nonce,password=Guid.NewGuid().ToString("N");
        using var secret=new SecureString();
        foreach(char value in password)secret.AppendChar(value);
        using var credentials=new ManagedUpstreamCredentials(route,user,secret);
        byte[] auth=Encoding.ASCII.GetBytes(user+":"+password);
        string expectedAuthorization;
        try {expectedAuthorization="Basic "+Convert.ToBase64String(auth);}
        finally {CryptographicOperations.ZeroMemory(auth);}

        profile.Settings.SavedProxies.Add(route);
        MainWindow? managed=null;
        bool closed=false;
        using var serveDeadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? server=null;
        try
        {
            Console.WriteLine("Hosted HTTPS phase: launch pinned helper and attach managed Temporary Space.");
            managed=await owner.OpenManagedTemporarySpaceAsync(new(route,archive,credentials),token)
                ?? throw new InvalidOperationException("The actual managed HTTPS Temporary Space did not open.");
            managed.Closed+=(_,_)=>closed=true;
            if(!managed.IsPrivateWindow || managed.IsLocalAgentListening || upstream.Pending())
                throw new InvalidOperationException("Hosted HTTPS managed startup unexpectedly exposed a session or opened an upstream connection.");
            try {credentials.RequireFor(route);throw new InvalidOperationException("Startup did not consume the synthetic credential.");}
            catch(FormatException){}

            var surface=(TabSurface)managed.FindName("Surface");
            var page=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(TabPageState state)
            {
                if(state.IsLoading)return;
                if(state.Url==destination.AbsoluteUri && state.Title==title) page.TrySetResult(true);
                else if(state.Error is {Length:>0}) page.TrySetResult(false);
            }
            server=ServeHostedHttpsAsync(upstream,certificate,destination,title,expectedAuthorization,expectedTrusted,serveDeadline.Token);
            surface.PageChanged+=Observe;
            try
            {
                Console.WriteLine("Hosted HTTPS phase: first synthetic tab, TLS/authentication and marker assertion.");
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(managed,[destination.AbsoluteUri,null]);
                await (await Task.WhenAny(server,page.Task).WaitAsync(token));
                await Task.WhenAll(server,page.Task).WaitAsync(token);
                if(await page.Task!=expectedTrusted)
                    throw new InvalidOperationException("The managed browser marker did not match the expected system trust outcome.");
            }
            finally {surface.PageChanged-=Observe;}
            int front=managed.ManagedTemporaryPortForFixture??throw new InvalidOperationException("The managed front was not reserved.");
            managed.Close();
            await managed.ManagedTemporaryRetirement.WaitAsync(token);
            await RequirePortClosedAsync(front,token);
            if(profile.Settings.SavedProxies.Single()!=route || profile.Session.Spaces.Single().Tabs.Count!=0 ||
               profile.Store.GetHistory(profile.Session.Spaces.Single().Id).Count!=0)
                throw new InvalidOperationException("The managed HTTPS test unexpectedly modified its synthetic owner.");
        }
        finally
        {
            try
            {
                if(managed is not null)
                {
                    try {if(!closed)managed.Close();}
                    finally {await managed.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));}
                }
            }
            finally
            {
                serveDeadline.Cancel();
                try {if(server is not null) await WebViewFrontendGateSmoke.DrainServerAsync(server,serveDeadline.Token);}
                finally {profile.Settings.SavedProxies.Remove(route);}
            }
        }
    }

    private static async Task ServeHostedHttpsAsync(TcpListener upstream,SslStreamCertificateContext certificate,Uri address,
        string title,string expectedAuthorization,bool expectedTrusted,CancellationToken token)
    {
        using var tcp=await upstream.AcceptTcpClientAsync(token);
        var first=new byte[1];
        if(await tcp.Client.ReceiveAsync(first.AsMemory(),SocketFlags.Peek,token)!=1 || first[0]!=0x16)
            throw new InvalidOperationException("The HTTPS upstream was contacted without a TLS handshake record.");
        using var tls=new SslStream(tcp.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext=certificate,EnabledSslProtocols=SslProtocols.Tls12,AllowTlsResume=false
            },token);
        }
        catch(Exception error) when(!expectedTrusted && error is (AuthenticationException or IOException)){return;}
        if(!expectedTrusted) throw new InvalidOperationException("A fresh child unexpectedly authenticated a removed synthetic CA.");
        string header=await WebViewFrontendGateSmoke.ReadHeaderAsync(tls,token);
        if(!header.StartsWith($"CONNECT {address.Host}:{address.Port} HTTP/1.1\r\n",StringComparison.Ordinal) ||
           !SendsExactAuthorization(header,expectedAuthorization))
            throw new InvalidOperationException("The trusted TLS connection did not carry the exact synthetic authority and credentials.");
        await tls.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),token);
        string request=await WebViewFrontendGateSmoke.ReadHeaderAsync(tls,token);
        if(!request.StartsWith($"GET {address.PathAndQuery} HTTP/1.1\r\n",StringComparison.Ordinal) ||
           request.Contains("Proxy-Authorization:",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The synthetic tunneled request was not the authorized marker or included proxy credentials.");
        string body=$"<title>{title}</title><link rel=\"icon\" href=\"data:,\">";
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),token);
    }

    private static bool SendsExactAuthorization(string header,string expected)
    {
        const string prefix="Proxy-Authorization:";
        var fields=header.Split("\r\n",StringSplitOptions.None)
            .Where(line=>line.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
        return fields.Length==1 && fields[0][prefix.Length..].Trim()==expected;
    }
}
