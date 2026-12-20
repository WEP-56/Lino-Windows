using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// Native fixture only. The caller supplies its dedicated loopback upstream and
// the already running pinned child configured to reach only that fixture.
internal static class WebViewFrontendGateSmoke
{
    internal enum Result { BrowserPidVerified, RuntimeUtilityUnsupported }
    internal const string HostName="lino-webview-frontend.invalid";

    internal static async Task<Result> RunAsync(Process child,int backendPort,TcpListener upstream,
        string profileRoot,CancellationToken cancellationToken=default)
    {
        if (upstream.LocalEndpoint is not IPEndPoint endpoint || !endpoint.Address.Equals(IPAddress.Loopback))
            throw new ArgumentException("An already bound IPv4 loopback fixture is required.",nameof(upstream));

        using var budget=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        var token=budget.Token;
        using var serverStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        string nonce=Guid.NewGuid().ToString("N");
        string path="/managed-frontend-"+nonce, address="http://"+HostName+path;
        var space=Guid.NewGuid();
        string expectedFolder=Path.GetFullPath(Path.Combine(profileRoot,space.ToString("N")));
        Process? browser=null;
        BrowserProcessExitWatch? exit=null;
        var observations=new HashSet<int>();
        var gate=new object();
        bool authorized=false;
        int upstreamAccepted=0;
        var responseSent=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay=new OwnedLoopbackRelay(child,backendPort,pid=>
        {
            lock(gate)
            {
                if(browser is null) return false; // No authorization during startup.
                if(observations.Count<16) observations.Add(pid);
                bool allow=pid==browser.Id && !browser.HasExited;
                authorized |= allow;
                return allow;
            }
        });

        var server=ServeAsync(upstream,path,nonce,()=>Interlocked.Exchange(ref upstreamAccepted,1),responseSent,serverStop.Token);
        using var surface=new TabSurface {
            ProfileRoot=profileRoot,
            ProxyForSpace=id => id==space.ToString("D") ? $"http://127.0.0.1:{relay.Port}" :
                throw new InvalidOperationException("Unexpected fixture Space.")
        };
        var window=new Window { Content=surface,Width=520,Height=320,ShowInTaskbar=false,ShowActivated=false };
        bool initializationStarted=false;
        Result result;
        try
        {
            window.Show();
            initializationStarted=true;
            await surface.ShowAsync(space.ToString("D"),"managed-frontend",null).WaitAsync(token);
            var core=((Grid)surface.Content).Children.OfType<WebView2>().Single().CoreWebView2
                ?? throw new InvalidOperationException("The managed frontend fixture could not start WebView2.");
            var environment=core.Environment;
            uint pid=core.BrowserProcessId;
            exit=new BrowserProcessExitWatch(environment,pid);
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.UserDataFolder)),
                Path.TrimEndingDirectorySeparator(expectedFolder),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WebView2 did not open the exact disposable frontend profile.");

            var process=Process.GetProcessById(checked((int)pid));
            try
            {
                _=process.SafeHandle; // Pin the identity, rather than trusting a cached PID.
                if (process.HasExited || core.BrowserProcessId!=pid)
                    throw new InvalidOperationException("The observed browser process changed before authorization.");
                lock(gate) browser=process;
            }
            catch {process.Dispose();throw;}

            var navigation=await NavigateAsync(core,address,nonce,token);
            if(navigation)
            {
                await (await Task.WhenAny(server,responseSent.Task).WaitAsync(token));
                if(!responseSent.Task.IsCompletedSuccessfully)
                    throw new InvalidOperationException("The owned fixture did not send the complete synthetic response.");
                lock(gate)
                    if(!authorized || !observations.Contains(checked((int)pid)) || Volatile.Read(ref upstreamAccepted)!=1)
                        throw new InvalidOperationException("Successful navigation did not prove the authorized browser PID and exact upstream.");
                result=Result.BrowserPidVerified;
            }
            else
            {
                relay.Deny();
                serverStop.Cancel();
                await DrainServerAsync(server,serverStop.Token);
                var processes=environment.GetProcessInfos();
                int[] observed;
                bool allowed;
                lock(gate) {observed=observations.ToArray();allowed=authorized;}
                // This classification never grants a Runtime Utility (or any
                // other process) permission. A timeout is not this outcome.
                bool observedRuntimeUtility=processes.Any(info=>info.Kind==CoreWebView2ProcessKind.Utility &&
                    info.ProcessId!=checked((int)pid) && observed.Contains(info.ProcessId));
                if (allowed || !observedRuntimeUtility || Volatile.Read(ref upstreamAccepted)!=0 || upstream.Pending())
                    throw new InvalidOperationException($"Frontend route failed without a proved, isolated Utility mismatch (browser {pid}; observed {string.Join(",",observed)}).");
                result=Result.RuntimeUtilityUnsupported;
            }
        }
        finally
        {
            relay.Deny();
            serverStop.Cancel();
            try
            {
                try { surface.Dispose(); } finally {window.Close();}
                if (exit is not null)
                {
                    // Even a failed probe must not release the port while the
                    // retired test browser may still hold its configured route.
                    using var retirement=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await exit.WaitForNormalExitAsync(retirement.Token);
                    await relay.DisposeAsync();
                }
                else if(!initializationStarted) await relay.DisposeAsync();
                // If a browser was started but retirement cannot be proved,
                // leave the inactive listener held until this disposable host exits.
            }
            finally
            {
                exit?.Dispose();
                browser?.Dispose();
                await DrainServerAsync(server,serverStop.Token);
            }
        }

        Console.WriteLine(result==Result.BrowserPidVerified
            ? "PASS exact WebView2 browser PID reached the owned frontend and synthetic upstream"
            : "UNSUPPORTED WebView2 Runtime Utility owned the front connection; no upstream traffic; browser retired normally");
        return result;
    }

    internal static async Task<bool> NavigateAsync(CoreWebView2 core,string address,string title,CancellationToken token)
    {
        ulong id=0;
        var load=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var titleSeen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Starting(object? _,CoreWebView2NavigationStartingEventArgs e) { if(e.Uri==address) id=e.NavigationId; }
        void Completed(object? _,CoreWebView2NavigationCompletedEventArgs e)
        { if(id!=0 && e.NavigationId==id) load.TrySetResult(e.IsSuccess); }
        void TitleChanged(object? _,object e) { if(core.DocumentTitle==title) titleSeen.TrySetResult(); }
        core.NavigationStarting+=Starting;
        core.NavigationCompleted+=Completed;
        core.DocumentTitleChanged+=TitleChanged;
        try
        {
            core.Navigate(address);
            if(!await load.Task.WaitAsync(token)) return false;
            if(core.DocumentTitle!=title) await titleSeen.Task.WaitAsync(token);
            return true;
        }
        finally
        {
            core.NavigationStarting-=Starting;
            core.NavigationCompleted-=Completed;
            core.DocumentTitleChanged-=TitleChanged;
        }
    }

    internal static async Task ServeAsync(TcpListener upstream,string path,string title,Action accepted,TaskCompletionSource responseSent,CancellationToken token)
    {
        using var socket=await upstream.AcceptTcpClientAsync(token);
        accepted();
        using var stream=socket.GetStream();
        var connect=await ReadHeaderAsync(stream,token);
        if(!connect.StartsWith($"CONNECT {HostName}:80 HTTP/1.",StringComparison.Ordinal))
            throw new InvalidOperationException("Expected a CONNECT only for the fixed synthetic authority.");
        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),token);
        var request=await ReadHeaderAsync(stream,token);
        if(!request.StartsWith($"GET {path} HTTP/1.",StringComparison.Ordinal) &&
           !request.StartsWith($"GET http://{HostName}{path} HTTP/1.",StringComparison.Ordinal))
            throw new InvalidOperationException("Expected only the unique synthetic frontend request.");

        string body=$"<html><title>{title}</title></html>";
        byte[] response=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        await stream.WriteAsync(response,token);
        responseSent.TrySetResult();
        // Keep the upstream open until the browser confirms receipt. This
        // fixture intentionally does not depend on TCP half-close behavior.
        byte[] one=new byte[1];
        try { await stream.ReadAsync(one,token); }
        catch (IOException) { } // Closing an already served tunnel is expected.
    }

    internal static async Task DrainServerAsync(Task server,CancellationToken token)
    {
        try { await server; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal static async Task<string> ReadHeaderAsync(Stream stream,CancellationToken token)
    {
        var buffer=new byte[4096];
        for (int i=0;i<buffer.Length;i++)
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(i,1),token);
            if(i>=3 && buffer.AsSpan(i-3,4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buffer,0,i+1);
        }
        throw new IOException("Synthetic upstream header exceeded 4096 bytes.");
    }
}
