using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.ProxyTimeZone.WindowsSmoke;
internal static class Program
{
    static void Require(bool yes,string message){if(!yes)throw new InvalidDataException(message);}
    static readonly Uri Provider=new("https://lookup.fixture.test/probe");
    const string Tokyo="""{"success":true,"ip":"8.8.8.8","timezone":{"id":"Asia/Tokyo"}}""";
    const string York="""{"success":true,"ip":"8.8.8.8","timezone":{"id":"America/New_York"}}""";
    [STAThread] static int Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||!Environment.UserInteractive)return 78;
        FixtureIsolation.RequireCleanOverrides();
        using var rootKey=RSA.Create(2048);
        var rootRequest=new CertificateRequest("CN=Lino fixture root",rootKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey,false));
        using var ca=rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(2));
        using var leafKey=RSA.Create(2048);
        var leafRequest=new CertificateRequest("CN=lookup.fixture.test",leafKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();names.AddDnsName(Provider.Host);
        leafRequest.CertificateExtensions.Add(names.Build());
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new("1.3.6.1.5.5.7.3.1")},true));
        using var publicLeaf=leafRequest.Create(ca,DateTimeOffset.UtcNow.AddHours(-2),DateTimeOffset.UtcNow.AddDays(1),RandomNumberGenerator.GetBytes(16));
        using var ephemeralLeaf=publicLeaf.CopyWithPrivateKey(leafKey);
        // Schannel cannot depend on an ephemeral private key. Import the
        // synthetic key into a transient current-user container, as in the
        // hosted managed HTTPS fixture; disposal deletes it. Never install trust.
        byte[] pfx=ephemeralLeaf.Export(X509ContentType.Pkcs12);
        using var leaf=LoadWindowsTls(pfx);
        using var publicCa=X509CertificateLoader.LoadCertificate(ca.RawData);
        Require(leaf.HasPrivateKey&&!publicCa.HasPrivateKey,"Invalid TLS fixture certificate ownership.");
        var certificates=SslStreamCertificateContext.Create(leaf,new X509Certificate2Collection(publicCa),offline:true);
        var work=Directory.CreateTempSubdirectory("Lino-exit-time-").FullName;
        var web=Directory.CreateDirectory(Path.Combine(work,"web")).FullName;
        File.WriteAllText(Path.Combine(web,"index.html"),"""<!doctype html><link rel="icon" href="data:,"><script>document.title=Intl.DateTimeFormat().resolvedOptions().timeZone+'|'+new Date('2024-01-01T00:00:00Z').getTimezoneOffset()+'|'+new Date('2024-07-01T00:00:00Z').getTimezoneOffset()</script>""");
        using var direct=new TcpListener(IPAddress.Loopback,0);direct.Start();
        var directUri=new Uri($"https://127.0.0.1:{((IPEndPoint)direct.LocalEndpoint).Port}/probe");
        using var http=new Proxy(false,Provider,certificates,Tokyo);
        using var socks=new Proxy(true,Provider,certificates,York);
        using var surface=new TabSurface{ProfileRoot=Path.Combine(work,"profile")};
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var window=new Window{Content=surface,Width=620,Height=400};
        window.Loaded+=async(_,_)=>
        {
            int code=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(150));
                var ct=deadline.Token;
                Task<string> Lookup(string endpoint,Uri uri)=>ProxyTimeZoneProbe.ResolveFixtureAsync(endpoint,uri,publicCa,ct);
                async Task Reject(Proxy proxy,Uri uri)
                {
                    try{await Lookup(proxy.Endpoint,uri);throw new Exception("Bad lookup unexpectedly accepted");}
                    catch(InvalidOperationException ex){Console.WriteLine("Expected rejected synthetic lookup: "+(ex.InnerException?.ToString()??ex.Message));}
                    Require(!direct.Pending(),"A direct fallback reached the owned origin.");
                }
                using(var refused=new Proxy(false,directUri,certificates,"",refuse:true)){await Reject(refused,directUri);Require(refused.TransportCount>=1,"HTTP refusal did not reach selected proxy.");}
                using(var refused=new Proxy(true,directUri,certificates,"",refuse:true)){await Reject(refused,directUri);Require(refused.TransportCount>=1,"SOCKS5 refusal did not reach selected proxy.");}
                using(var malformed=new Proxy(false,Provider,certificates,"not-json")){await Reject(malformed,Provider);Require(malformed.Count==1,"Malformed fixture did not reach TLS HTTP.");}
                foreach(string bad in new[]{"Mars/Olympus","../../Asia/Tokyo","Pacific//Norfolk","Tokyo Standard Time","Asia/Tokyo ","Asia/Tokyo;alert(1)","Asia/"+new string('A',129)})
                {
                    Require(!BrowserTimeDisplay.IsResolvedProxyZoneSupported(bad),"Invalid provider zone passed the OS/syntax guard.");
                    using var unsupported=new Proxy(false,Provider,certificates,Tokyo.Replace("Asia/Tokyo",bad));
                    await Reject(unsupported,Provider);Require(unsupported.Count==1,"Unsupported fixture did not reach TLS HTTP.");
                }
                using(var redirect=new Proxy(false,Provider,certificates,"",redirect:directUri)){await Reject(redirect,Provider);Require(redirect.Count==1,"Redirect fixture did not reach TLS HTTP.");}
                Require(!direct.Pending(),"Redirect reached direct origin.");
                Console.WriteLine("PASS HTTP/SOCKS5 refusal, malformed and unsupported data, redirect rejection, no direct-origin connection.");
                var cache=new ProxyTimeZoneSessionCache();
                Guid aid=Guid.NewGuid(),bid=Guid.NewGuid();
                var routes=new Dictionary<Guid,string>{{aid,http.Endpoint},{bid,socks.Endpoint}};
                surface.ProxyForSpace=raw=>routes[Guid.Parse(raw)];
                surface.TimeDisplayZoneForSpace=_=>BrowserTimeDisplay.FollowProxyExit;
                surface.ResolveProxyTimezoneAsync=(raw,endpoint)=>cache.Resolve(Guid.Parse(raw),endpoint,route=>Lookup(route,Provider));
                async Task Visit(Guid id,string tab,params string[] titles)
                {
                    Require(await surface.ShowAsync(id.ToString(),tab,"about:blank").WaitAsync(ct),"Controller failed");
                    var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.Visibility==Visibility.Visible).CoreWebView2 ?? throw new InvalidOperationException("Controller was not created.");
                    core.SetVirtualHostNameToFolderMapping("zone.fixture.test",web,CoreWebView2HostResourceAccessKind.DenyCors);
                    surface.Navigate("https://zone.fixture.test/index.html");
                    while(!titles.Contains(core.DocumentTitle,StringComparer.Ordinal))await Task.Delay(80,ct);
                    Console.WriteLine("PASS first-inline native zone and January/July offsets: "+core.DocumentTitle);
                }
                await Visit(aid,"a","Asia/Tokyo|-540|-540");
                await Visit(aid,"b","Asia/Tokyo|-540|-540");
                await Visit(bid,"c","America/New_York|300|240");
                Require(http.Count==1&&socks.Count==1,"Lookup was not once per Space and route.");
                Require(await cache.Resolve(aid,socks.Endpoint,route=>Lookup(route,Provider))=="America/New_York","Route change did not invalidate cache.");
                Require(socks.Count==2 && !direct.Pending(),"Route invalidation or direct fallback failed.");
                Console.WriteLine("PASS actual HTTP CONNECT and SOCKS5 domain tunnel + TLS, first-inline WebView2 IANA zone/winter/summer offsets, same-Space cache and route replacement.");
                foreach(var (zone,titles) in new (string,string[])[]{
                    ("Europe/Paris",["Europe/Paris|-60|-120"]),
                    ("Asia/Kolkata",["Asia/Kolkata|-330|-330","Asia/Calcutta|-330|-330"]),
                    ("Asia/Kathmandu",["Asia/Kathmandu|-345|-345","Asia/Katmandu|-345|-345"]),
                    ("Australia/Sydney",["Australia/Sydney|-660|-600"])
                })
                {
                    Require(BrowserTimeDisplay.IsResolvedProxyZoneSupported(zone)&&!BrowserTimeDisplay.IsSupported(zone),"Broader proxy zone should pass while manual choices remain unchanged.");
                    var matchPrefs=new Dictionary<string,string>{{BrowserTimeDisplay.Preference,BrowserTimeDisplay.FollowProxyExit},{BrowserLanguage.Preference,BrowserLanguage.MatchTimeDisplay}};
                    Require(BrowserLanguage.Resolve(matchPrefs,zone)==null,"Unknown locale must not be invented based on time zone.");
                    using var extra=new Proxy(false,Provider,certificates,Tokyo.Replace("Asia/Tokyo",zone));
                    var id=Guid.NewGuid(); routes[id]=extra.Endpoint;
                    await Visit(id,"extra-"+id.ToString("N"),titles);
                    Require(extra.Count==1,"A broader zone did not come from its actual fixed-route HTTPS lookup.");
                }
                Require(!direct.Pending(),"Broader zone caused direct fallback.");
                Console.WriteLine("PASS OS-recognized IANA expansion, Chromium canonical aliases, fractional offsets, southern-hemisphere DST, unsupported syntax rejection; manual choices unchanged.");
                code=0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);}
            finally{surface.Dispose();app.Shutdown(code);}
        };
        window.Show();
        return app.Run();
    }

    static X509Certificate2 LoadWindowsTls(byte[] pfx)
    {
        try{return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet);}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }

    sealed class Proxy:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();
        readonly bool socks,refuse;
        readonly Uri uri;
        readonly SslStreamCertificateContext certificates;
        readonly byte[] body;
        readonly Uri? redirect;
        int count,transportCount;
        public int TransportCount=>Volatile.Read(ref transportCount);
        public int Count=>Volatile.Read(ref count);
        public string Endpoint{get;}
        public Proxy(bool socks,Uri uri,SslStreamCertificateContext certs,string body,bool refuse=false,Uri? redirect=null)
        {
            this.socks=socks;this.uri=uri;this.certificates=certs;this.body=Encoding.UTF8.GetBytes(body);this.refuse=refuse;this.redirect=redirect;
            listener.Start();Endpoint=$"{(socks?"socks5":"http")}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            _=Task.Run(Loop);
        }
        async Task Loop()
        {
            try{while(!stop.IsCancellationRequested){var client=await listener.AcceptTcpClientAsync(stop.Token);_=Task.Run(()=>Handle(client));}}
            catch(OperationCanceledException){}catch(SocketException) when(stop.IsCancellationRequested){}
        }
        async Task<string> Headers(Stream stream,CancellationToken ct)
        {
            var bytes=new List<byte>();var one=new byte[1];
            while(bytes.Count<16384)
            {
                await stream.ReadExactlyAsync(one,ct);bytes.Add(one[0]);
                int n=bytes.Count;
                if(n>=4&&bytes[n-4]==13&&bytes[n-3]==10&&bytes[n-2]==13&&bytes[n-1]==10)return Encoding.ASCII.GetString(bytes.ToArray());
            }
            throw new InvalidDataException();
        }
        async Task Handle(TcpClient client)
        {
            using(client)
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));var ct=timeout.Token;
                try
                {
                    var stream=client.GetStream();
                    string authority=uri.Host+":"+uri.Port;
                    bool match;
                    if(!socks)
                    {
                        string headers=await Headers(stream,ct);
                        match=headers.StartsWith($"CONNECT {authority} HTTP/1.1\r\n",StringComparison.OrdinalIgnoreCase)&&
                            !headers.Contains("Proxy-Authorization:",StringComparison.OrdinalIgnoreCase);
                        if(match)Interlocked.Increment(ref transportCount);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(match&&!refuse?"HTTP/1.1 200 Connection Established\r\n\r\n":"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"),ct);
                    }
                    else
                    {
                        byte[] hello=new byte[2];await stream.ReadExactlyAsync(hello,ct);
                        var methods=new byte[hello[1]];await stream.ReadExactlyAsync(methods,ct);
                        if(hello[0]!=5||!methods.Contains((byte)0))return;
                        await stream.WriteAsync(new byte[]{5,0},ct);
                        byte[] request=new byte[4];await stream.ReadExactlyAsync(request,ct);
                        string destination="";
                        if(request[3]==3){byte[] size=new byte[1];await stream.ReadExactlyAsync(size,ct);var host=new byte[size[0]];await stream.ReadExactlyAsync(host,ct);destination=Encoding.ASCII.GetString(host);}
                        else if(request[3]==1){var host=new byte[4];await stream.ReadExactlyAsync(host,ct);destination=new IPAddress(host).ToString();}
                        else return;
                        byte[] port=new byte[2];await stream.ReadExactlyAsync(port,ct);
                        match=request[0]==5&&request[1]==1&&destination==uri.Host&&(port[0]*256+port[1])==uri.Port;
                        if(match)Interlocked.Increment(ref transportCount);
                        await stream.WriteAsync(new byte[]{5,(byte)(match&&!refuse?0:2),0,1,0,0,0,0,0,0},ct);
                    }

                    if(!match||refuse)return;
                    Console.WriteLine("Synthetic proxy matched tunnel authority; starting TLS.");
                    using var ssl=new SslStream(stream);
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificateContext=certificates,EnabledSslProtocols=System.Security.Authentication.SslProtocols.Tls12,AllowTlsResume=false},ct);
                    Console.WriteLine("Synthetic TLS handshake complete.");
                    string get=await Headers(ssl,ct);
                    Require(get.StartsWith("GET /probe HTTP/1.1\r\n",StringComparison.Ordinal),"Unexpected provider request.");
                    Require(!new[]{"Cookie:","Authorization:","Referer:","traceparent:"}.Any(h=>get.Contains(h,StringComparison.OrdinalIgnoreCase)),"Private request headers.");
                    Interlocked.Increment(ref count);
                    string status=redirect==null?"200 OK":"302 Found";
                    string headersOut=$"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n"+(redirect!=null?$"Location: {redirect}\r\n":"")+"\r\n";
                    await ssl.WriteAsync(Encoding.ASCII.GetBytes(headersOut),ct);
                    await ssl.WriteAsync(body,ct);
                    await ssl.FlushAsync(ct);
                }
                catch(Exception ex) when(ex is IOException or SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException){
                    if(!stop.IsCancellationRequested)Console.WriteLine("Synthetic transport ended: "+ex.GetType().Name+": "+ex.Message);
                }
            }
        }
        public void Dispose(){stop.Cancel();listener.Stop();stop.Dispose();}
    }
}
