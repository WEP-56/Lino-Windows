using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// A disposable test grant, never called by the product. The existing pinned
// child is configured to the owned marker server, not to the Internet.
internal static class WebViewPinnedUtilitySmoke
{
    internal static async Task RunAsync(Process child,int backendPort,TcpListener upstream,
        string profileRoot,CancellationToken parent)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(parent);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var token=budget.Token;
        using var stopServer=CancellationTokenSource.CreateLinkedTokenSource(token);
        string folder=Path.Combine(profileRoot,Guid.NewGuid().ToString("N"));
        string marker=Guid.NewGuid().ToString("N");
        string path="/pinned-utility-"+marker;
        string authority="http://"+WebViewFrontendGateSmoke.HostName;
        var window=new Window {Width=360,Height=240,ShowInTaskbar=false,ShowActivated=false};
        using var view=new WebView2();
        var observed=new TaskCompletionSource<Process>(TaskCreationOptions.RunContinuationsAsynchronously);
        var foreignSeen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object gate=new();
        Process? browser=null, utility=null, foreign=null;
        BrowserProcessExitWatch? exit=null;
        CoreWebView2? core=null;
        bool observing=false, armed=false;
        int upstreamCount=0, housekeeping=0, markerWindow=0, markerCount=0;
        var responseSent=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        bool IsUtility(int pid)=>core!.Environment.GetProcessInfos().Count(p=>p.ProcessId==pid &&
            p.Kind==CoreWebView2ProcessKind.Utility)==1;
        bool BrowserLive()=>browser is not null && !browser.HasExited && core!.BrowserProcessId==(uint)browser.Id;

        var relay=new OwnedLoopbackRelay(child,backendPort,pid=>{
            lock(gate)
                return armed && utility is not null && utility.Id==pid && !utility.HasExited &&
                    browser is not null && !browser.HasExited;
        }, async (pid,recheck,inspection)=>{
            await window.Dispatcher.InvokeAsync(()=>{
                lock(gate)
                {
                    if(inspection.IsCancellationRequested || !BrowserLive()) return;
                    if(foreign is not null && !foreign.HasExited && foreign.Id==pid)
                    {
                        bool Absent()=>!core!.Environment.GetProcessInfos().Any(p=>p.ProcessId==pid);
                        if(Absent() && recheck()==pid && Absent() && !foreign.HasExited)
                            foreignSeen.TrySetResult();
                        return;
                    }
                    if(!observing || observed.Task.IsCompleted || pid==browser!.Id || !IsUtility(pid)) return;
                    Process candidate=Process.GetProcessById(pid);
                    bool retained=false;
                    try
                    {
                        _=candidate.SafeHandle;
                        if(!candidate.HasExited && recheck()==pid && IsUtility(pid) &&
                            !candidate.HasExited && BrowserLive() && !inspection.IsCancellationRequested)
                            retained=observed.TrySetResult(candidate);
                    }
                    finally {if(!retained) candidate.Dispose();}
                }
            },System.Windows.Threading.DispatcherPriority.Normal,inspection).Task.ConfigureAwait(false);
        });
        var server=ServeMarkerAsync(upstream,path,marker,
            ()=>{
                Interlocked.Increment(ref upstreamCount);
                return Volatile.Read(ref markerWindow)==1;
            },()=>Interlocked.Increment(ref housekeeping),()=>{
                if(Interlocked.Increment(ref markerCount)!=1)
                    throw new InvalidOperationException("Duplicate synthetic marker request.");
            },responseSent,stopServer.Token);

        void Revalidate(object? sender,object args)
        {
            lock(gate)
                if(armed && (utility is null || utility.HasExited || !BrowserLive() || !IsUtility(utility.Id)))
                    armed=false; // No substitute and no rearm.
        }

        bool opening=false;
        int expiredBaseline=-1;
        Exception? firstFailure=null;
        try
        {
            WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
            var options=new CoreWebView2EnvironmentOptions {ExclusiveUserDataFolderAccess=true,
                AdditionalBrowserArguments=$"--proxy-server=http://127.0.0.1:{relay.Port}"};
            var env=await CoreWebView2Environment.CreateAsync(null,folder,options).WaitAsync(token);
            RequireFolder(env,folder);
            var controller=env.CreateCoreWebView2ControllerOptions();
            controller.IsInPrivateModeEnabled=true;
            window.Content=view;
            window.Show();
            opening=true;
            await view.EnsureCoreWebView2Async(env,controller).WaitAsync(token);
            core=view.CoreWebView2 ?? throw new InvalidOperationException("Missing isolated frontend controller.");
            exit=new BrowserProcessExitWatch(core.Environment,core.BrowserProcessId);
            RequireFolder(core.Environment,folder);
            if(!core.Profile.IsInPrivateModeEnabled) throw new InvalidOperationException("Expected isolated InPrivate fixture.");
            browser=Process.GetProcessById(checked((int)core.BrowserProcessId));
            _=browser.SafeHandle;
            lock(gate) observing=true;
            string first=authority+"/unarmed-"+Guid.NewGuid().ToString("N");
            if(await WebViewFrontendGateSmoke.NavigateAsync(core,first,"cannot-arrive",token))
                throw new InvalidOperationException("Unarmed WebView2 navigation must fail.");
            utility=await observed.Task.WaitAsync(token);
            lock(gate) observing=false;
            AssertNoUpstream();
            // Verify the exact live process again immediately before arming.
            lock(gate)
            {
                if(!BrowserLive() || utility.HasExited || !IsUtility(utility.Id))
                    throw new InvalidOperationException("The observed Utility is no longer eligible.");
                core.Environment.ProcessInfosChanged+=Revalidate;
                armed=true;
            }

            // A real unrelated process is denied even while the exact Utility is armed.
            Process probe;
            lock(gate)
            {
                probe=StartForeign(relay.Port);
                foreign=probe;
            }
            using(probe)
            {
                try
                {
                    _=probe.SafeHandle;
                    await foreignSeen.Task.WaitAsync(token);
                    AssertNoUpstream();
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

            AssertNoUpstream();
            Volatile.Write(ref markerWindow,1);
            var markerNavigation=WebViewFrontendGateSmoke.NavigateAsync(core,authority+path,marker,token);
            if(await Task.WhenAny(markerNavigation,server)==server) await server;
            if(!await markerNavigation)
                throw new InvalidOperationException("The exact armed Utility did not navigate to the owned marker.");
            await responseSent.Task.WaitAsync(token);
            if(Volatile.Read(ref markerCount)!=1)
                throw new InvalidOperationException("The exact armed Utility did not receive exactly one owned marker.");
            lock(gate) armed=false;
            relay.Deny();
            Volatile.Write(ref markerWindow,0);
            expiredBaseline=Volatile.Read(ref upstreamCount);
            if(await WebViewFrontendGateSmoke.NavigateAsync(core,authority+"/expired-"+Guid.NewGuid().ToString("N"),"expired",token) ||
                Volatile.Read(ref upstreamCount)!=expiredBaseline || upstream.Pending())
                throw new InvalidOperationException("The retired test grant must not reach the owned upstream.");
        }
        catch(Exception ex) {firstFailure=ex;throw;}
        finally
        {
            lock(gate) {armed=false;observing=false;}
            relay.Deny();
            if(core is not null) core.Environment.ProcessInfosChanged-=Revalidate;
            try
            {
                try {view.Dispose();} finally {window.Close();}
                if(exit is not null)
                {
                    using var retirement=new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    await exit.WaitForNormalExitAsync(retirement.Token);
                    await relay.DisposeAsync();
                }
                else if(!opening) await relay.DisposeAsync();
            }
            catch(Exception) when(firstFailure is not null)
            {
                Console.Error.WriteLine("The fixture also failed normal browser/relay cleanup.");
            }
            finally
            {
                stopServer.Cancel();
                if(observed.Task.IsCompletedSuccessfully) observed.Task.Result.Dispose();
                exit?.Dispose();
                browser?.Dispose();
                try {await WebViewFrontendGateSmoke.DrainServerAsync(server,stopServer.Token);}
                catch(Exception) when(firstFailure is not null)
                {Console.Error.WriteLine("The marker server also failed; see the original test error.");}
            }
        }
        if(Volatile.Read(ref upstreamCount)!=expiredBaseline || upstream.Pending())
            throw new InvalidOperationException("Unexpected post-expiry upstream connection during retirement.");
        Console.WriteLine($"Rejected {Volatile.Read(ref housekeeping)} non-marker upstream request(s) in the armed marker phase.");
        Console.WriteLine("PASS same held port: unarmed Utility denied, armed foreign peer denied, exact pinned Utility returned owned marker; expired denied; normal retirement");

        void AssertNoUpstream()
        {
            if(Volatile.Read(ref upstreamCount)!=0 || upstream.Pending())
                throw new InvalidOperationException("A denied probe unexpectedly reached the upstream.");
        }
    }

    private static async Task ServeMarkerAsync(TcpListener upstream,string path,string marker,
        Func<bool> register,Action rejected,Action mark,TaskCompletionSource responseSent,CancellationToken token)
    {
        string host=WebViewFrontendGateSmoke.HostName;
        string absolute=$"http://{host}{path}";
        for(int accepted=0;accepted<24;accepted++)
        {
            using var socket=await upstream.AcceptTcpClientAsync(token);
            if(!register())
                throw new InvalidOperationException("Upstream connection arrived outside the armed marker phase.");
            using var stream=socket.GetStream();
            using var headerBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
            headerBudget.CancelAfter(TimeSpan.FromSeconds(2));
            var headerToken=headerBudget.Token;
            try
            {
                var first=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,headerToken);
                if(RequestLineMatches(first,"CONNECT "+host+":80"))
                {
                    // Terminate locally. There is no DNS lookup or outbound dial.
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),headerToken);
                    var tunneled=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,headerToken);
                    if(!RequestLineMatches(tunneled,"GET "+path) && !RequestLineMatches(tunneled,"GET "+absolute))
                    {rejected();continue;}
                }
                else if(!RequestLineMatches(first,"GET "+absolute))
                {rejected();continue;}
            }
            catch(IOException) {rejected();continue;}
            catch(OperationCanceledException) when(!token.IsCancellationRequested) {rejected();continue;}

            mark();
            string body=$"<html><title>{marker}</title></html>";
            byte[] response=System.Text.Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            await stream.WriteAsync(response,token);
            responseSent.TrySetResult();
            try {await stream.ReadAsync(new byte[1],token);}
            catch(IOException) { }
        }
        throw new InvalidOperationException("The armed marker phase exceeded its bounded connection budget.");
    }

    private static bool RequestLineMatches(string header,string expected)
    {
        int end=header.IndexOf("\r\n",StringComparison.Ordinal);
        return end>=0 && (header.AsSpan(0,end).SequenceEqual((expected+" HTTP/1.1").AsSpan()) ||
            header.AsSpan(0,end).SequenceEqual((expected+" HTTP/1.0").AsSpan()));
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

    private static void RequireFolder(CoreWebView2Environment environment,string folder)
    {
        if(!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.UserDataFolder)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The WebView2 runtime selected a different profile.");
    }
}
