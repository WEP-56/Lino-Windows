using Lino.Core.Privacy;

namespace Lino.Windows;

public partial class MainWindow
{
    private void OpenSpaceProxy()
    {
        if (privateMode) return;
        if (Privacy.SpacePrivacyDialog.Edit(this,Space,settings.SavedProxies,SpaceSettingsTargets,SaveNamedProxies,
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
