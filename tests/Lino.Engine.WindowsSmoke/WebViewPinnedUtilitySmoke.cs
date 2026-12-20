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
        int upstreamCount=0;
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
        var server=WebViewFrontendGateSmoke.ServeAsync(upstream,path,marker,
            ()=>Interlocked.Increment(ref upstreamCount),responseSent,stopServer.Token);

        void Revalidate(object? sender,object args)
        {
            lock(gate)
                if(armed && (utility is null || utility.HasExited || !BrowserLive() || !IsUtility(utility.Id)))
                    armed=false; // No substitute and no rearm.
        }

        bool opening=false;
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

            if(!await WebViewFrontendGateSmoke.NavigateAsync(core,authority+path,marker,token))
                throw new InvalidOperationException("The exact armed Utility did not reach the owned marker.");
            await responseSent.Task.WaitAsync(token);
            if(Volatile.Read(ref upstreamCount)!=1) throw new InvalidOperationException("Exactly one marker request was expected.");
            lock(gate) armed=false;
            relay.Deny();
            if(await WebViewFrontendGateSmoke.NavigateAsync(core,authority+"/expired-"+Guid.NewGuid().ToString("N"),"expired",token) ||
                Volatile.Read(ref upstreamCount)!=1 || upstream.Pending())
                throw new InvalidOperationException("The retired test grant must not reach the owned upstream.");
        }
        finally
        {
            lock(gate) {armed=false;observing=false;}
            relay.Deny();
            stopServer.Cancel();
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
            finally
            {
                if(observed.Task.IsCompletedSuccessfully) observed.Task.Result.Dispose();
                exit?.Dispose();
                browser?.Dispose();
                await WebViewFrontendGateSmoke.DrainServerAsync(server,stopServer.Token);
            }
        }
        Console.WriteLine("PASS same held port: unarmed Utility denied, armed foreign peer denied, exact pinned Utility returned owned marker; expired denied; normal retirement");

        void AssertNoUpstream()
        {
            if(Volatile.Read(ref upstreamCount)!=0 || upstream.Pending())
                throw new InvalidOperationException("A denied probe unexpectedly reached the upstream.");
        }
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
