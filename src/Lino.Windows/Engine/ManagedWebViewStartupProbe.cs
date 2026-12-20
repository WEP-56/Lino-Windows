using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Engine;

/// <summary>
/// One deny-first probe on a dedicated, realized blank controller. The caller
/// owns the controller and its exclusive UDF, and must keep the same relay
/// deny-only until this probe arms its exact process grant.
/// </summary>
internal sealed class ManagedWebViewStartupProbe : IDisposable
{
    private const string ProbeUri="http://lino-webview-startup.invalid/deny-only";
    private readonly WebView2 controller;
    private readonly CoreWebView2 core;
    private readonly PinnedWebViewPeerGrant grant;
    private readonly TaskCompletionSource observed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool used, acceptingObservations;

    internal ManagedWebViewStartupProbe(WebView2 controller,string expectedExclusiveUdf,uint expectedBrowserPid,
        Action stopForwarding)
    {
        controller.Dispatcher.VerifyAccess();
        if(!controller.IsLoaded || PresentationSource.FromVisual(controller) is null)
            throw new InvalidOperationException("The dedicated startup controller is not realized.");
        this.controller=controller;
        core=controller.CoreWebView2 ?? throw new InvalidOperationException("The startup controller is not initialized.");
        if(expectedBrowserPid==0 || core.BrowserProcessId!=expectedBrowserPid || !core.Profile.IsInPrivateModeEnabled ||
            !string.Equals(Normalize(core.Environment.UserDataFolder),Normalize(expectedExclusiveUdf),StringComparison.OrdinalIgnoreCase) ||
            core.Source is not (null or "" or "about:blank"))
            throw new InvalidOperationException("The startup controller must be blank, InPrivate and owned by the exact exclusive UDF and browser.");
        grant=new PinnedWebViewPeerGrant(core,controller.Dispatcher,stopForwarding);
    }

    internal bool Allows(int pid)=>grant.Allows(pid);
    internal bool CanNavigate()=>grant.CanNavigate();
    internal bool BrowserStillAnchored()=>grant.BrowserStillAnchored();
    internal void Revoke()=>grant.Revoke();

    // Call on the owning dispatcher while the caller still holds the denied
    // accepted socket; never pass a process listing or a cached PID as a tuple.
    internal void ObserveDeniedPeer(int pid,Func<int?> exactPeer,CancellationToken inspection)
    {
        controller.Dispatcher.VerifyAccess();
        if(acceptingObservations && !observed.Task.IsCompleted && grant.TryPinObservedUtility(pid,exactPeer,inspection))
            observed.TrySetResult();
    }

    internal async Task RunAndArmAsync(CancellationToken cancellationToken,Action? assertNoUpstream=null)
    {
        controller.Dispatcher.VerifyAccess();
        if(used) throw new InvalidOperationException("This startup probe cannot be repeated.");
        used=true;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token=deadline.Token;
        var complete=new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigationId=null;

        void OnStarting(object? sender,CoreWebView2NavigationStartingEventArgs args)
        {
            if(navigationId is not null || args.IsRedirected || args.Uri!=ProbeUri)
            {
                args.Cancel=true;
                return;
            }
            navigationId=args.NavigationId;
            acceptingObservations=true;
        }
        void OnCompleted(object? sender,CoreWebView2NavigationCompletedEventArgs args)
        {
            if(navigationId==args.NavigationId) complete.TrySetResult(args);
        }

        try
        {
            bool verified=false;
            core.NavigationStarting+=OnStarting;
            core.NavigationCompleted+=OnCompleted;
            try
            {
                token.ThrowIfCancellationRequested();
                core.Navigate(ProbeUri);
                var result=await complete.Task.WaitAsync(token);
                if(result.IsSuccess || result.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)
                    throw new InvalidOperationException("The exact deny-only startup navigation did not fail at the proxy.");
                await observed.Task.WaitAsync(token);
                verified=true;
            }
            finally
            {
                acceptingObservations=false;
                core.NavigationStarting-=OnStarting;
                core.NavigationCompleted-=OnCompleted;
                try {core.Stop();}
                catch(Exception) when(!verified) { } // Retain the original failure.
            }

            token.ThrowIfCancellationRequested();
            assertNoUpstream?.Invoke();
            grant.Arm();
        }
        catch
        {
            grant.Revoke();
            throw;
        }
    }

    public void Dispose()=>grant.Dispose();

    private static string Normalize(string folder)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
}
