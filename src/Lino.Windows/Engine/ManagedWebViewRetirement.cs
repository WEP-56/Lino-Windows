using System.Collections.Concurrent;
using System.Windows.Threading;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Engine;

/// <summary>
/// Stops a single disposable WebView front without releasing its port while
/// WebView2 might still use it. The window must route all native initialization
/// through this scope and must not separately dispose its registered views.
/// </summary>
internal sealed class ManagedWebViewRetirement
{
    // Intentionally held until process exit when normal native retirement
    // cannot be established. A future managed window must use a fresh front.
    private static readonly ConcurrentBag<ManagedWebViewRetirement> Quarantine=new();

    private readonly Dispatcher dispatcher;
    private readonly OwnedLoopbackRelay relay;
    private readonly PinnedSingBoxChild? child;
    private readonly object admission=new();
    private readonly List<WebView2> controllers=new();
    private readonly List<Task> nativeOperations=new();
    private BrowserProcessExitWatch? browser;
    private Task<bool>? retirement;
    private int stopping, admissionStopped;
    private bool nativeStarted;

    internal ManagedWebViewRetirement(Dispatcher dispatcher,OwnedLoopbackRelay relay,PinnedSingBoxChild? child=null)
    {
        dispatcher.VerifyAccess();
        this.dispatcher=dispatcher;
        this.relay=relay;
        this.child=child;
        _=ObserveRelayDenialAsync();
    }

    internal bool IsStopping=>Volatile.Read(ref stopping)!=0;
    internal bool IsAdmissionStopped=>Volatile.Read(ref admissionStopped)!=0;
    internal event Action? AdmissionStopped;

    internal void OwnController(WebView2 controller)
    {
        dispatcher.VerifyAccess();
        lock(admission)
        {
            ThrowIfStopping();
            if(controller.Dispatcher!=dispatcher || controllers.Contains(controller))
                throw new InvalidOperationException("Expected one new controller on the owning dispatcher.");
            controllers.Add(controller);
        }
    }

    internal bool ReleaseController(WebView2 controller)
    {
        dispatcher.VerifyAccess();
        if(!controllers.Remove(controller)) return false;
        try {controller.Dispose();}
        catch
        {
            controllers.Add(controller);
            StopAdmission();
            throw;
        }
        return true;
    }

    // The factory must return the raw CreateAsync/EnsureCoreWebView2Async task,
    // not a canceled WaitAsync wrapper. Admission is checked before invoking it.
    internal Task<T> BeginNative<T>(Func<Task<T>> begin)=> (Task<T>)BeginRaw(()=>begin());
    internal Task BeginNative(Func<Task> begin)=>BeginRaw(begin);

    private Task BeginRaw(Func<Task> begin)
    {
        dispatcher.VerifyAccess();
        Task operation;
        bool tracked;
        lock(admission)
        {
            ThrowIfStopping();
            // Only the raw, nonblocking native initiation runs under this lock.
            nativeStarted=true;
            operation=begin();
            tracked=!operation.IsCompleted;
            if(tracked) nativeOperations.Add(operation);
        }
        if(tracked)
            _=ForgetWhenSettledAsync(operation);
        return operation;
    }

    private async Task ForgetWhenSettledAsync(Task operation)
    {
        try {await operation.ConfigureAwait(false);}
        catch(Exception) { } // The owner of the original raw task reports the error.
        finally {lock(admission) nativeOperations.Remove(operation);}
    }

    internal void WatchExactBrowser(CoreWebView2 core,ManagedWebViewProfileTarget target,uint expectedBrowserPid)
    {
        dispatcher.VerifyAccess();
        ThrowIfStopping();
        if(browser is not null || expectedBrowserPid==0 || core.BrowserProcessId!=expectedBrowserPid ||
            !target.Matches(core) || !controllers.Any(view=>ReferenceEquals(view.CoreWebView2,core)))
            throw new InvalidOperationException("Cannot prove exact isolated browser retirement identity.");
        browser=new BrowserProcessExitWatch(core.Environment,expectedBrowserPid);
    }

    // May run from a relay/process-exit watcher. No WebView2 calls here.
    internal void StopAdmission()
    {
        lock(admission) Volatile.Write(ref stopping,1);
        relay.Deny();
        PublishAdmissionStopped();
    }

    private async Task ObserveRelayDenialAsync()
    {
        // Also observe a fatal relay-side stop (for example its listener
        // failed) without restarting/denying the already denied relay.
        await relay.AdmissionDenied.ConfigureAwait(false);
        lock(admission) Volatile.Write(ref stopping,1);
        PublishAdmissionStopped();
    }

    private void PublishAdmissionStopped()
    {
        if(Interlocked.Exchange(ref admissionStopped,1)!=0 || AdmissionStopped is null ||
           dispatcher.HasShutdownStarted) return;
        // Never run caller code on a relay/process watcher, or inside Deny.
        // Read the event at dispatch so unsubscribing cancels queued delivery.
        _=dispatcher.InvokeAsync(()=>AdmissionStopped?.Invoke(),DispatcherPriority.Normal);
    }

    // Never canceled by a window close. False means the front is quarantined
    // and its port will not be released by this scope.
    internal Task<bool> RetireAsync()
    {
        dispatcher.VerifyAccess();
        StopAdmission();
        return retirement??=RetireCoreAsync();
    }

    private async Task<bool> RetireCoreAsync()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        bool certain=false;
        try
        {
            Task[] pending;
            bool started;
            lock(admission)
            {
                pending=nativeOperations.ToArray();
                started=nativeStarted;
            }
            if(pending.Length!=0)
            {
                try {await Task.WhenAll(pending).WaitAsync(deadline.Token);}
                catch(Exception) when(pending.All(operation=>operation.IsCompleted))
                {
                    // Terminal raw failure is observed, not mistaken for a
                    // canceled managed wait. A known browser still must exit.
                }
            }

            // These are all the views the window has admitted by contract.
            DisposeControllers();
            if(browser is not null)
            {
                await browser.WaitForNormalExitAsync(deadline.Token);
                certain=true;
            }
            else certain=!started;
        }
        catch(Exception) when(!certain)
        {
            // Conservatively retain the deny-only front on any uncertainty.
        }
        finally
        {
            if(!certain)
            {
                Quarantine.Add(this);
                child?.StopJob(); // No backend survives uncertain browser shutdown.
                try {DisposeControllers();}
                catch(Exception) { } // The strong quarantine remains.
            }
            browser?.Dispose();
        }
        if(!certain) return false;

        try {await relay.DisposeAsync();}
        finally {if(child is not null) await child.DisposeAsync();}
        return true;
    }

    private void DisposeControllers()
    {
        Exception? first=null;
        foreach(var controller in controllers)
        {
            try {controller.Dispose();}
            catch(Exception error) {first??=error;}
        }
        controllers.Clear();
        if(first is not null) throw new InvalidOperationException("Could not retire all managed WebView controllers.",first);
    }

    private void ThrowIfStopping()
    {
        if(IsStopping) throw new InvalidOperationException("The managed WebView route has stopped admitting native work.");
    }

}
