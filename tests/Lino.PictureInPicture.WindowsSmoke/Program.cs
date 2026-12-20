using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Lino.PasswordAutofill.WindowsSmoke;
using Lino.ProxyAuth.WindowsSmoke;

namespace Lino.PictureInPicture.WindowsSmoke;

internal static class Program
{
    private const string Host = "lino-pip-fixture.invalid";
    private const string Page = $"https://{Host}/probe.html";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ([] or ["--video-context-menu"])) return 2;
        bool contextMenu = args is ["--video-context-menu"];
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !Environment.UserInteractive)
            return Unsupported("requires the dedicated disposable hosted Windows desktop");

        try { FixtureIsolation.RequireCleanOverrides(); }
        catch (InvalidOperationException error) { return Unsupported(error.Message); }

        var temp = Directory.CreateTempSubdirectory("Lino-Native-PiP-");
        using var view = new WebView2();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window { Title = "Lino synthetic PiP", Width = 600, Height = 360, Content = view };
        window.Loaded += async (_, _) =>
        {
            int code = 1;
            try { await Check(window, view, temp.FullName, contextMenu).WaitAsync(TimeSpan.FromSeconds(52)); code = 0; }
            catch (FixtureUnsupported error) { code = Unsupported(error.Message); }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { view.Dispose(); window.Close(); app.Shutdown(code); }
        };
        try { return app.Run(window); }
        finally
        {
            try { temp.Delete(recursive: true); }
            catch (IOException) { Console.WriteLine("Temporary fixture profile is retiring."); }
            catch (UnauthorizedAccessException) { Console.WriteLine("Temporary fixture profile is retiring."); }
        }
    }

    private static async Task Check(Window owner, WebView2 view, string temp, bool contextMenu)
    {
        var site = Directory.CreateDirectory(Path.Combine(temp, "site"));
        Extract("PipPage", Path.Combine(site.FullName, "probe.html"));
        Extract("PipClip", Path.Combine(site.FullName, "pip-probe.webm"));
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(temp, "profile"));
        await view.EnsureCoreWebView2Async(environment);
        var core = view.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(Host, site.FullName, CoreWebView2HostResourceAccessKind.Deny);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri != Page && e.Request.Uri != $"https://{Host}/pip-probe.webm")
                e.Response = environment.CreateWebResourceResponse(null, 403, "Fixture resources only", "");
        };
        core.NavigationStarting += (_, e) => { if (e.Uri != Page) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var focused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clean = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clicked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source != Page || core.Source != Page) return;
            switch (e.TryGetWebMessageAsString())
            {
                case "focused": focused.TrySetResult(true); break;
                case "clean": clean.TrySetResult(true); break;
                case "clicked": clicked.TrySetResult(true); break;
            }
        };
        var menu = contextMenu ? VideoContextMenuProbe.Observe(core, Page, $"https://{Host}/pip-probe.webm") : null;
        core.Navigate(Page);
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15))) throw new InvalidOperationException("Synthetic video page did not load.");
        var hwnd = new WindowInteropHelper(owner).Handle;
        owner.Activate();
        view.Focus();
        // Observe the known page's own timer, not ExecuteScriptAsync: the host
        // must not introduce fresh activation (including while waiting for input).
        if (!await Observe(focused.Task, 6) || !OwnedDesktop.IsForeground(hwnd))
            throw new FixtureUnsupported("could not focus the button in the exact owned foreground window");
        Console.WriteLine("PiP phase: owned test button focused");
        if (menu is not null)
        {
            await VideoContextMenuProbe.Check(view, hwnd, menu);
            return;
        }
        if (!await Observe(clean.Task, 11))
            throw new FixtureUnsupported("fixture activation did not naturally expire before input");
        if (!OwnedDesktop.IsForeground(hwnd) || core.Source != Page)
            throw new FixtureUnsupported("owned foreground or document changed before input");
        Console.WriteLine("PiP phase: page confirmed clean pre-input activation state");

        OwnedDesktop.Tap(hwnd, 0x0D); // Return on the owned, already focused page button.
        Console.WriteLine("PiP phase: Return sent to the exact owned foreground window");
        if (!await Observe(clicked.Task, 6))
            throw new FixtureUnsupported("owned native input did not reach the test button");
        if (await Eval(core, "fixture.done === 'no-activation'"))
            throw new FixtureUnsupported("owned native input did not create trusted document activation");
        if (await Eval(core, "fixture.done === 'unsupported' || fixture.error === 'NotSupportedError'"))
            throw new FixtureUnsupported("the renderer reported native PiP unavailable");
        if (!await Eval(core, "fixture.clicks === 1 && fixture.trusted && fixture.active && fixture.done === 'requested'"))
            throw new InvalidOperationException("The trusted native request failed: " + await core.ExecuteScriptAsync("fixture.error"));
        Console.WriteLine("PiP phase: trusted document activation and native request confirmed");
        await Until(core, "fixture.entered === 1 && document.pictureInPictureElement === clip");
        Console.WriteLine("PiP phase: native enter event and video ownership confirmed");
        // Exiting PiP is documented and needs no new activation. Assert the real leave event.
        await core.ExecuteScriptAsync("document.exitPictureInPicture()");
        await Until(core, "fixture.left === 1 && document.pictureInPictureElement === null");
        Console.WriteLine("PASS: trusted hosted keyboard input opened actual site video PiP and observed native exit");
    }

    private static async Task<bool> Eval(CoreWebView2 core, string expression) =>
        JsonSerializer.Deserialize<bool>(await core.ExecuteScriptAsync(expression));

    private static async Task<bool> Observe(Task<bool> signal, int seconds)
    {
        try { return await signal.WaitAsync(TimeSpan.FromSeconds(seconds)); }
        catch (TimeoutException) { return false; }
    }

    private static async Task<bool> WaitFor(CoreWebView2 core, string expression)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (await Eval(core, expression)) return true;
            await Task.Delay(100);
        }
        return false;
    }

    private static async Task Until(CoreWebView2 core, string expression)
    {
        if (!await WaitFor(core, expression))
            throw new InvalidOperationException("Timed out observing synthetic page condition: " + expression);
    }

    private static void Extract(string name, string path)
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing synthetic resource: " + name);
        using var target = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        source.CopyTo(target);
    }

    private static int Unsupported(string reason) { Console.WriteLine("UNSUPPORTED: " + reason); return 78; }
}
