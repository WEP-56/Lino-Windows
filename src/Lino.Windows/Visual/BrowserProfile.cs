using System.Windows;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;

namespace Lino.Windows;

/// <summary>Durable data and settings are shared by normal windows on the UI dispatcher.
/// Each window has a local cursor and an independent WebView2 surface.</summary>
internal sealed partial class BrowserProfile : IDisposable
{
    private readonly DispatcherTimer save = new() { Interval=TimeSpan.FromMilliseconds(250) };
    // Monotonic for this profile's lifetime, shared by all normal windows on
    // the dispatcher. Failed or closed attempts cannot make a Space unused.
    private readonly HashSet<Guid> requestedSpaceEnvironments = [];
    private readonly Dictionary<Guid,HashSet<Task>> nativeSpaceWork = [];
    private readonly HashSet<Guid> rendererLeases = [];
    private bool disposed,stale;
    internal BrowserStore Store { get; }
    internal BrowserSettings Settings { get; }
    internal BrowserSession Session { get; }
    internal WindowSessions Windows { get; }
    internal MainWindow? LastFocused { get; set; }
    internal event Action<MainWindow,bool>? Changed;
    internal event Action<Guid>? BookmarksChanged;

    internal ManagedWebViewProfileTarget? ManagedStartupFixture { get; }

    internal BrowserProfile(ManagedWebViewProfileTarget fixture):this(fixture.FixtureDatabasePath)
    {
        ManagedStartupFixture=fixture;
    }

    internal BrowserProfile(string databasePath,BrowserSettings? temporarySettings=null)
    {
        Store=new BrowserStore(databasePath);
        if(temporarySettings==null)Store.RecoverInterruptedDownloads();
        Settings=temporarySettings??Store.LoadSettings();
        Session=Store.LoadSession();
        InitializeControlledExtensions(databasePath);
        if(!Settings.RestoreSession)
            foreach(var s in Session.Spaces){s.Tabs.RemoveAll(t=>t.Kind==TabKind.Normal);s.SelectedTabId=null;}
        if(!Session.Spaces.Any(s=>s.Id==Session.SelectedSpaceId))Session.SelectedSpaceId=Session.Spaces[0].Id;
        Windows=new WindowSessions(Session);
        save.Tick+=(_,_)=>Flush();
    }

    internal void MarkSpaceEnvironmentRequested(Guid spaceId) => requestedSpaceEnvironments.Add(spaceId);
    internal bool HasRequestedSpaceEnvironment(Guid spaceId) => requestedSpaceEnvironments.Contains(spaceId);

    // A closing HWND is removed from the window list before all its native
    // setup necessarily finishes. Keep the raw tasks here until they settle.
    internal void TrackNativeSpaceWork(Guid spaceId, Task task)
    {
        save.Dispatcher.VerifyAccess();
        if (task.IsCompleted) return;
        if (!nativeSpaceWork.TryGetValue(spaceId,out var work))
            nativeSpaceWork.Add(spaceId,work=[]);
        if (!work.Add(task)) return;
        _ = ForgetWhenCompleteAsync();

        async Task ForgetWhenCompleteAsync()
        {
            try { await task; }
            catch (Exception) { /* The caller owns the original task's error path. */ }
            finally
            {
                work.Remove(task);
                if (work.Count==0) nativeSpaceWork.Remove(spaceId);
            }
        }
    }

    internal bool HasPendingNativeSpaceWork(Guid spaceId)
    {
        save.Dispatcher.VerifyAccess();
        return nativeSpaceWork.TryGetValue(spaceId,out var work) && work.Any(task=>!task.IsCompleted);
    }

    internal bool IsCurrentForManagedStartup
    {
        get { save.Dispatcher.VerifyAccess(); return !disposed && !stale; }
    }

    internal bool IsSpaceRendererBlocked(Guid spaceId)
    {
        save.Dispatcher.VerifyAccess();
        return disposed || rendererLeases.Contains(spaceId) || ExtensionLifecycleFailed(spaceId) || IsManagedSpaceReserved(spaceId);
    }

    internal bool IsManagedSpaceReserved(Guid spaceId)
    {
        save.Dispatcher.VerifyAccess();
        return Session.Spaces.Any(space=>space.Id==spaceId && ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences));
    }

    internal IDisposable? TryBlockSpaceRenderers(Guid spaceId)
    {
        save.Dispatcher.VerifyAccess();
        if (disposed || stale || IsManagedSpaceReserved(spaceId) || !Session.Spaces.Any(space=>space.Id==spaceId) ||
            !rendererLeases.Add(spaceId)) return null;
        return new RendererLease(this,spaceId);
    }

    private sealed class RendererLease(BrowserProfile owner, Guid spaceId) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            owner.save.Dispatcher.VerifyAccess();
            if (released) return;
            released=true;
            owner.rendererLeases.Remove(spaceId);
        }
    }

    internal void Persist()
    {
        if(disposed||stale)return;
        save.Stop();save.Start();
    }
    internal void Flush()
    {
        save.Stop();
        if(disposed||stale)return;
        try{Store.SaveSession(Session);}
        catch(BrowserStateConflictException){ReportConflict();}
    }
    internal bool SaveManagedIntentForRestart(Guid spaceId,SavedProxyProfile route,bool disable,string? capturedIntent,
        SavedHttpProxyChain? chain=null)
    {
        if (disable && chain is not null) return false;
        Flush();
        if (disposed || stale) return false;
        if (disable) Store.DisableManagedSpaceOnRestart(Session,Settings,spaceId,capturedIntent,route);
        else if (chain is not null) Store.ReserveManagedHttpChainOnRestart(Session,Settings,spaceId,chain);
        else Store.ReserveManagedSpaceOnRestart(Session,Settings,spaceId,route);
        // The normal close/OnExit flush must not attempt to rewrite the new
        // durable revision from the intentionally unchanged live snapshot.
        stale=true;
        return true;
    }

    internal bool ReserveManagedAdvancedForRestart(Guid spaceId,ManagedProxyNodeSnapshot catalog,SavedManagedProxyNode node)
    {
        Flush();
        if(disposed || stale) return false;
        Store.ReserveManagedAdvancedOnRestart(Session,Settings,spaceId,catalog,node);
        stale=true;
        return true;
    }

    internal bool ReserveManagedMixedForRestart(Guid spaceId,HttpAdvancedChainSnapshot chains,ManagedProxyNodeSnapshot nodes,SavedHttpAdvancedChain chain)
    {
        Flush();if(disposed||stale)return false;
        Store.ReserveManagedMixedOnRestart(Session,Settings,spaceId,chains,nodes,chain);stale=true;return true;
    }

    internal bool SaveSettings(){
        if(disposed||stale)return false;
        try{Store.SaveSettings(Settings);return true;}
        catch(BrowserStateConflictException){ReportConflict();return false;}
    }
    internal void ReportConflict(){
        if(stale)return;
        stale=true;
        save.Stop();
        if(LastFocused is {} front)
            MessageBox.Show(front,MainWindow.L("Another process changed this profile. Lino will not overwrite it. Close all Lino windows and reopen before making changes.",
                "另一个进程更改了此配置，Lino 不会覆盖它。请关闭所有 Lino 窗口并重新打开后再修改。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    internal void Notify(MainWindow origin,bool structure)
    {
        if(structure)Windows.Reconcile();
        Persist();
        Changed?.Invoke(origin,structure);
    }
    internal void NotifyBookmarksChanged(Guid spaceId)
    {
        if(disposed||stale)return;
        BookmarksChanged?.Invoke(spaceId);
    }
    public void Dispose()
    {
        if(disposed)return;
        try{Flush();}
        finally{
            disposed=true;
            Store.Dispose();
        }
    }
}
