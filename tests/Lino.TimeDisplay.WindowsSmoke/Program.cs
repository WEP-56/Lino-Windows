using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    private const string Tokyo = "Asia/Tokyo", NewYork = "America/New_York";
    private const string SetTimezone = "Emulation.setTimezoneOverride";
    private const string InvalidZone = "Lino/Invalid_Zone_Not_Real";

    [STAThread]
    private static int Main(string[] args)
    {
        if ((args is not ["--targets"] && (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")) ||
            !Environment.UserInteractive)
        {
            Console.WriteLine("UNSUPPORTED: requires a disposable interactive GitHub-hosted Windows runner.");
            return 78;
        }

        if (HasRuntimeOverrides())
        {
            Console.WriteLine("UNSUPPORTED: runtime override detected; no profile opened.");
            return 78;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window { Title = "Lino synthetic time display", Width = 560, Height = 320, ShowActivated=false };
        var panel = new Grid();
        window.Content = panel;
        window.Loaded += async (_, _) =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
            int result = 1;
            try
            {
                if(args is ["--targets"])
                {
                    await CheckTargetTimezonesAsync(panel,deadline.Token);
                    result=0;
                    return;
                }
                await RunAsync(panel, deadline.Token);
                panel.Children.Clear();
                await CheckOrdinarySpacesAsync(panel, deadline.Token);
                Console.WriteLine("PASS: native first-script A/B, winter/summer, fresh controller, selection validation and default.");
                result = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL: {ex.GetType().Name} (0x{ex.HResult:X8}).");
                if (ex is FixtureFailure) Console.Error.WriteLine(ex.Message);
            }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }

    private static bool HasRuntimeOverrides()
    {
        foreach (string name in new[] { "USER_DATA_FOLDER", "ADDITIONAL_BROWSER_ARGUMENTS", "BROWSER_EXECUTABLE_FOLDER", "RELEASE_CHANNEL_PREFERENCE" })
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_" + name))) return true;
        string appName = Path.GetFileName(Environment.ProcessPath) ?? "";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            using var registry = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            foreach (string property in new[] { "UserDataFolder", "AdditionalBrowserArguments", "BrowserExecutableFolder", "ReleaseChannelPreference" })
            {
                using var key = registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\" + property);
                if (key?.GetValue(appName) is not null || key?.GetValue("*") is not null) return true;
            }
        }
        return false;
    }

    private static async Task RunAsync(Grid panel, CancellationToken token)
    {
        // The runtime and profile are disposable. This fixture never opens a network URL.
        var udf = Directory.CreateTempSubdirectory("Lino-TimeDisplay-");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: udf.FullName,
            options: new CoreWebView2EnvironmentOptions
            {
                ExclusiveUserDataFolderAccess = true
            }).WaitAsync(token);
        Require(string.Equals(Path.GetFullPath(env.UserDataFolder), udf.FullName,
            StringComparison.OrdinalIgnoreCase), "Unexpected effective synthetic profile folder.");
        using var a = new HostedView(panel);
        using var b = new HostedView(panel);
        var ac = await a.EnsureAsync(env, token);
        var bc = await b.EnsureAsync(env, token);
        Console.WriteLine("Phase: record runtime default; set two different display time zones.");
        var baseline = await MeasureAsync(bc, token);
        Require(!string.IsNullOrWhiteSpace(baseline.Zone), "Runtime default time zone was not reported.");
        await ApplyAsync(ac, Tokyo, token);
        await ApplyAsync(bc, NewYork, token);
        Require(await MeasureAsync(ac, token) == new Sample(Tokyo, -540, -540), "Tokyo first inline script mismatch.");
        Require(await MeasureAsync(bc, token) == new Sample(NewYork, 300, 240), "New York first inline script mismatch.");
        Require(await MeasureAsync(ac, token) == new Sample(Tokyo, -540, -540), "Second target changed Tokyo controller.");

        Console.WriteLine("PASS A/B: independent first-script display and winter/summer offsets.");

        Console.WriteLine("Phase: reject an invalid selection before any CDP call.");
        int invalidDispatches = 0;
        bool accepted = await TryApplySelectedAsync(InvalidZone, _ =>
        {
            invalidDispatches++;
            return Task.CompletedTask;
        });
        Require(!accepted && invalidDispatches == 0, "Invalid selection reached the CDP dispatch boundary.");
        Require(await MeasureAsync(bc, token) == new Sample(NewYork, 300, 240),
            "Rejecting an invalid selection changed the active synthetic display time zone.");
        Console.WriteLine("PASS selection guard: invalid ID rejected without a CDP call; effective state unchanged.");

        Console.WriteLine("Phase: separately observe raw invalid-ID runtime behavior.");
        // Deliberately bypass the valid canary inputs. Runtime success alone cannot validate
        // settings; WebView2 may return an empty object with no effective change.
        string responseKind;
        try
        {
            using var reply = JsonDocument.Parse(await CallTimezoneAsync(bc, InvalidZone, token));
            Require(reply.RootElement.ValueKind == JsonValueKind.Object, "Invalid ID returned unexpected JSON.");
            responseKind = reply.RootElement.TryGetProperty("error", out _) ? "CDP error member" :
                reply.RootElement.EnumerateObject().MoveNext() ? "nonempty object without error member" : "empty object";
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            responseKind = $"exception 0x{ex.HResult:X8}";
        }
        var afterInvalid = await MeasureAsync(bc, token);
        Console.WriteLine($"Invalid fixed ID: reply={responseKind}; effective state=" +
            (afterInvalid == new Sample(NewYork, 300, 240) ? "unchanged" :
                afterInvalid == baseline ? "runtime default" : "unexpected changed state"));
        Require(afterInvalid == new Sample(NewYork, 300, 240) || afterInvalid == baseline,
            "Raw invalid command left the controller in an unexpected state.");
        Require(await MeasureAsync(ac, token) == new Sample(Tokyo, -540, -540), "Invalid target ID changed sibling controller.");

        await ApplyAsync(bc, NewYork, token);
        Require(await MeasureAsync(bc, token) == new Sample(NewYork, 300, 240),
            "Valid selection could not be reapplied after the raw invalid command.");
        await ApplyAsync(bc, "", token);
        Require(await MeasureAsync(bc, token) == baseline, "Explicit reset did not restore runtime default.");
        Console.WriteLine("PASS reset: empty ID restored runtime-default first-script values.");

        Console.WriteLine("Phase: dispose and reopen first controller over the same synthetic UDF.");
        a.Dispose();
        using (var reopenedDefault = new HostedView(panel))
        {
            var freshDefault = await reopenedDefault.EnsureAsync(env, token);
            Require(await MeasureAsync(freshDefault, token) == baseline, "Recreated controller inherited a target-only override.");
        }
        using var reopened = new HostedView(panel);
        var fresh = await reopened.EnsureAsync(env, token);
        await ApplyAsync(fresh, Tokyo, token);
        Require(await MeasureAsync(fresh, token) == new Sample(Tokyo, -540, -540), "Reapplied override was not visible to first script after reopen.");
        Console.WriteLine("PASS reopen: fresh controller starts at default; applying a valid selection before navigation reaches its first script.");
        // GitHub destroys all ephemeral runner files after the job. Do not delete a profile while
        // the native browser may still be shutting down.
    }

    private static async Task ApplyAsync(CoreWebView2 view, string zone, CancellationToken token)
    {
        Require(await TryApplySelectedAsync(zone, candidate => ApplyConfirmedAsync(view, candidate, token)),
            "Valid canary selection was unexpectedly rejected.");
    }

    // Canary's exact allowlist; not a product settings interface. Empty explicitly means reset.
    private static async Task<bool> TryApplySelectedAsync(string zone, Func<string, Task> dispatch)
    {
        if (zone is not (Tokyo or NewYork or "")) return false;
        await dispatch(zone);
        return true;
    }

    private static async Task ApplyConfirmedAsync(CoreWebView2 view, string zone, CancellationToken token)
    {
        var response = await CallTimezoneAsync(view, zone, token);
        using var json = JsonDocument.Parse(response);
        Require(json.RootElement.ValueKind == JsonValueKind.Object &&
            !json.RootElement.TryGetProperty("error", out _), "CDP didn't confirm a time-zone change.");
    }

    private static Task<string> CallTimezoneAsync(CoreWebView2 view, string zone, CancellationToken token) =>
        view.CallDevToolsProtocolMethodAsync(SetTimezone,
            JsonSerializer.Serialize(new { timezoneId = zone })).WaitAsync(token);

    private static async Task<Sample> MeasureAsync(CoreWebView2 view, CancellationToken token)
    {
        string nonce = Guid.NewGuid().ToString("N");
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) => done.TrySetResult(args.IsSuccess);
        view.NavigationCompleted += Completed;
        try
        {
            // Runs at parse time. ExecuteScript below only retrieves the captured first-script
            // evidence; it cannot manufacture the measured Intl zone or Date offsets.
            view.NavigateToString($$"""
                <!doctype html><html><head>
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'">
                <script>globalThis.linoTimeDisplay = Object.freeze({
                  nonce: "{{nonce}}", zone: Intl.DateTimeFormat().resolvedOptions().timeZone,
                  winter: new Date("2025-01-15T12:00:00Z").getTimezoneOffset(),
                  summer: new Date("2025-07-15T12:00:00Z").getTimezoneOffset()
                });</script></head><body>Lino synthetic first-script time display</body></html>
                """);
            Require(await done.Task.WaitAsync(token), "Synthetic navigation failed.");
            using var data = JsonDocument.Parse(await view.ExecuteScriptAsync("globalThis.linoTimeDisplay").WaitAsync(token));
            var root = data.RootElement;
            Require(root.ValueKind == JsonValueKind.Object && root.GetProperty("nonce").GetString() == nonce,
                "Synthetic first-script result missing or stale.");
            return new(root.GetProperty("zone").GetString()!, root.GetProperty("winter").GetInt32(),
                root.GetProperty("summer").GetInt32());
        }
        finally { view.NavigationCompleted -= Completed; }
    }

    private sealed class HostedView : IDisposable
    {
        private readonly Grid parent;
        private readonly WebView2 view = new();
        private bool disposed;
        internal HostedView(Grid parent)
        {
            this.parent = parent;
            parent.Children.Add(view);
        }
        internal async Task<CoreWebView2> EnsureAsync(CoreWebView2Environment env, CancellationToken token)
        {
            if (!view.IsLoaded)
            {
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Loaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
                view.Loaded += Loaded;
                try { await ready.Task.WaitAsync(token); }
                finally { view.Loaded -= Loaded; }
            }
            await view.EnsureCoreWebView2Async(env).WaitAsync(token);
            return view.CoreWebView2;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            parent.Children.Remove(view);
            view.Dispose();
        }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new FixtureFailure(reason);
    }

    private sealed class FixtureFailure(string message) : Exception(message);
    private sealed record Sample(string Zone, int Winter, int Summer);
}
