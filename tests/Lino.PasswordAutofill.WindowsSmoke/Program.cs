using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Lino.PasswordAutofill.WindowsSmoke;

internal static class Program
{
    private static readonly Guid Space=Guid.NewGuid();
    private const string Tab="synthetic-password-tab";

    [STAThread]
    private static int Main()
    {
        if(!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
        {
            Console.WriteLine("UNSUPPORTED: requires a disposable interactive GitHub-hosted Windows session.");
            return 78;
        }
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try
            {
                await RunAsync();
                Console.WriteLine("PASS: native Save, exact normal browser retirement, and exact synthetic autofill after reopen.");
                app.Shutdown(0);
            }
            catch(FixtureUnsupported error)
            {
                Console.WriteLine("UNSUPPORTED: "+error.Message);
                app.Shutdown(78);
            }
            catch(Exception error)
            {
                Console.Error.WriteLine("FAIL: "+error.GetType().Name+" (see the last fixture phase).");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static async Task RunAsync()
    {
        RejectRuntimeOverrides();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(85));
        var token=deadline.Token;
        await using var site=new SyntheticLogin();
        var root=Directory.CreateTempSubdirectory("Lino-Synthetic-Password-");
        Console.WriteLine("Phase: verify exact UIA host window and type fake credentials into the owned form.");
        await using(var initial=new FixtureWindow(root.FullName,site.Origin))
        {
            await initial.OpenAsync("/seed",token);
            await initial.FocusFieldAsync("user");
            OwnedDesktop.Type(initial.Hwnd,site.User);
            OwnedDesktop.Tap(initial.Hwnd,0x09); // Tab: browser focus moves like real input.
            if(!await initial.PageBooleanAsync("document.activeElement?.id==='pass'"))
                throw new InvalidOperationException("The own synthetic password field did not get focus.");
            OwnedDesktop.Type(initial.Hwnd,site.Password);
            OwnedDesktop.Tap(initial.Hwnd,0x0d);
            if(!await site.Seed.Task.WaitAsync(TimeSpan.FromSeconds(12),token))
                throw new InvalidOperationException("The owned form did not receive the exact synthetic seed.");
            await initial.WaitForPageAsync("/complete",token);

            Console.WriteLine("Phase: invoke only a native Save button in the verified password flyout.");
            if(!await PollAsync(bounded=>OwnedDesktop.TrySaveAsync(initial.Hwnd,initial.BrowserId,bounded),
                TimeSpan.FromSeconds(10),token))
                throw new FixtureUnsupported("could not safely attribute a native Save control to the exact browser HWND/PID");
            if(!await PollAsync(async bounded=>!await OwnedDesktop.SavePromptVisibleAsync(initial.Hwnd,initial.BrowserId,bounded),
                TimeSpan.FromSeconds(4),token))
                throw new InvalidOperationException("The native Save prompt did not close after invocation.");
        } // Dispose controller and prove exact normal browser retirement before reopening.

        Console.WriteLine("Phase: reopen the same disposable UDF. No password or username is typed in this phase.");
        await using(var reopened=new FixtureWindow(root.FullName,site.Origin))
        {
            await reopened.OpenAsync("/fill",token);
            const string filled="Boolean(document.getElementById('user')?.value && document.getElementById('pass')?.value)";
            if(!await PollAsync(_=>reopened.PageBooleanAsync(filled),TimeSpan.FromSeconds(1),token))
            {
                await reopened.FocusFieldAsync("user");
                OwnedDesktop.Tap(reopened.Hwnd,0x28); // Open native suggestions.
                if(!await PollAsync(async bounded=>await reopened.PageBooleanAsync(filled) ||
                    await OwnedDesktop.TrySuggestionAsync(reopened.Hwnd,reopened.BrowserId,site.User,bounded),
                    TimeSpan.FromSeconds(8),token))
                    throw new FixtureUnsupported("could not safely attribute the exact synthetic account suggestion to the reopened browser");
            }
            if(!await PollAsync(_=>reopened.PageBooleanAsync(filled),TimeSpan.FromSeconds(4),token))
                throw new InvalidOperationException("The selected native suggestion did not fill both owned fields.");
            OwnedDesktop.Tap(reopened.Hwnd,0x1b); // Dismiss native menu, if still open.
            await reopened.FocusFieldAsync("pass");
            OwnedDesktop.Tap(reopened.Hwnd,0x0d);
            if(!await site.Autofill.Task.WaitAsync(TimeSpan.FromSeconds(12),token))
                throw new InvalidOperationException("The submitted autofill was not the exact synthetic account.");
        }

        if(root.Exists && (root.Attributes&FileAttributes.ReparsePoint)==0)
            try {root.Delete(recursive:true);}
            catch(IOException) { } // The disposable hosted VM is the cleanup fallback.
            catch(UnauthorizedAccessException) { }
    }

    private static async Task<bool> PollAsync(Func<CancellationToken,Task<bool>> read,TimeSpan limit,CancellationToken caller)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(caller);
        budget.CancelAfter(limit);
        try
        {
            while(true)
            {
                budget.Token.ThrowIfCancellationRequested();
                if(await read(budget.Token).WaitAsync(budget.Token)) return true;
                await Task.Delay(80,budget.Token);
            }
        }
        catch(OperationCanceledException) when(!caller.IsCancellationRequested) {return false;}
    }

    private static void RejectRuntimeOverrides()
    {
        foreach(string key in new[]{"USER_DATA_FOLDER","ADDITIONAL_BROWSER_ARGUMENTS","BROWSER_EXECUTABLE_FOLDER"})
        {
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_"+key)))
                throw new FixtureUnsupported("WebView2 environment override present; no profile opened");
        }
        string executable=Path.GetFileName(Environment.ProcessPath) ?? "Lino.PasswordAutofill.WindowsSmoke.exe";
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        {
            using var root=RegistryKey.OpenBaseKey(hive,RegistryView.Default);
            foreach(string property in new[]{"UserDataFolder","AdditionalBrowserArguments","BrowserExecutableFolder"})
            {
                using var key=root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\"+property);
                if(key?.GetValue(executable) is string {Length:>0} || key?.GetValue("*") is string {Length:>0})
                    throw new FixtureUnsupported("WebView2 policy override present; no profile opened");
            }
        }
    }

    private sealed class FixtureWindow : IAsyncDisposable
    {
        private readonly Window window=new() {Width=560,Height=420,Title="Lino synthetic password fixture"};
        private readonly TabSurface surface;
        private readonly string folder,origin;
        private readonly TaskCompletionSource<CoreWebView2BrowserProcessExitKind> exited=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process? process;
        private CoreWebView2? core;
        private WebView2? view;
        private bool sentinelSeen;
        internal nint Hwnd {get;private set;}
        internal int BrowserId=>process?.Id ?? throw new InvalidOperationException("No fixture browser identity.");

        internal FixtureWindow(string root,string origin)
        {
            this.origin=origin;
            folder=Path.Combine(root,Space.ToString("N"));
            surface=new TabSurface {ProfileRoot=root,PasswordAutosaveForSpace=_=>true,GeneralAutofillForSpace=_=>false};
            var layout=new DockPanel();
            var sentinel=new Button {Content="Fixture desktop check",Focusable=false};
            AutomationProperties.SetAutomationId(sentinel,"LinoPasswordFixtureSentinel");
            sentinel.Click+=(_,_)=>sentinelSeen=true;
            DockPanel.SetDock(sentinel,Dock.Top);
            layout.Children.Add(sentinel);
            layout.Children.Add(surface);
            window.Content=layout;
        }

        internal async Task OpenAsync(string path,CancellationToken token)
        {
            window.Show();
            Hwnd=new WindowInteropHelper(window).Handle;
            window.Activate();
            if(!await PollAsync(_=>Task.FromResult(OwnedDesktop.IsForeground(Hwnd)),TimeSpan.FromSeconds(3),token))
                throw new FixtureUnsupported("could not establish exact fixture foreground HWND");
            using(var budget=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                budget.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    if(!await OwnedDesktop.VerifySentinelAsync(Hwnd,Environment.ProcessId,budget.Token) ||
                        !await PollAsync(_=>Task.FromResult(sentinelSeen),TimeSpan.FromSeconds(2),budget.Token))
                        throw new FixtureUnsupported("exact fixture HWND/UIA sentinel could not be invoked");
                }
                catch(OperationCanceledException) when(!token.IsCancellationRequested)
                {throw new FixtureUnsupported("exact fixture HWND/UIA sentinel timed out");}
                catch(ElementNotAvailableException)
                {throw new FixtureUnsupported("exact fixture HWND/UIA sentinel unavailable");}
                catch(System.Runtime.InteropServices.COMException)
                {throw new FixtureUnsupported("exact fixture HWND/UIA provider unavailable");}
            }

            if(!await surface.ShowAsync(Space.ToString("D"),Tab,null).WaitAsync(token))
                throw new InvalidOperationException("The disposable WebView2 tab did not initialize.");
            view=((Grid)surface.Content).Children.OfType<WebView2>().Single();
            core=view.CoreWebView2 ?? throw new InvalidOperationException("No disposable WebView2 controller.");
            if(!string.Equals(Path.GetFullPath(core.Environment.UserDataFolder),folder,StringComparison.OrdinalIgnoreCase) ||
                !core.Profile.IsPasswordAutosaveEnabled || core.Profile.IsInPrivateModeEnabled)
                throw new InvalidOperationException("The exact ordinary synthetic UDF/password policy was not established.");
            process=Process.GetProcessById(checked((int)core.BrowserProcessId));
            _=process.SafeHandle;
            if(process.HasExited) throw new InvalidOperationException("The fixture browser identity is not live.");
            core.Environment.BrowserProcessExited+=Exited;
            core.NavigationStarting+=(_,args)=>{
                if(!args.Uri.StartsWith(origin+"/",StringComparison.Ordinal)) args.Cancel=true;
            };
            surface.Navigate(origin+path);
            await WaitForPageAsync(path,token);
        }

        internal async Task FocusFieldAsync(string id)
        {
            if(process is null || process.HasExited || !OwnedDesktop.IsForeground(Hwnd) ||
                !(core?.Source.StartsWith(origin+"/",StringComparison.Ordinal)??false))
                throw new FixtureUnsupported("exact fixture window, browser, or synthetic origin lost focus");
            // Focus only. Native SendInput supplies the seed; no script sets form values.
            view!.Focus();
            if(!await PageBooleanAsync($"(() => {{const field=document.getElementById('{id}');field?.focus();return document.hasFocus() && field===document.activeElement;}})()"))
                throw new InvalidOperationException("The owned field could not be focused.");
        }

        internal async Task<bool> PageBooleanAsync(string expression)=>
            core is not null && (await core.ExecuteScriptAsync(expression))=="true";

        internal async Task WaitForPageAsync(string path,CancellationToken token)
        {
            if(!await PollAsync(async _=>core?.Source==origin+path &&
                await PageBooleanAsync("document.readyState==='complete'"),TimeSpan.FromSeconds(10),token))
                throw new InvalidOperationException("Expected exact owned synthetic page did not load.");
        }

        private void Exited(object? sender,CoreWebView2BrowserProcessExitedEventArgs args)
        {
            if(process is not null && args.BrowserProcessId==(uint)process.Id) exited.TrySetResult(args.BrowserProcessExitKind);
        }

        public async ValueTask DisposeAsync()
        {
            var env=core?.Environment;
            try
            {
                try {surface.Dispose();} finally {window.Close();}
                if(process is not null)
                {
                    if(await exited.Task.WaitAsync(TimeSpan.FromSeconds(10))!=CoreWebView2BrowserProcessExitKind.Normal)
                        throw new InvalidOperationException("Exact native browser retirement was not confirmed.");
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                if(env is not null) env.BrowserProcessExited-=Exited;
                process?.Dispose();
            }
        }
    }
}
