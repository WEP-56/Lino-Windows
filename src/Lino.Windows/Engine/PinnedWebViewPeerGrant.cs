using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

/// <summary>
/// One exact, non-renewable browser/Utility pair. The caller must establish
/// exclusive isolated-profile ownership and supply a held-socket tuple query.
/// This does not create a proxy or grant a group of processes access.
/// </summary>
internal sealed class PinnedWebViewPeerGrant : IDisposable
{
    private readonly CoreWebView2 core;
    private readonly CoreWebView2Environment environment;
    private readonly Dispatcher dispatcher;
    private readonly Action stopForwarding;
    private readonly Process browser;
    private readonly int browserId;
    private readonly object gate=new();
    private Process? utility;
    private int utilityId;
    private bool armed, revoked, disposed;

    internal PinnedWebViewPeerGrant(CoreWebView2 core,ManagedWebViewProfileTarget target,Dispatcher dispatcher,Action stopForwarding)
    {
        dispatcher.VerifyAccess();
        if(!target.Matches(core))
            throw new InvalidOperationException("The exact isolated profile mode and path are required.");
        this.core=core;
        this.dispatcher=dispatcher;
        this.stopForwarding=stopForwarding;
        environment=core.Environment;
        browserId=checked((int)core.BrowserProcessId);
        browser=Process.GetProcessById(browserId);
        try
        {
            Watch(browser);
            if(!BrowserStillAnchored()) throw new InvalidOperationException("The exact browser anchor is not live.");
            environment.ProcessInfosChanged+=OnProcessInfosChanged;
        }
        catch {browser.Dispose();throw;}
    }

    // This method and WebView2 runtime queries must run on the owning dispatcher.
    internal bool BrowserStillAnchored()
    {
        dispatcher.VerifyAccess();
        lock(gate) return !revoked && !browser.HasExited && core.BrowserProcessId==(uint)browserId;
    }

    internal bool TryPinObservedUtility(int pid,Func<int?> exactPeer,CancellationToken inspection)
    {
        dispatcher.VerifyAccess();
        lock(gate)
        {
            if(utility is not null || pid==browserId || inspection.IsCancellationRequested ||
                !BrowserStillAnchored() || !ContainsUtility(pid)) return false;
            var candidate=Process.GetProcessById(pid);
            bool retained=false;
            try
            {
                Watch(candidate);
                if(inspection.IsCancellationRequested || candidate.HasExited || exactPeer()!=pid ||
                    !ContainsUtility(pid) || candidate.HasExited || !BrowserStillAnchored() ||
                    inspection.IsCancellationRequested)
                    return false;
                utility=candidate;
                utilityId=pid;
                return retained=true;
            }
            finally {if(!retained) candidate.Dispose();}
        }
    }

    internal void Arm()
    {
        dispatcher.VerifyAccess();
        lock(gate)
        {
            if(armed || utility is null || utility.HasExited || !BrowserStillAnchored() ||
                !ContainsUtility(utilityId))
                throw new InvalidOperationException("The exact Utility grant cannot be armed.");
            armed=true;
        }
    }

    // Relay worker: no WebView2/dispatcher calls and no PID-based reopen.
    internal bool Allows(int pid)
    {
        lock(gate) return pid==utilityId && IsLiveGrant();
    }

    internal bool CanNavigate()
    {
        dispatcher.VerifyAccess();
        bool eligible;
        try
        {
            lock(gate)
                eligible=IsLiveGrant() && BrowserStillAnchored() && ContainsUtility(utilityId);
        }
        catch(Exception) {eligible=false;}
        if(!eligible) Revoke();
        return eligible;
    }

    private bool IsLiveGrant()=>armed && !revoked && utility is not null && !utility.HasExited && !browser.HasExited;

    internal void Revoke()
    {
        lock(gate) { revoked=true;armed=false; }
        stopForwarding();
    }

    private bool ContainsUtility(int pid)=>environment.GetProcessInfos().Count(p=>p.ProcessId==pid &&
        p.Kind==CoreWebView2ProcessKind.Utility)==1;

    private void Watch(Process process)
    {
        _=process.SafeHandle;
        process.Exited+=OnExactExit;
        process.EnableRaisingEvents=true;
    }

    private void OnExactExit(object? sender,EventArgs args)
    {
        // A candidate rejected during pinning can still have a queued exit event.
        lock(gate)
            if(!ReferenceEquals(sender,browser) && !ReferenceEquals(sender,utility)) return;
        Revoke();
    }

    private void OnProcessInfosChanged(object? sender,object args)
    {
        bool lost;
        try
        {
            dispatcher.VerifyAccess();
            lock(gate)
                lost=!revoked && (!BrowserStillAnchored() || (utility is not null &&
                    (utility.HasExited || !ContainsUtility(utilityId))));
        }
        catch(Exception) {lost=true;} // Unavailable membership is not authority.
        if(lost) Revoke();
    }

    // Call after the relay has stopped and the WebView2 controller has retired.
    public void Dispose()
    {
        dispatcher.VerifyAccess();
        Revoke();
        lock(gate)
        {
            if(disposed) return;
            disposed=true;
            environment.ProcessInfosChanged-=OnProcessInfosChanged;
            if(utility is not null)
            {
                utility.Exited-=OnExactExit;
                utility.Dispose();
            }
            browser.Exited-=OnExactExit;
            browser.Dispose();
        }
    }
}
