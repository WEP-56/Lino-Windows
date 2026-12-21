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
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token=deadline.Token;
        using var profile=new BrowserProfile(":memory:",new BrowserSettings{OnboardingComplete=true,Language="en",AgentEnabled=false});
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        });
        var owner=new MainWindow(profile);
        var owned=Directory.CreateTempSubdirectory("Lino-OwnedHttpsTrust-");
        ((TabSurface)owner.FindName("Surface")).ConfigureProfileRoot(Path.Combine(owned.FullName,"WebProfile"));
        try
        {
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            RequireHostedHttpsTrustRunner();
            await CheckHttpsCredentialChooserAsync(owner,profile,owned.FullName,token);
            foreach(var (customCa,wrongName,wrongCredential,scenario) in new[]{
                (true,false,false,"explicit CA and valid credentials"),
                (false,false,false,"default trust rejects private CA"),
                (true,true,false,"explicit CA rejects wrong certificate name"),
                (true,false,true,"explicit CA and wrong credentials receive 407")})
            {
                var generated=ManagedConfigRouteSmoke.CreateFixtureHttpsCertificates(wrongName);
                using var root=generated.Root;
                using var leaf=generated.Leaf;
                if(root.HasPrivateKey)throw new InvalidOperationException("Fixture root must contain public data only.");
                string? pem=customCa?root.ExportCertificatePem():null;
                var certificate=SslStreamCertificateContext.Create(leaf,new X509Certificate2Collection{root},offline:true);
                Console.WriteLine("Hosted HTTPS scenario: "+scenario);
                await VerifyHostedHttpsWindowAsync(owner,profile,archive,certificate,pem,customCa&&!wrongName,wrongCredential,token);
                Console.WriteLine("PASS "+scenario);
            }
            Console.WriteLine("PASS actual pinned managed HTTPS window with scoped public CA, wrong-name and untrusted-root rejection before HTTP, exact TLS CONNECT auth, and wrong credential 407. No Windows trust changes.");
        }
        finally {owner.Close();}
    }

    private static async Task CheckHttpsCredentialChooserAsync(MainWindow owner,BrowserProfile profile,string ownedRoot,CancellationToken token)
    {
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned HTTPS credential UI","https://127.0.0.1:18303");
        Require(ManagedTemporarySpaceDialog.CanUseSessionCredentials(route),"verified HTTPS credential entry is enabled");
        var generated=ManagedConfigRouteSmoke.CreateFixtureHttpsCertificates();
        using var root=generated.Root;
        using var leaf=generated.Leaf;
        string pem=Path.Combine(ownedRoot,"owned-ca.pem");
        File.WriteAllText(pem,root.ExportCertificatePem());
        string thumb=root.GetCertHashString(HashAlgorithmName.SHA256);
        string savedBefore=System.Text.Json.JsonSerializer.Serialize(profile.Settings.SavedProxies);
        string spacesBefore=System.Text.Json.JsonSerializer.Serialize(profile.Store.LoadSession().Spaces);
        var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
        var verify=owner.Dispatcher.InvokeAsync(()=>{
            var dialog=owner.OwnedWindows.Cast<Window>().Single(w=>!before.Contains(w)&&w.IsVisible);
            try
            {
                var controls=Tree(dialog).ToArray();
                T Find<T>(string id) where T:DependencyObject=>controls.OfType<T>().Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
                var choose=Find<System.Windows.Controls.Button>("HttpsCredentialsChooseCa");
                var clear=Find<System.Windows.Controls.Button>("HttpsCredentialsClearCa");
                var status=Find<System.Windows.Controls.TextBlock>("HttpsCredentialsCaStatus");
                string initial=status.Text;
                Require(!initial.Contains(thumb,StringComparison.Ordinal),"system trust is default");
                var hwnd=new System.Windows.Interop.WindowInteropHelper(dialog).Handle;

                void Confirm(bool accept)
                {
                    // Only operate the exact native confirmation owned by this
                    // synthetic credential dialog, never an unrelated HWND.
                    var response=Task.Run(async ()=>{
                        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                        limit.CancelAfter(TimeSpan.FromSeconds(6));
                        while(true)
                        {
                            var modal=HttpsGetWindow(hwnd,6);
                            if(modal!=0&&modal!=hwnd&&HttpsGetWindow(modal,4)==hwnd)
                            {
                                HttpsGetWindowThreadProcessId(modal,out uint pid);
                                if(pid==Environment.ProcessId)
                                {
                                    bool buttons=HttpsGetDlgItem(modal,6)!=0&&HttpsGetDlgItem(modal,7)!=0;
                                    if(!buttons)
                                    {
                                        HttpsPostMessage(modal,0x111,1,0);
                                        throw new InvalidOperationException("Expected owned native Yes/No CA confirmation.");
                                    }
                                    bool defaultNo=(HttpsSendMessage(modal,0x400,0,0).ToInt64()&0xffff)==7;
                                    HttpsPostMessage(modal,0x111,defaultNo&&accept?6:7,0);
                                    Require(defaultNo,"custom CA confirmation defaults to No");
                                    return;
                                }
                            }
                            await Task.Delay(25,limit.Token);
                        }
                    },token);
                    choose.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    response.GetAwaiter().GetResult();
                }

                Confirm(false);
                Require(status.Text==initial,"declining CA leaves default trust");
                Confirm(true);
                Require(status.Text.Contains(thumb,StringComparison.Ordinal),"confirmed CA displays verified public fingerprint");
                clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(status.Text==initial,"explicit clear restores default system trust");
                Confirm(true);
                controls.OfType<System.Windows.Controls.TextBox>().Single().Text="owned-fixture-user";
                controls.OfType<System.Windows.Controls.PasswordBox>().Single().Password="owned-fixture-password";
                controls.OfType<System.Windows.Controls.Button>().Single(x=>x.IsDefault).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            finally{if(dialog.IsVisible)dialog.Close();}
        },DispatcherPriority.Background);
        ManagedUpstreamCredentials? draft=null;
        try {draft=ManagedTemporarySpaceDialog.PromptCredentialsWithPicker(owner,route,_=>pem);}
        finally {if(verify.Status==DispatcherOperationStatus.Pending)verify.Abort();}
        using(draft)
        {
            await verify.Task;
            Require(draft is not null&&draft.PublicCaPem==root.ExportCertificatePem(),"explicit confirmation returns only the exact public CA in the transient credentials");
            draft!.RequireFor(route);
            Require(savedBefore==System.Text.Json.JsonSerializer.Serialize(profile.Settings.SavedProxies)&&
                spacesBefore==System.Text.Json.JsonSerializer.Serialize(profile.Store.LoadSession().Spaces),"credential UI did not persist anything");
        }
        File.Delete(pem);
        Console.WriteLine("PASS actual HTTPS credential prompt defaults to system trust, native CA default-No/decline/accept/clear, explicit ephemeral draft, no catalog or Space write.");
    }

    [DllImport("user32.dll",EntryPoint="GetWindow")] private static extern nint HttpsGetWindow(nint hwnd,uint relation);
    [DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")] private static extern uint HttpsGetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetDlgItem")] private static extern nint HttpsGetDlgItem(nint hwnd,int id);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint HttpsSendMessage(nint hwnd,uint msg,nint w,nint l);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] private static extern bool HttpsPostMessage(nint hwnd,uint msg,nint w,nint l);

    private static async Task VerifyHostedHttpsWindowAsync(MainWindow owner,BrowserProfile profile,string archive,
        SslStreamCertificateContext certificate,string? customCa,bool expectedTrusted,bool wrongCredential,CancellationToken token)
    {
        using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        upstream.Start();
        string nonce=Guid.NewGuid().ToString("N");
        string host="lino-owned-trust-"+nonce+".invalid";
        var destination=new Uri("http://"+host+"/marker/"+nonce);
        const string title="Owned scoped-trust HTTPS upstream marker";
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned hosted HTTPS upstream",$"https://{upstream.LocalEndpoint}");
        string user="fixture-"+nonce,correctPassword=Guid.NewGuid().ToString("N");
        string password=wrongCredential?"wrong-"+correctPassword:correctPassword;
        using var secret=new SecureString();
        foreach(char value in password)secret.AppendChar(value);
        using var credentials=new ManagedUpstreamCredentials(route,user,secret,customCa);
        byte[] auth=Encoding.ASCII.GetBytes(user+":"+password);
        string expectedAuthorization;
        try {expectedAuthorization="Basic "+Convert.ToBase64String(auth);}
        finally {CryptographicOperations.ZeroMemory(auth);}
        byte[] correctAuth=Encoding.ASCII.GetBytes(user+":"+correctPassword);
        string validAuthorization;
        try {validAuthorization="Basic "+Convert.ToBase64String(correctAuth);}
        finally {CryptographicOperations.ZeroMemory(correctAuth);}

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
            server=ServeHostedHttpsAsync(upstream,certificate,destination,title,expectedAuthorization,validAuthorization,expectedTrusted,wrongCredential,serveDeadline.Token);
            surface.PageChanged+=Observe;
            try
            {
                Console.WriteLine("Hosted HTTPS phase: first synthetic tab, TLS/authentication and marker assertion.");
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(managed,[destination.AbsoluteUri,null]);
                await server.WaitAsync(token);
                // Chromium may preconnect or repeat the request before or
                // after reporting the result. Inspect the additional owned
                // connections while waiting for the page, then allow a bounded
                // settle window. A queued TCP connection alone is not fallback.
                using var extraStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                var extras=InspectExtraConnectionsAsync(upstream,certificate,expectedAuthorization,expectedTrusted,extraStop.Token,token);
                try
                {
                    var result=await Task.WhenAny(page.Task,extras).WaitAsync(token);
                    if(result==extras)await extras;
                    if(await page.Task.WaitAsync(token)!=(expectedTrusted&&!wrongCredential))
                        throw new InvalidOperationException("The managed browser marker did not match the expected TLS/authentication outcome.");
                    await Task.Delay(250,token);
                }
                finally {extraStop.Cancel();await extras;}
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
        string title,string expectedAuthorization,string validAuthorization,bool expectedTrusted,bool wrongCredential,CancellationToken token)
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
        if(!expectedTrusted) throw new InvalidOperationException("A fresh child unexpectedly authenticated an untrusted or wrong-name synthetic certificate.");
        string header=await WebViewFrontendGateSmoke.ReadHeaderAsync(tls,token);
        if(!header.StartsWith($"CONNECT {address.Host}:{address.Port} HTTP/1.1\r\n",StringComparison.Ordinal) ||
           !SendsExactAuthorization(header,expectedAuthorization))
            throw new InvalidOperationException("The trusted TLS connection did not carry the exact synthetic authority and credentials.");
        bool valid=SendsExactAuthorization(header,validAuthorization);
        if(valid==wrongCredential)throw new InvalidOperationException("The synthetic proxy credential control did not distinguish accepted and refused values.");
        if(!valid)
        {
            // The exact submitted test credentials reached only the TLS proxy;
            // this owned upstream refuses them and must never receive a GET.
            await tls.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"owned-fixture\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),token);
            return;
        }
        await tls.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),token);
        string request=await WebViewFrontendGateSmoke.ReadHeaderAsync(tls,token);
        if(!request.StartsWith($"GET {address.PathAndQuery} HTTP/1.1\r\n",StringComparison.Ordinal) ||
           request.Contains("Proxy-Authorization:",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The synthetic tunneled request was not the authorized marker or included proxy credentials.");
        string body=$"<title>{title}</title><link rel=\"icon\" href=\"data:,\">";
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),token);
    }

    private static async Task InspectExtraConnectionsAsync(TcpListener upstream,SslStreamCertificateContext certificate,
        string expectedAuthorization,bool expectedTrusted,CancellationToken stop,CancellationToken token)
    {
        int count=0,tlsAttempts=0,connects=0;
        // Capture any queued preconnects throughout the observed navigation.
        while(!stop.IsCancellationRequested)
        {
            if(!upstream.Pending())
            {
                try {await Task.Delay(40,stop);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested&&!token.IsCancellationRequested){break;}
                continue;
            }
            if(++count>12)throw new InvalidOperationException("Too many extra owned proxy connections.");
            using var tcp=await upstream.AcceptTcpClientAsync(token);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            byte[] first=new byte[1];
            int n;
            try {n=await tcp.Client.ReceiveAsync(first.AsMemory(),SocketFlags.Peek,limit.Token);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){continue;}
            catch(SocketException){continue;}
            if(n==0)continue; // Preconnect that retired before sending bytes.
            if(first[0]!=0x16)throw new InvalidOperationException("An additional upstream connection sent non-TLS data.");
            tlsAttempts++;
            using var tls=new SslStream(tcp.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext=certificate,EnabledSslProtocols=SslProtocols.Tls12,AllowTlsResume=false
                },limit.Token);
            }
            catch(Exception error) when(error is AuthenticationException or IOException ||
                error is OperationCanceledException&&!token.IsCancellationRequested){continue;}
            if(!expectedTrusted)throw new InvalidOperationException("An extra connection accepted an untrusted or wrong-name certificate.");
            // A valid TLS preconnect may contain no HTTP yet. No extra tunnel
            // is ever opened, even with the correct proxy credentials.
            try {n=await tls.ReadAsync(first.AsMemory(),limit.Token);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){continue;}
            catch(IOException){continue;}
            if(n==0)continue;
            if(first[0]!=(byte)'C')throw new InvalidOperationException("An additional connection did not start with a CONNECT request.");
            string header="C"+await WebViewFrontendGateSmoke.ReadHeaderAsync(tls,limit.Token);
            if(!header.StartsWith("CONNECT ",StringComparison.Ordinal)||!SendsExactAuthorization(header,expectedAuthorization))
                throw new InvalidOperationException("Unexpected request or wrong proxy credential in an additional TLS connection.");
            connects++;
            await tls.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),limit.Token);
        }
        Console.WriteLine($"Additional owned upstream connections={count}, TLS records={tlsAttempts}, CONNECTs refused without forwarding={connects}.");
    }

    private static bool SendsExactAuthorization(string header,string expected)
    {
        const string prefix="Proxy-Authorization:";
        var fields=header.Split("\r\n",StringSplitOptions.None)
            .Where(line=>line.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
        return fields.Length==1 && fields[0][prefix.Length..].Trim()==expected;
    }
}
