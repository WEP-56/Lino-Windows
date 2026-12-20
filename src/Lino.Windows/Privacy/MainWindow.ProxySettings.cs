using System.Runtime.InteropServices;
using System.Windows;
using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

namespace Lino.Windows;

public partial class MainWindow
{
    private string? ResolveSpaceProxy(string raw)
    {
        if (!Guid.TryParse(raw, out var id) || session.Spaces.FirstOrDefault(s => s.Id == id) is not { } space)
            throw new FormatException("The Space no longer has a browser route.");
        // TabSurface invokes this before choosing the WebView2 environment
        // options, including for a pending popup or retry after failure.
        if (!privateMode) profile.MarkSpaceEnvironmentRequested(id);
        return SavedProxyProfiles.Resolve(space.Preferences, settings.SavedProxies);
    }

    internal bool RequiresSpaceProxyRestart(Guid spaceId) =>
        privateMode || !session.Spaces.Any(space => space.Id == spaceId) || profile.HasRequestedSpaceEnvironment(spaceId);

    // On success the caller owns the lease until it finishes the next operation.
    // No route, preferences, or catalog entries are modified here.
    internal async Task<IDisposable?> TryRetireCurrentSpaceRendererAsync(Guid spaceId,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (!ready || privateMode || Space.Id!=spaceId || Active is not { } tab ||
            rendererSpaces.GetValueOrDefault(tab.Id)!=spaceId || fullscreen || videoFullscreen || cancellationToken.IsCancellationRequested ||
            profile.TryBlockSpaceRenderers(spaceId) is not { } lease) return null;

        bool transfer=false;
        try
        {
            var key=spaceId.ToString();
            var windows=Application.Current.Windows.OfType<MainWindow>()
                .Where(window=>window.profile==profile&&!window.privateMode).ToArray();
            if (!windows.Contains(this) || profile.HasPendingNativeSpaceWork(spaceId) ||
                windows.Any(window=>window.Surface.HasLiveDownload ||
                    (window!=this && window.Surface.PreventsPeerRetirement(key)))) return null;

            var owned=rendererSpaces.Where(pair=>pair.Value==spaceId).Select(pair=>pair.Key).ToHashSet();
            var targets=Space.Tabs.Where(candidate=>owned.Contains(candidate.Id)).OrderBy(candidate=>candidate==tab).ToArray();
            if (targets.Length!=owned.Count) return null;
            var urls=targets.ToDictionary(target=>target.Id.ToString(),target=>target.Url,StringComparer.Ordinal);
            using (var watch=Surface.WatchSpaceRendererRetirement(key,tab.Id.ToString(),urls))
            {
                if (watch==null) return null;
                foreach (var target in targets) ReleaseRenderer(target.Id);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await watch.WaitForNormalExitAsync(timeout.Token);
            }
            if (!ready || Space.Id!=spaceId || Active!=tab) return null;
            transfer=true;
            return lease;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or COMException)
        {
            // The old settings are authoritative; do not unlock a new route.
            return null;
        }
        finally { if (!transfer) lease.Dispose(); }
    }

    internal async Task<bool> TryApplyFixedSpaceRouteAsync(Guid spaceId,
        IReadOnlyDictionary<string,string> expected,IReadOnlyDictionary<string,string> proposed,
        IReadOnlyList<SavedProxyProfile> catalog,CancellationToken cancellationToken)
    {
        VerifyAccess();
        if (privateMode || !ready || Space.Id!=spaceId || Active is not { } tab ||
            cancellationToken.IsCancellationRequested) return false;
        var space=Space;
        var old=new Dictionary<string,string>(expected,StringComparer.Ordinal);
        var draft=new Dictionary<string,string>(proposed,StringComparer.Ordinal);
        var oldCatalog=catalog.ToArray();
        bool StillCurrent()=>ready && ReferenceEquals(Space,space) && Active==tab;
        bool InputsUnchanged()=>settings.SavedProxies.SequenceEqual(oldCatalog) && space.Preferences.Count==old.Count &&
            old.All(pair=>space.Preferences.TryGetValue(pair.Key,out var value)&&value==pair.Value);
        bool CanContinue()=>StillCurrent() && InputsUnchanged() && !cancellationToken.IsCancellationRequested &&
            Application.Current.Windows.OfType<MainWindow>().Count(window=>window.profile==profile&&!window.privateMode)==1;
        if (!CanContinue() || !SavedProxyProfiles.IsFixedBindingChange(old,draft,oldCatalog)) return false;

        bool committed=false;
        try
        {
            using var lease=await TryRetireCurrentSpaceRendererAsync(spaceId,cancellationToken);
            if (lease==null || !CanContinue()) return false;
            store.SaveFixedSpaceRoute(session,settings,spaceId,draft);
            committed=true;
            return true;
        }
        catch (Exception ex) when (ex is BrowserStateConflictException or SqliteException)
        {
            return false;
        }
        finally
        {
            // Reopen only after exact retirement and successful commit. Other
            // tabs keep their catalog entries and reopen normally when selected.
            if (committed && !rendererSpaces.ContainsKey(tab.Id) && StillCurrent())
                _=ShowActive();
        }
    }

    private void OpenSpaceProxy()
    {
        if (privateMode) return;
        if (Privacy.SpacePrivacyDialog.Edit(this,Space,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,RequiresSpaceProxyRestart,
            focusProxy:true,applyFixedRoute:TryApplyFixedSpaceRouteAsync)) ProfileChanged();
    }

    internal bool SaveNamedProxies(IReadOnlyList<SavedProxyProfile> proxies)
    {
        var old = settings.SavedProxies;
        settings.SavedProxies = [..proxies];
        if (profile.SaveSettings()) return true;
        settings.SavedProxies = old;
        return false;
    }
}
