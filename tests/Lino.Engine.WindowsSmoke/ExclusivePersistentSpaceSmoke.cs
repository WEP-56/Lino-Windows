using System.IO;
using System.Text.Json;
using System.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// Tests the native persistent profile primitive, not a managed product route.
internal static class ExclusivePersistentSpaceSmoke
{
    private const string Prefix="Lino-Exclusive-Persistent-Smoke-";
    private const string StorageKey="lino_exclusive_persistent_fixture";

    internal static async Task RunAsync(Fixture fixture)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=budget.Token;
        string root=Path.Combine(Path.GetTempPath(),Prefix+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string aFolder=Path.Combine(root,"space-a"),bFolder=Path.Combine(root,"space-b");
        string url=fixture.Url+"probe?exclusive-persistent="+Guid.NewGuid().ToString("N");
        bool passed=false;
        try
        {
            // Keep B alive across A's exact normal exit and reopening.
            await using (var b=new View())
            {
                await b.OpenAsync(bFolder,url,token);
                uint bPid=b.Core.BrowserProcessId;
                await using (var a=new View())
                {
                    await a.OpenAsync(aFolder,url,token);
                    if (a.Core.BrowserProcessId==bPid)
                        throw new InvalidOperationException("Distinct exclusive normal profiles shared a browser process.");
                    await SeedAsync(a.Core,"A",token);
                    await CheckAsync(b.Core,null,url,token);
                    await SeedAsync(b.Core,"B",token);
                    await CheckAsync(a.Core,"A",url,token);
                    Console.WriteLine("PASS independent exclusive normal Spaces retain different browser state while both are live");
                }
                // View disposal already waited for the exact old A PID.
                await using (var reopenedA=new View())
                {
                    await reopenedA.OpenAsync(aFolder,url,token);
                    await CheckAsync(reopenedA.Core,"A",url,token);
                    await CheckAsync(b.Core,"B",url,token);
                    if (b.Core.BrowserProcessId!=bPid || reopenedA.Core.BrowserProcessId==bPid)
                        throw new InvalidOperationException("The distinct live Space did not remain independently attached.");
                    Console.WriteLine("PASS exact normal retirement allows exclusive A to reopen the same UDF with persistent cookie/storage; B unchanged");
                }
            }
            passed=true;
        }
        finally
        {
            // Successful scope disposal establishes that all known browsers exited.
            // Any uncertain retirement keeps the exact synthetic folder untouched.
            if (passed && Directory.Exists(root) && Path.IsPathFullyQualified(root) &&
                Path.GetFileName(root).StartsWith(Prefix,StringComparison.Ordinal) &&
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)==0)
            {
                try { Directory.Delete(root,recursive:true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Console.WriteLine($"Exclusive persistent fixture profile still in use: {root}"); }
            }
        }
    }

    internal static Task<string> SeedAsync(CoreWebView2 core,string marker,CancellationToken token) =>
        core.ExecuteScriptAsync($"localStorage.setItem('{StorageKey}','{marker}');"+
            $"document.cookie='{StorageKey}={marker}; Max-Age=900; Path=/; SameSite=Lax';").WaitAsync(token);

    internal static async Task CheckAsync(CoreWebView2 core,string? expected,string url,CancellationToken token)
    {
        string? stored=JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
            $"localStorage.getItem('{StorageKey}')").WaitAsync(token));
        if (stored!=expected)
            throw new InvalidOperationException($"Unexpected synthetic exclusive localStorage; expected {expected ?? "empty"}.");
        await CheckCookieAsync(core,expected,url,token);
    }

    internal static async Task CheckCookieAsync(CoreWebView2 core,string? expected,string url,CancellationToken token)
    {
        var cookie=(await core.CookieManager.GetCookiesAsync(url).WaitAsync(token))
            .SingleOrDefault(value=>value.Name==StorageKey);
        if (cookie?.Value!=expected)
            throw new InvalidOperationException($"Unexpected synthetic exclusive cookie; expected {expected ?? "empty"}.");
    }

    internal sealed class View : IAsyncDisposable
    {
        private readonly WebView2 view=new();
        private readonly Window window=new(){ Width=360,Height=240,ShowInTaskbar=false,ShowActivated=false };
        private BrowserProcessExitWatch? exit;
        internal CoreWebView2 Core => view.CoreWebView2 ??
            throw new InvalidOperationException("No normal exclusive browser controller.");

        internal async Task OpenAsync(string folder,string address,CancellationToken token)
        {
            WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
            var environment=await CoreWebView2Environment.CreateAsync(null,folder,
                new CoreWebView2EnvironmentOptions{ExclusiveUserDataFolderAccess=true}).WaitAsync(token);
            RequireFolder(environment,folder);
            var options=environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=false;
            window.Content=view;
            window.Show();
            await view.EnsureCoreWebView2Async(environment,options).WaitAsync(token);
            var core=Core;
            exit=new BrowserProcessExitWatch(core.Environment,core.BrowserProcessId);
            RequireFolder(core.Environment,folder);
            if (core.Profile.IsInPrivateModeEnabled)
                throw new InvalidOperationException("The normal exclusive test opened an InPrivate controller.");

            var done=new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Complete(object? sender,CoreWebView2NavigationCompletedEventArgs e)
            {
                if (core.Source==address) done.TrySetResult(e);
            }
            core.NavigationCompleted+=Complete;
            try
            {
                core.Navigate(address);
                var result=await done.Task.WaitAsync(token);
                if (!result.IsSuccess) throw new InvalidOperationException($"Exclusive persistent loopback navigation failed: {result.WebErrorStatus}.");
            }
            finally { core.NavigationCompleted-=Complete; }
        }

        private static void RequireFolder(CoreWebView2Environment environment,string folder)
        {
            static string Normalize(string name)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(name));
            if (!string.Equals(Normalize(environment.UserDataFolder),Normalize(folder),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WebView2 opened a different exclusive UDF.");
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                try { view.Dispose(); }
                finally { window.Close(); }
                if (exit is not null)
                {
                    using var retirement=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await exit.WaitForNormalExitAsync(retirement.Token);
                }
            }
            finally { exit?.Dispose(); }
        }
    }
}
