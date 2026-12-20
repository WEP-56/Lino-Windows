using System.Runtime.InteropServices;
using System.Windows;
using Lino.Core.Privacy;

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

            using (var watch=Surface.WatchSoleRendererRetirement(key,tab.Id.ToString()))
            {
                if (watch==null) return null;
                ReleaseRenderer(tab.Id);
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

    private void OpenSpaceProxy()
    {
        if (privateMode) return;
        if (Privacy.SpacePrivacyDialog.Edit(this,Space,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,RequiresSpaceProxyRestart,
            focusProxy:true)) ProfileChanged();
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
