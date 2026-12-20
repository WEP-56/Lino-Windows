using System.Diagnostics;
using System.IO;
using System.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// An ownership fixture only: no navigation, proxy, process grants or real profiles.
internal static class ExclusiveWebViewUdfSmoke
{
    internal const string Switch="--exclusive-webview-udf";
    internal const string ChildSwitch="--exclusive-webview-udf-child";
    private const string RootPrefix="Lino-Exclusive-WebView-Udf-";
    private const string Verified="PASS differential exclusive UDF check";
    private const string Occupied="OCCUPIED";
    private const string RetiredSignal="OWNER_RETIRED";
    private const int Unexpected=unchecked((int)0x8000FFFF);
    // HRESULT_FROM_WIN32(ERROR_INVALID_STATE), documented for exclusive UDF contention.
    private const int ExclusiveControllerDenied=unchecked((int)0x8007139F);

    internal static async Task RunAsync(CancellationToken cancellationToken=default)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        string root=Path.Combine(Path.GetTempPath(),RootPrefix+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        bool success=false;
        try
        {
            await using (var owner=new FixtureView())
            {
                await owner.OpenAsync(ProfilePath(root,"owner"),expectDenied:false,token);
                var browser=owner.BrowserPid;
                await RunOtherProcessAsync(root,async ()=>{
                    if (owner.BrowserPid!=browser || owner.Retired)
                        throw new InvalidOperationException("The original browser did not remain live throughout the child probe.");
                    await owner.DisposeAsync();
                },token);
            }
            success=true; // All positive browsers have retired normally.
            Console.WriteLine(Verified);
        }
        finally
        {
            if(success)
            {
                ValidateRoot(root);
                try {Directory.Delete(root,recursive:true);}
                catch(IOException) { /* The disposable runtime may briefly retain diagnostic files. */ }
                catch(UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task RunOtherProcessAsync(string root,Func<Task> retireOwner,CancellationToken token)
    {
        string executable=Environment.ProcessPath ?? throw new InvalidOperationException("No fixture executable.");
        var start=new ProcessStartInfo(executable) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ExclusiveWebViewUdfSmoke).Assembly.Location);
        start.ArgumentList.Add(ChildSwitch);
        start.ArgumentList.Add(root);
        using var child=Process.Start(start) ?? throw new InvalidOperationException("Could not start the exclusive-UDF child.");
        if (child.Id==Environment.ProcessId)
            throw new InvalidOperationException("The contender must be a different OS process.");
        var errors=child.StandardError.ReadToEndAsync(token);
        try
        {
            // Keep the exact contender alive across normal retirement of the owner.
            string? denial=await child.StandardOutput.ReadLineAsync(token);
            if (denial!=$"{Occupied} {child.Id} 0x{ExclusiveControllerDenied:X8}" &&
                denial!=$"{Occupied} {child.Id} 0x{Unexpected:X8}")
            {
                await child.WaitForExitAsync(token);
                throw new InvalidOperationException($"Unexpected occupied-UDF report ({child.ExitCode}): {denial} {await errors}");
            }
            await retireOwner();
            await child.StandardInput.WriteLineAsync(RetiredSignal.AsMemory(),token);
            await child.StandardInput.FlushAsync(token);

            var output=child.StandardOutput.ReadToEndAsync(token);
            await child.WaitForExitAsync(token);
            string text=await output;
            string error=await errors;
            if (child.ExitCode!=0 || text.Trim()!=$"{Verified} {child.Id}")
                throw new InvalidOperationException($"Exclusive-UDF child did not prove the check ({child.ExitCode}): {error}");
            Console.WriteLine(denial);
        }
        finally
        {
            if(!child.HasExited)
            {
                child.Kill(); // Only the fixture process launched above, never an enumerated PID.
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    // Call from the existing [STAThread] Main before creating its Application.
    internal static int RunChild(string root)
    {
        ValidateRoot(root);
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_)=>{
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var token=deadline.Token;
                await using (var control=new FixtureView())
                    await control.OpenAsync(ProfilePath(root,"control"),expectDenied:false,token);
                string sameFolder=ProfilePath(root,"owner");
                int denial;
                await using (var competing=new FixtureView())
                    denial=await competing.OpenAsync(sameFolder,expectDenied:true,token);
                Console.WriteLine($"{Occupied} {Environment.ProcessId} 0x{denial:X8}");
                Console.Out.Flush();
                using var input=new StreamReader(Console.OpenStandardInput());
                if (await input.ReadLineAsync(token)!=RetiredSignal)
                    throw new InvalidOperationException("The parent did not confirm normal owner retirement.");
                await using (var retry=new FixtureView())
                    await retry.OpenAsync(sameFolder,expectDenied:false,token);
                Console.WriteLine($"{Verified} {Environment.ProcessId}");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static void ValidateRoot(string root)
    {
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string name=Path.GetFileName(full);
        string temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!Path.IsPathFullyQualified(root) || !string.Equals(Path.GetDirectoryName(full),temp,StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(RootPrefix,StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[RootPrefix.Length..],"N",out _) ||
            (File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("The UDF fixture root is not a dedicated temporary directory.");
    }

    private static string ProfilePath(string root,string name)
    {
        ValidateRoot(root);
        string path=Path.Combine(root,name);
        if(Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("A fixture profile cannot be a reparse point.");
        return path;
    }

    private sealed class FixtureView : IAsyncDisposable
    {
        private readonly WebView2 view=new();
        private readonly Window window=new() { Width=360,Height=240,ShowInTaskbar=false,ShowActivated=false };
        private BrowserProcessExitWatch? exit;
        private bool disposed;

        internal bool Retired => exit?.HasExited==true;
        internal uint BrowserPid => view.CoreWebView2?.BrowserProcessId ??
            throw new InvalidOperationException("The fixture has no browser controller.");

        internal async Task<int> OpenAsync(string folder,bool expectDenied,CancellationToken token)
        {
            // Use the route-strict check to reject appended browser arguments
            // and UDF overrides. This fixture does not configure a network route.
            WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
            var environment=await CoreWebView2Environment.CreateAsync(null,folder,
                new CoreWebView2EnvironmentOptions { ExclusiveUserDataFolderAccess=true }).WaitAsync(token);
            if (!SameFolder(environment.UserDataFolder,folder))
                throw new InvalidOperationException("The environment selected a different fixture UDF.");
            var options=environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=true;
            window.Content=view;
            window.Show();
            try { await view.EnsureCoreWebView2Async(environment,options).WaitAsync(token); }
            // E_UNEXPECTED is fixture evidence only with both positive controls.
            catch (Exception ex) when (expectDenied && (ex.HResult is ExclusiveControllerDenied or Unexpected))
            {
                return ex.HResult;
            }

            var core=view.CoreWebView2 ?? throw new InvalidOperationException("Controller completed without a CoreWebView2.");
            exit=new BrowserProcessExitWatch(core.Environment,core.BrowserProcessId);
            if (expectDenied) throw new InvalidOperationException("A separate process acquired the occupied exclusive UDF.");
            if(!core.Profile.IsInPrivateModeEnabled || !SameFolder(core.Environment.UserDataFolder,folder))
                throw new InvalidOperationException("The controller did not open its exact isolated InPrivate profile.");
            return 0;
        }

        public async ValueTask DisposeAsync()
        {
            if(disposed) return;
            disposed=true;
            try
            {
                try {view.Dispose();} finally {window.Close();}
                if(exit is not null)
                {
                    using var retirement=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await exit.WaitForNormalExitAsync(retirement.Token);
                }
            }
            finally {exit?.Dispose();}
        }

        private static bool SameFolder(string a,string b) =>
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                          Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);
    }
}
