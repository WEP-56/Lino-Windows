using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// Observation only. This front listener never reads, writes or opens a backend.
internal static class ExclusiveWebViewPeerSmoke
{
    internal const string Switch="--exclusive-webview-peer";
    internal const string ChildSwitch="--exclusive-webview-peer-child";
    private const string Address="http://lino-webview-peer.invalid/identity";

    internal static async Task RunAsync()
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        string folder=Path.Combine(Path.GetTempPath(),"Lino-Exclusive-WebView-Peer-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var listener=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        listener.ExclusiveAddressUse=true;
        listener.Bind(new IPEndPoint(IPAddress.Loopback,0));
        listener.Listen(8);
        int port=((IPEndPoint)listener.LocalEndPoint!).Port;
        using var view=new WebView2();
        var window=new Window { Content=view,Width=360,Height=240,ShowInTaskbar=false,ShowActivated=false };
        BrowserProcessExitWatch? retirement=null;
        var navigation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool passed=false;
        try
        {
            WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
            var environment=await CoreWebView2Environment.CreateAsync(null,folder,new CoreWebView2EnvironmentOptions {
                ExclusiveUserDataFolderAccess=true,AdditionalBrowserArguments=$"--proxy-server=http://127.0.0.1:{port}"
            }).WaitAsync(token);
            RequireFolder(environment,folder);
            var options=environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=true;
            window.Show();
            await view.EnsureCoreWebView2Async(environment,options).WaitAsync(token);
            var core=view.CoreWebView2 ?? throw new InvalidOperationException("No WebView2 controller.");
            uint browserId=core.BrowserProcessId;
            retirement=new BrowserProcessExitWatch(environment,browserId);
            RequireFolder(core.Environment,folder);
            if(!core.Profile.IsInPrivateModeEnabled)
                throw new InvalidOperationException("The owning controller is not InPrivate.");
            using var browser=Process.GetProcessById(checked((int)browserId));
            _=browser.SafeHandle;
            void Anchor()
            {
                window.Dispatcher.VerifyAccess();
                if(browser.HasExited || core.BrowserProcessId!=browserId)
                    throw new InvalidOperationException("The owning browser anchor changed.");
            }

            await CheckForeignAsync(listener,environment,port,Anchor,token);
            ulong? navigationId=null;
            core.NavigationStarting+=(_,e)=>{if(e.Uri==Address) navigationId=e.NavigationId;};
            core.NavigationCompleted+=(_,e)=>{if(e.NavigationId==navigationId) navigation.TrySetResult(e.IsSuccess);};
            core.Navigate(Address);
            int utility=0;
            for(int attempts=0;attempts<16 && utility==0;attempts++)
            {
                using var front=await listener.AcceptAsync(token);
                int? peer=await ObservePeerAsync(front,token);
                if(peer is null || peer==browser.Id) continue;
                Anchor();
                if(!IsUtility(environment,peer.Value)) continue;
                using var candidate=Process.GetProcessById(peer.Value);
                _=candidate.SafeHandle;
                if(!candidate.HasExited && LoopbackTcpOwner.TryGetPeerProcessId(front)==peer &&
                   IsUtility(environment,peer.Value) && !candidate.HasExited)
                {
                    Anchor();
                    utility=peer.Value;
                }
                // All accepted sockets close without reading or writing data.
            }
            if(utility==0)
                throw new InvalidOperationException("A held live same-environment Utility tuple was not observed.");
            // Chromium can retry a failed proxy connection. Keep denying those
            // connections without granting or reading while navigation finishes.
            using var draining=CancellationTokenSource.CreateLinkedTokenSource(token);
            var drain=RejectRetriesAsync(listener,draining.Token);
            bool navigationSucceeded;
            try {navigationSucceeded=await navigation.Task.WaitAsync(token);}
            finally {draining.Cancel();await drain;}
            if(navigationSucceeded)
                throw new InvalidOperationException("Expected a held live same-environment Utility tuple and failed synthetic navigation.");
            Console.WriteLine($"OBSERVED isolated WebView2 Utility PID {utility}; denied; no backend");
            passed=true;
        }
        finally
        {
            try {view.Dispose();} finally {window.Close();}
            if(retirement is not null)
            {
                using(retirement)
                using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    await retirement.WaitForNormalExitAsync(stop.Token);
            }
        }
        if(passed)
        {
            try {Directory.Delete(folder,recursive:true);}
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
    }

    private static async Task CheckForeignAsync(Socket listener,CoreWebView2Environment environment,int port,
        Action anchor,CancellationToken token)
    {
        string executable=Environment.ProcessPath ?? throw new InvalidOperationException("No fixture executable.");
        var start=new ProcessStartInfo(executable) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        if(Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ExclusiveWebViewPeerSmoke).Assembly.Location);
        start.ArgumentList.Add(ChildSwitch);
        start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var foreign=Process.Start(start) ?? throw new InvalidOperationException("Could not start peer control.");
        try
        {
            _=foreign.SafeHandle;
            if(foreign.Id==Environment.ProcessId || foreign.HasExited)
                throw new InvalidOperationException("Peer control did not start independently.");
            bool verified=false;
            for(int attempts=0;attempts<16 && !verified;attempts++)
            {
                using var front=await listener.AcceptAsync(token);
                if(await ObservePeerAsync(front,token)!=foreign.Id) continue;
                anchor();
                if(environment.GetProcessInfos().Any(item=>item.ProcessId==foreign.Id) ||
                   LoopbackTcpOwner.TryGetPeerProcessId(front)!=foreign.Id ||
                   environment.GetProcessInfos().Any(item=>item.ProcessId==foreign.Id) || foreign.HasExited)
                    throw new InvalidOperationException("Negative control was not a live foreign tuple excluded by the owning environment.");
                anchor();
                verified=true;
            }
            if(!verified) throw new InvalidOperationException("The foreign fixture process did not reach the listener.");
            await foreign.StandardInput.WriteLineAsync("done".AsMemory(),token);
            await foreign.StandardInput.FlushAsync(token);
            await foreign.WaitForExitAsync(token);
            if(foreign.ExitCode!=0) throw new InvalidOperationException("The foreign fixture process failed.");
        }
        finally
        {
            if(!foreign.HasExited)
            {
                foreign.Kill(); // Only this fixture's child.
                await foreign.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    internal static int RunChild(string rawPort)
    {
        if(!int.TryParse(rawPort,out int port) || port is < 1 or > 65535 || !Console.IsInputRedirected) return 1;
        try
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,port),stop.Token).AsTask().GetAwaiter().GetResult();
            using var input=new StreamReader(Console.OpenStandardInput());
            return input.ReadLineAsync(stop.Token).AsTask().GetAwaiter().GetResult()=="done" ? 0 : 1;
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or SocketException or Win32Exception)
        {Console.Error.WriteLine(ex.Message);return 1;}
    }

    private static async Task RejectRetriesAsync(Socket listener,CancellationToken token)
    {
        try
        {
            while(!token.IsCancellationRequested)
                using(await listener.AcceptAsync(token).ConfigureAwait(false)) { }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
    }

    private static async Task<int?> ObservePeerAsync(Socket front,CancellationToken token)
    {
        var elapsed=Stopwatch.StartNew();
        do
        {
            if(LoopbackTcpOwner.TryGetPeerProcessId(front) is int peer) return peer;
            await Task.Delay(20,token);
        } while(elapsed.ElapsedMilliseconds<400);
        return null;
    }

    private static bool IsUtility(CoreWebView2Environment environment,int pid)=>
        environment.GetProcessInfos().Count(item=>item.ProcessId==pid && item.Kind==CoreWebView2ProcessKind.Utility)==1;

    private static void RequireFolder(CoreWebView2Environment environment,string path)
    {
        if(!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.UserDataFolder)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The owning controller did not use the exact disposable UDF.");
    }
}
