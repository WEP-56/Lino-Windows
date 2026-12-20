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
