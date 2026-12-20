using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// A disposable test grant, never called by the product. The existing pinned
// child is configured to the owned marker server, not to the Internet.
internal static class WebViewPinnedUtilitySmoke
{
    internal static async Task RunAsync(string archivePath,Lino.Core.Privacy.SavedProxyProfile profile,
        TcpListener upstream,CancellationToken parent)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(parent);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var token=budget.Token;
        using var stopServer=CancellationTokenSource.CreateLinkedTokenSource(token);
        string folder=ManagedTemporaryProxySession.FreshTemporaryFolder();
        string marker=Guid.NewGuid().ToString("N");
        string path="/pinned-utility-"+marker;
        string authority="http://"+WebViewFrontendGateSmoke.HostName;
        var window=new Window {Width=360,Height=240,ShowInTaskbar=false,ShowActivated=false};
        var anchor=new WebView2 {Width=1,Height=1,HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
        var view=new WebView2();
        var host=new System.Windows.Controls.Grid();
        host.Children.Add(anchor);
        host.Children.Add(view);
        window.Content=host;
        var foreignSeen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object gate=new();
        Process? foreign=null;
        ManagedTemporaryProxySession? session=null;
        int upstreamCount=0, housekeeping=0, markerWindow=0, markerCount=0, stoppedEmpty=0;
        string? expiredHost=null;
        Uri? directAddress=null;
        var responseSent=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var markerDrained=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void ObserveForeign(int pid,Func<int?> recheck,CancellationToken inspection)
        {
            lock(gate)
            {
                if(inspection.IsCancellationRequested || foreign is null || foreign.HasExited || foreign.Id!=pid)
                    return;
                var env=anchor.CoreWebView2!.Environment;
                bool Absent()=>!env.GetProcessInfos().Any(p=>p.ProcessId==pid);
                if(Absent() && recheck()==pid && Absent() && !foreign.HasExited)
                    foreignSeen.TrySetResult();
            }
        }

        var server=ServeMarkerAsync(upstream,path,marker,
            ()=>{
                Interlocked.Increment(ref upstreamCount);
                return Volatile.Read(ref markerWindow);
            },()=>Volatile.Read(ref expiredHost),()=>Volatile.Read(ref directAddress),()=>Interlocked.Increment(ref stoppedEmpty),
            ()=>Interlocked.Increment(ref housekeeping),()=>{
                if(Interlocked.Increment(ref markerCount)!=1)
                    throw new InvalidOperationException("Duplicate synthetic marker request.");
            },responseSent,markerDrained,stopServer.Token);

        Exception? firstFailure=null;
        try
        {
            window.Show();
            session=await ManagedTemporaryProxySession.StartAsync(anchor,folder,archivePath,profile,token,
                AssertNoUpstream,ObserveForeign,CheckBackendRequiresTlsAsync);

            AssertNoUpstream();
            var core=await session.AttachAsync(view,token);
            AssertNoUpstream();
            if(session.AdmitNavigation(anchor,authority+path))
                throw new InvalidOperationException("The dedicated startup anchor cannot enable transport.");
            Volatile.Write(ref markerWindow,1);
            if(!session.AdmitNavigation(view,authority+path))
                throw new InvalidOperationException("The exact real tab did not admit its synthetic navigation.");

            // A real unrelated process is denied even after the exact Utility's transport is enabled.
            Process probe;
            lock(gate)
            {
                probe=StartForeign(session.HeldPortForFixture);
                foreign=probe;
            }
            using(probe)
            {
                try
                {
                    _=probe.SafeHandle;
                    await foreignSeen.Task.WaitAsync(token);
                    if(Volatile.Read(ref markerCount)!=0)
                        throw new InvalidOperationException("An unrelated peer unexpectedly reached the owned marker.");
                    await probe.StandardInput.WriteLineAsync("done".AsMemory(),token);
                    await probe.StandardInput.FlushAsync(token);
                    await probe.WaitForExitAsync(token);
                    if(probe.ExitCode!=0) throw new InvalidOperationException("Foreign peer fixture failed.");
                }
                finally
                {
                    lock(gate) foreign=null;
                    if(!probe.HasExited)
                    {
                        probe.Kill(); // Only the fixture's child.
                        await probe.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    }
                }
            }

            var markerNavigation=WebViewFrontendGateSmoke.NavigateAsync(core,authority+path,marker,token);
            if(await Task.WhenAny(markerNavigation,server)==server) await server;
            if(!await markerNavigation)
                throw new InvalidOperationException("The exact armed Utility did not navigate to the owned marker.");
            await responseSent.Task.WaitAsync(token);
            if(Volatile.Read(ref markerCount)!=1)
                throw new InvalidOperationException("The exact armed Utility did not receive exactly one owned marker.");
            await markerDrained.Task.WaitAsync(TimeSpan.FromSeconds(3),token);
            Console.WriteLine("Pinned Utility fixture: marker transport drained; stop admission.");
            session.StopAdmission();
            Volatile.Write(ref markerWindow,2);
            if(session.CanNavigate()) throw new InvalidOperationException("Revocation did not stop native admission.");
            RequireHeldFront(session.HeldPortForFixture);
            // This authority did not exist until *after* the front was denied:
            // it cannot be mistaken for a previously queued browser connection.
            string deniedHost="lino-expired-"+Guid.NewGuid().ToString("N")+".invalid";
            Volatile.Write(ref expiredHost,deniedHost);
            var denied=WebViewFrontendGateSmoke.NavigateAsync(core,"http://"+deniedHost+"/denied","expired",token);
            if(await Task.WhenAny(denied,server)==server) await server;
            if(await denied) throw new InvalidOperationException("The post-revocation nonce unexpectedly navigated.");
            var local=RequireNoDirectLoopbackAsync(core,address=>Volatile.Write(ref directAddress,address),token);
            if(await Task.WhenAny(local,server)==server) await server;
            await local;
        }
        catch(Exception ex) {firstFailure=ex;throw;}
        finally
        {
            try
            {
                if(session is not null) await session.DisposeAsync();
            }
            catch(Exception) when(firstFailure is not null)
            {
                Console.Error.WriteLine("The fixture also failed normal browser/relay cleanup.");
            }
            finally
            {
                stopServer.Cancel();
                window.Close();
                try {await WebViewFrontendGateSmoke.DrainServerAsync(server,stopServer.Token);}
                catch(Exception) when(firstFailure is not null)
                {Console.Error.WriteLine("The marker server also failed; see the original test error.");}
            }
        }
        if(upstream.Pending())
            throw new InvalidOperationException("Unclassified upstream connection remained after browser retirement.");
        Console.WriteLine($"Rejected {Volatile.Read(ref housekeeping)} non-marker request(s) while armed; " +
            $"post-stop accepted sockets with no observable application bytes: {Volatile.Read(ref stoppedEmpty)}.");
        Console.WriteLine("PASS same held port: unarmed Utility denied, armed foreign peer denied, exact pinned Utility returned owned marker; expired denied; normal retirement");

        async Task CheckBackendRequiresTlsAsync(Socket exactBackend,CancellationToken cancellationToken)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            using var stream=new NetworkStream(exactBackend,ownsSocket:false);
            var request=System.Text.Encoding.ASCII.GetBytes(
                $"GET {authority}{path} HTTP/1.1\r\nHost: {WebViewFrontendGateSmoke.HostName}\r\nConnection: close\r\n\r\n");
            try
            {
                await stream.WriteAsync(request,deadline.Token);
                string reply=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,deadline.Token);
                if(!reply.StartsWith("HTTP/1.0 400 ",StringComparison.Ordinal) &&
                   !reply.StartsWith("HTTP/1.1 400 ",StringComparison.Ordinal))
                    throw new InvalidOperationException("The exact managed backend did not reject a plaintext peer.");
            }
            catch(IOException) { } // TLS peers can close/reset without an HTTP response.
            AssertNoUpstream();
        }

        void AssertNoUpstream()
        {
            if(Volatile.Read(ref upstreamCount)!=0 || upstream.Pending())
                throw new InvalidOperationException("A denied probe unexpectedly reached the upstream.");
        }
    }

    private static async Task RequireNoDirectLoopbackAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core,
        Action<Uri> capture,CancellationToken token)
    {
        using var local=new TcpListener(IPAddress.Loopback,0) {ExclusiveAddressUse=true};
        local.Start();
        using var acceptStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var accept=local.AcceptTcpClientAsync(acceptStop.Token).AsTask();
        var uri=new Uri($"http://{local.LocalEndpoint}/managed-no-direct");
        capture(uri);
        var navigation=WebViewFrontendGateSmoke.NavigateAsync(core,uri.AbsoluteUri,"no-direct",token);
        try
        {
            if(await Task.WhenAny(accept,navigation).WaitAsync(token)==accept || accept.IsCompletedSuccessfully)
                throw new InvalidOperationException("The stopped route bypassed its proxy for the owned loopback check.");
            if(await navigation) throw new InvalidOperationException("The stopped route unexpectedly navigated locally.");
        }
        finally
        {
            acceptStop.Cancel();
            try {using var unexpected=await accept;}
            catch(OperationCanceledException) when(acceptStop.IsCancellationRequested) { }
        }
        if(accept.IsCompletedSuccessfully || local.Pending())
            throw new InvalidOperationException("The stopped route reached the owned loopback origin directly.");
    }

    private static async Task ServeMarkerAsync(TcpListener upstream,string path,string marker,
        Func<int> register,Func<string?> expiredHost,Func<Uri?> directAddress,Action stoppedEmpty,Action rejected,Action mark,
        TaskCompletionSource responseSent,TaskCompletionSource markerDrained,CancellationToken token)
    {
        string host=WebViewFrontendGateSmoke.HostName;
        string absolute=$"http://{host}{path}";
        for(int accepted=0;accepted<24;accepted++)
        {
            using var socket=await upstream.AcceptTcpClientAsync(token);
            int phase=register();
            if(phase==0) throw new InvalidOperationException("An upstream connection arrived before the real tab was admitted.");
            using var stream=socket.GetStream();
            using var headerBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
            headerBudget.CancelAfter(TimeSpan.FromSeconds(2));
            var headerToken=headerBudget.Token;
            if(phase==2)
            {
                // A pending TCP accept can predate stop. Only EOF/reset before
                // any observable byte is tolerated, never a partial request.
                var firstByte=new byte[1];
                int received;
                try {received=await socket.Client.ReceiveAsync(firstByte.AsMemory(),SocketFlags.Peek,headerToken);}
                catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                {received=0;}
                catch(OperationCanceledException error)
                {throw new InvalidOperationException("An unclassified socket stayed open after admission stopped.",error);}
                if(received==0) {stoppedEmpty();continue;}
                string header;
                try {header=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,headerToken);}
                catch(Exception error) when(error is IOException or OperationCanceledException)
                {throw new InvalidOperationException("Partial upstream application bytes arrived on a post-stop socket.",error);}
                RejectExpiredHeader(header,expiredHost());
                string category=ClassifyPostStopHeader(header,host,path,directAddress());
                throw new InvalidOperationException($"Other upstream application bytes arrived on a post-stop socket ({category}).");
            }
            try
            {
                var first=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,headerToken);
                RejectExpiredHeader(first,expiredHost());
                if(RequestLineMatches(first,"CONNECT "+host+":80"))
                {
                    // Terminate locally. There is no DNS lookup or outbound dial.
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),headerToken);
                    var tunneled=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,headerToken);
                    RejectExpiredHeader(tunneled,expiredHost());
                    if(!RequestLineMatches(tunneled,"GET "+path) && !RequestLineMatches(tunneled,"GET "+absolute))
                    {rejected();continue;}
                }
                else if(!RequestLineMatches(first,"GET "+absolute))
                {rejected();continue;}
            }
            catch(IOException) {rejected();continue;}
            catch(OperationCanceledException) when(!token.IsCancellationRequested) {rejected();continue;}

            mark();
            string body=$"<html><title>{marker}</title><link rel=\"icon\" href=\"data:,\"></html>";
            byte[] response=System.Text.Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            await stream.WriteAsync(response,token);
            // Honor Connection: close without losing the trailing-byte check.
            socket.Client.Shutdown(SocketShutdown.Send);
            responseSent.TrySetResult();
            try
            {
                if(await stream.ReadAsync(new byte[1].AsMemory(),token).AsTask().WaitAsync(TimeSpan.FromSeconds(3),token)!=0)
                    throw new InvalidOperationException("The marker connection carried unexpected trailing application bytes.");
            }
            catch(IOException) { }
            markerDrained.TrySetResult();
        }
        throw new InvalidOperationException("The armed marker phase exceeded its bounded connection budget.");
    }

    private static string ClassifyPostStopHeader(string header,string markerHost,string path,Uri? local)
    {
        if(local is not null && (RequestLineMatches(header,"CONNECT "+local.Authority) ||
            RequestLineMatches(header,"GET "+local.AbsoluteUri) || RequestLineMatches(header,"GET "+local.PathAndQuery)))
            return "exact owned no-direct probe";
        if(RequestLineMatches(header,"CONNECT "+markerHost+":80"))return "original synthetic marker authority";
        if(RequestLineMatches(header,"GET http://"+markerHost+path) || RequestLineMatches(header,"GET "+path))
            return "original synthetic marker request";
        if(RequestLineMatches(header,"GET http://"+markerHost+"/favicon.ico") || RequestLineMatches(header,"GET /favicon.ico"))
            return "synthetic favicon request";
        return "unknown request";
    }

    private static void RejectExpiredHeader(string header,string? deniedHost)
    {
        if(deniedHost is not null && (RequestLineMatches(header,"CONNECT "+deniedHost+":80") ||
            RequestLineMatches(header,"GET http://"+deniedHost+"/denied")))
            throw new InvalidOperationException("The exact post-revocation nonce reached the owned upstream.");
    }

    private static bool RequestLineMatches(string header,string expected)
    {
        int end=header.IndexOf("\r\n",StringComparison.Ordinal);
        return end>=0 && (header.AsSpan(0,end).SequenceEqual((expected+" HTTP/1.1").AsSpan()) ||
            header.AsSpan(0,end).SequenceEqual((expected+" HTTP/1.0").AsSpan()));
    }

    private static void RequireHeldFront(int port)
    {
        using var probe=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        probe.ExclusiveAddressUse=true;
        try {probe.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,port));}
        catch(SocketException ex) when(ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
        {return;}
        throw new InvalidOperationException("A stopped managed front released its port before browser retirement.");
    }

    private static Process StartForeign(int port)
    {
        var executable=Environment.ProcessPath ?? throw new InvalidOperationException("No fixture executable.");
        var info=new ProcessStartInfo(executable) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        if(Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(WebViewPinnedUtilitySmoke).Assembly.Location);
        info.ArgumentList.Add(ExclusiveWebViewPeerSmoke.ChildSwitch);
        info.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start the foreign fixture.");
    }

}
