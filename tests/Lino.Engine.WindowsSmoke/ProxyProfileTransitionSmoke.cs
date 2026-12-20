using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

// A lifecycle proof only, not an implementation of in-app route switching.
internal static class ProxyProfileTransitionSmoke
{
    internal static async Task RunAsync(string root)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var deadline = budget.Token;
        using var routeA = new ProxyFixture("Old route", spaceProfilePages:true);
        using var routeB = new ProxyFixture("New route", spaceProfilePages:true);
        string space = Guid.NewGuid().ToString("D");
        string nonce = Guid.NewGuid().ToString("N");
        string Url(string path,string phase) => $"{ProxyFixture.Origin}/{path}?run={nonce}&phase={phase}";
        using var first = new Host(root,space,routeA.Endpoint);
        using var peer = new Host(root,space,routeA.Endpoint);
        await first.ShowAsync(deadline);
        await peer.ShowAsync(deadline);
        string seed = Url("space-seed","seed");
        await first.Probe("seed",seed,"Old route:seeded",deadline);
        string before = Url("space-probe","before");
        await peer.Probe("before",before,"Old route:storage:cookie",deadline);
        if (!routeA.Received(seed) || !routeA.Received(before) || routeB.Received(seed) || routeB.Received(before))
            throw new InvalidOperationException("The same-Space seed and peer probe did not use only route A.");

        var environment = peer.Core.Environment;
        uint oldPid = peer.Core.BrowserProcessId;
        string folder = environment.UserDataFolder;
        if (oldPid == 0 || oldPid != first.Core.BrowserProcessId || !SameFolder(folder,first.Core.Environment.UserDataFolder))
            throw new InvalidOperationException("The two HWNDs did not share one browser process and user-data folder.");

        var exited = new TaskCompletionSource<CoreWebView2BrowserProcessExitedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Subscribe before either controller closes, with its exact process ID.
        void BrowserExited(object? sender,CoreWebView2BrowserProcessExitedEventArgs e)
        {
            if (e.BrowserProcessId == oldPid) exited.TrySetResult(e);
        }
        environment.BrowserProcessExited += BrowserExited;
        try
        {
            first.Dispose();
            string remaining = Url("space-probe","remaining");
            await peer.Probe("remaining",remaining,"Old route:storage:cookie",deadline);
            if (exited.Task.IsCompleted || oldPid != peer.Core.BrowserProcessId || !routeA.Received(remaining) || routeB.Received(remaining))
                throw new InvalidOperationException("Closing the first HWND unexpectedly retired the shared browser process.");
            peer.Dispose();
            CoreWebView2BrowserProcessExitedEventArgs departure;
            try { departure = await exited.Task.WaitAsync(deadline); }
            catch (OperationCanceledException e) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException($"Never observed normal retirement of old WebView2 PID {oldPid}.",e);
            }
            if (departure.BrowserProcessExitKind != CoreWebView2BrowserProcessExitKind.Normal)
                throw new InvalidOperationException("The shared browser process did not exit normally.");
        }
        finally { environment.BrowserProcessExited -= BrowserExited; }
        Console.WriteLine("PASS both old-route HWNDs close and the exact shared WebView2 browser exits normally");

        using var next = new Host(root,space,routeB.Endpoint);
        await next.ShowAsync(deadline);
        string after = Url("space-probe","after");
        await next.Probe("after",after,"New route:storage:cookie",deadline);
        if (!SameFolder(folder,next.Core.Environment.UserDataFolder) || !routeB.Received(after) || routeA.Received(after))
            throw new InvalidOperationException("The reopened folder did not reach only route B.");
        Console.WriteLine("PASS changed fixed proxy opens the same folder and retains its persistent cookie and local storage");
    }

    private static bool SameFolder(string a,string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);

    private sealed class Host : IDisposable
    {
        private readonly TabSurface surface;
        private readonly Window window;
        private readonly string space;
        private readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool disposed;

        internal Host(string root,string space,string proxy)
        {
            this.space = space;
            surface = new TabSurface
            {
                ProfileRoot = root,
                ProxyForSpace = id => id==space ? proxy : throw new InvalidOperationException("Unexpected fixture Space.")
            };
            window = new Window { Content=surface, Width=540, Height=360, ShowInTaskbar=false, ShowActivated=false };
            window.Loaded += (_,_) => loaded.TrySetResult();
        }

        internal CoreWebView2 Core =>
            ((Grid)surface.Content).Children.OfType<WebView2>().Single(view=>view.IsVisible).CoreWebView2;

        internal Task ShowAsync(CancellationToken token)
        {
            window.Show();
            return loaded.Task.WaitAsync(token);
        }

        internal async Task Probe(string tab,string url,string title,CancellationToken token)
        {
            var outcome=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPage(TabPageState page)
            {
                if (page.TabId!=tab || page.IsLoading) return;
                if (page.Error is { } error)
                    outcome.TrySetException(new InvalidOperationException($"Proxy transition {tab}: {error}"));
                else if (page.Url==url && (page.Title.StartsWith("Old route:",StringComparison.Ordinal) ||
                    page.Title.StartsWith("New route:",StringComparison.Ordinal)))
                {
                    if (page.Title==title) outcome.TrySetResult();
                    else outcome.TrySetException(new InvalidOperationException($"Proxy transition {tab}: expected {title}, saw {page.Title}."));
                }
            }
            surface.PageChanged += OnPage;
            try
            {
                await surface.ShowAsync(space,tab,url).WaitAsync(token);
                await outcome.Task.WaitAsync(token);
            }
            finally { surface.PageChanged -= OnPage; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            try { surface.Dispose(); }
            finally { window.Close(); }
        }
    }
}
