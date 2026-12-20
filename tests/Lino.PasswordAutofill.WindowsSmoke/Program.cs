using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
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
                Console.WriteLine("PASS: native Save, static and delayed synthetic autofill after reopen, and isolated Space did not fill.");
                app.Shutdown(0);
            }
            catch(FixtureUnsupported error)
            {
                Console.WriteLine("UNSUPPORTED: "+error.Message);
                app.Shutdown(78);
            }
            catch(Exception error)
            {
                string reason=error is FixtureFailure own ? own.Message : $"HRESULT 0x{error.HResult:X8}";
                Console.Error.WriteLine($"FAIL: {error.GetType().Name}: {reason} (see the last fixture phase).");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static async Task RunAsync()
    {
        RejectRuntimeOverrides();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token=deadline.Token;
        await using var site=new SyntheticLogin();
        var root=Directory.CreateTempSubdirectory("Lino-Synthetic-Password-");
        Console.WriteLine("Phase: verify exact UIA host window and type fake credentials into the owned form.");
        await using(var initial=new FixtureWindow(root.FullName,site.Origin))
        {
            await initial.OpenAsync("/seed",token);
            Console.WriteLine("Phase: the exact seed DOM is ready; focus and type into the owned fields.");
            await initial.FocusFieldAsync("user",token);
            OwnedDesktop.Type(initial.Hwnd,site.User);
            await initial.WaitForInputLengthAsync("user",site.User.Length,token);
            await initial.FocusFieldAsync("pass",token);
            OwnedDesktop.Type(initial.Hwnd,site.Password);
            await initial.WaitForInputLengthAsync("pass",site.Password.Length,token);
            Console.WriteLine("Phase: submit through the fixture and wait for its same-origin redirect.");
            OwnedDesktop.Tap(initial.Hwnd,0x0d);
            if(!await site.Seed.Task.WaitAsync(TimeSpan.FromSeconds(12),token))
                throw new FixtureFailure("The owned form received a seed that did not match the synthetic pair.");
            await initial.WaitForPageAsync("/complete",token);

            Console.WriteLine("Phase: invoke only a native Save button in the verified password flyout.");
            if(!await PollAsync(bounded=>OwnedDesktop.TrySaveAsync(initial.Hwnd,initial.BrowserId,bounded),
                TimeSpan.FromSeconds(10),token))
                throw new FixtureUnsupported("could not safely attribute a native Save control to the exact browser HWND/PID");
            if(!await PollAsync(async bounded=>!await OwnedDesktop.SavePromptVisibleAsync(initial.Hwnd,initial.BrowserId,bounded),
                TimeSpan.FromSeconds(4),token))
                throw new FixtureFailure("The native Save prompt did not close after invocation.");
        } // Dispose controller and prove exact normal browser retirement before reopening.

        Console.WriteLine("Phase: reopen the same UDF for the static form; no credentials are typed.");
        await VerifyFillAsync(root.FullName,site,"/fill",site.Autofill.Task,token);
        Console.WriteLine("PASS static form submitted the exact synthetic account after normal retirement and reopen.");

        FixtureUnsupported? delayedUnavailable=null;
        Console.WriteLine("Phase: reopen the same UDF and mount a fresh login form after navigation.");
        try
        {
            await VerifyFillAsync(root.FullName,site,"/delayed",site.DelayedAutofill.Task,token);
            Console.WriteLine("PASS delayed form submitted the exact synthetic account without credential input.");
        }
        catch(FixtureUnsupported error)
        {
            delayedUnavailable=error;
            Console.WriteLine("UNSUPPORTED delayed form: "+error.Message);
        }

        Console.WriteLine("Phase: same origin in a new Space GUID and separate normal WebView2 UDF.");
        await using(var isolated=new FixtureWindow(root.FullName,site.Origin,Guid.NewGuid()))
        {
            await isolated.OpenAsync("/isolated",token);
            const string empty="document.getElementById('user')?.value==='' && document.getElementById('pass')?.value===''";
            if(!await isolated.PageBooleanAsync(empty)) throw new FixtureFailure("The isolated Space initially contained filled values.");
            await isolated.FocusFieldAsync("user",token);
            OwnedDesktop.Tap(isolated.Hwnd,0x28);
            if(await OwnedDesktop.HasSuggestionAsync(isolated.Hwnd,isolated.BrowserId,site.User,token))
                throw new FixtureFailure("The isolated Space suggested the other Space's exact synthetic account.");
            // Exercise ordinary selection/submit without typing anything. If
            // there is no suggestion, required empty fields prevent submission.
            OwnedDesktop.Tap(isolated.Hwnd,0x0d);
            using var observation=CancellationTokenSource.CreateLinkedTokenSource(token);
            observation.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                while(true)
                {
                    if(site.IsolatedSubmit.Task.IsCompleted || !await isolated.PageBooleanAsync(empty).WaitAsync(observation.Token))
                        throw new FixtureFailure("The isolated Space filled or submitted a synthetic account.");
                    await Task.Delay(80,observation.Token);
                }
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
        }
        if(site.IsolatedSubmit.Task.IsCompleted)
            throw new FixtureFailure("The isolated Space submitted during native retirement.");
        Console.WriteLine("PASS separate normal Space kept both fields empty and did not submit after the native suggestion gesture.");

        if(root.Exists && (root.Attributes&FileAttributes.ReparsePoint)==0)
            try {root.Delete(recursive:true);}
            catch(IOException) { } // The disposable hosted VM is the cleanup fallback.
            catch(UnauthorizedAccessException) { }
        if(delayedUnavailable is not null) throw new FixtureUnsupported("delayed form: "+delayedUnavailable.Message);
    }

    private static async Task VerifyFillAsync(string root,SyntheticLogin site,string path,Task<bool> submission,CancellationToken token)
    {
        await using var reopened=new FixtureWindow(root,site.Origin);
        await reopened.OpenAsync(path,token);
        if(path=="/delayed")
        {
            await reopened.FocusFieldAsync("mount",token);
            OwnedDesktop.Tap(reopened.Hwnd,0x0d);
            if(!await PollAsync(_=>reopened.PageBooleanAsync("!!document.getElementById('user') && !!document.getElementById('pass')"),
                TimeSpan.FromSeconds(4),token))
                throw new FixtureFailure("The delayed synthetic login form did not mount after its native button gesture.");
        }
        const string filled="Boolean(document.getElementById('user')?.value && document.getElementById('pass')?.value)";
        if(!await PollAsync(_=>reopened.PageBooleanAsync(filled),TimeSpan.FromSeconds(1),token))
        {
            await reopened.FocusFieldAsync("user",token);
            OwnedDesktop.Tap(reopened.Hwnd,0x28);
            if(!await PollAsync(async bounded=>await reopened.PageBooleanAsync(filled) ||
                await OwnedDesktop.TrySuggestionAsync(reopened.Hwnd,reopened.BrowserId,site.User,bounded),
                TimeSpan.FromSeconds(8),token))
                throw new FixtureUnsupported("could not safely attribute the exact synthetic account suggestion to the reopened browser");
        }
        if(!await PollAsync(_=>reopened.PageBooleanAsync(filled),TimeSpan.FromSeconds(4),token))
            throw new FixtureFailure("The selected native suggestion did not fill both owned fields.");
        OwnedDesktop.Tap(reopened.Hwnd,0x1b);
        await reopened.FocusFieldAsync("pass",token);
        OwnedDesktop.Tap(reopened.Hwnd,0x0d);
        if(!await submission.WaitAsync(TimeSpan.FromSeconds(12),token))
            throw new FixtureFailure("The submitted autofill was not the exact synthetic account.");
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

    // Only fixture-authored fixed messages are logged, never browser values.
    private sealed class FixtureFailure(string message):Exception(message);

    private sealed class FixtureWindow : IAsyncDisposable
    {
        private readonly Window window=new() {Width=560,Height=420,Title="Lino synthetic password fixture"};
        private readonly TabSurface surface;
        private readonly string folder,origin;
        private readonly Guid spaceId;
        private readonly TaskCompletionSource<CoreWebView2BrowserProcessExitKind> exited=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process? process;
        private CoreWebView2? core;
        private WebView2? view;
        private bool sentinelSeen;
        internal nint Hwnd {get;private set;}
        internal int BrowserId=>process?.Id ?? throw new InvalidOperationException("No fixture browser identity.");

        internal FixtureWindow(string root,string origin,Guid? separateSpace=null)
        {
            this.origin=origin;
            spaceId=separateSpace??Space;
            folder=Path.Combine(root,spaceId.ToString("N"));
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

            Console.WriteLine("Phase: UIA sentinel passed; initialize the blank TabSurface renderer.");
            if(!await surface.ShowAsync(spaceId.ToString("D"),Tab,null).WaitAsync(token))
                throw new FixtureFailure("TabSurface refused to admit the disposable renderer.");
            var views=((Grid)surface.Content).Children.OfType<WebView2>().ToArray();
            if(views.Length!=1) throw new FixtureFailure($"Expected one native view; got {views.Length}.");
            view=views[0];
            core=view.CoreWebView2 ?? throw new FixtureFailure("The disposable native view exists but has no CoreWebView2.");
            bool folderExact=string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(core.Environment.UserDataFolder)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),StringComparison.OrdinalIgnoreCase);
            bool saveEnabled=core.Profile.IsPasswordAutosaveEnabled;
            bool inPrivate=core.Profile.IsInPrivateModeEnabled;
            if(!folderExact || !saveEnabled || inPrivate)
                throw new FixtureFailure($"Native policy mismatch: exact UDF={folderExact}; password save={saveEnabled}; InPrivate={inPrivate}.");
            process=Process.GetProcessById(checked((int)core.BrowserProcessId));
            _=process.SafeHandle;
            if(process.HasExited) throw new InvalidOperationException("The fixture browser identity is not live.");
            core.Environment.BrowserProcessExited+=Exited;
            core.NavigationStarting+=(_,args)=>{
                if(!args.Uri.StartsWith(origin+"/",StringComparison.Ordinal)) args.Cancel=true;
            };
            Console.WriteLine("Phase: exact native profile verified; navigate to the owned synthetic page.");
            surface.Navigate(origin+path);
            await WaitForPageAsync(path,token);
        }

        internal async Task FocusFieldAsync(string id,CancellationToken token)
        {
            if(process is null || process.HasExited || !OwnedDesktop.IsForeground(Hwnd) ||
                !(core?.Source.StartsWith(origin+"/",StringComparison.Ordinal)??false))
                throw new FixtureUnsupported("exact fixture window, browser, or synthetic origin lost focus");
            // Focus only. Native SendInput supplies the seed; no script sets form values.
            view!.Focus();
            Keyboard.Focus(view);
            if(!await PollAsync(_=>PageBooleanAsync($"(() => {{const field=document.getElementById('{id}');field?.focus();return document.hasFocus() && field===document.activeElement;}})()"),
                TimeSpan.FromSeconds(3),token))
                throw new FixtureUnsupported("the verified synthetic WebView2 form did not receive keyboard focus");
        }

        internal async Task WaitForInputLengthAsync(string id,int length,CancellationToken token)
        {
            if(!await PollAsync(_=>PageBooleanAsync($"document.getElementById('{id}')?.value.length==={length}"),
                TimeSpan.FromSeconds(3),token))
                throw new FixtureFailure(id=="pass"?"Native keys did not reach the owned synthetic password field.":
                    "Native keys did not reach the owned synthetic username field.");
        }

        internal async Task<bool> PageBooleanAsync(string expression)=>
            core is not null && (await core.ExecuteScriptAsync(expression))=="true";

        internal async Task WaitForPageAsync(string path,CancellationToken token)
        {
            string expected=origin+path;
            bool form=path is "/seed" or "/fill" or "/isolated";
            string dom=$"location.href==={JsonSerializer.Serialize(expected)} && document.readyState==='complete'" +
                (form?" && !!document.getElementById('user') && !!document.getElementById('pass')":"");
            if(!await PollAsync(async _=>core?.Source==expected &&
                await PageBooleanAsync(dom),TimeSpan.FromSeconds(12),token))
            {
                bool sourceExact=core?.Source==expected;
                throw new FixtureFailure($"Owned synthetic page did not become ready ({(form?"form":"redirect")}; exact native source={sourceExact}).");
            }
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
                        throw new FixtureFailure("Exact native browser retirement was not confirmed.");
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
