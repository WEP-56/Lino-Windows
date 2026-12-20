using Lino.Core.Privacy;

namespace Lino.Windows;

public partial class MainWindow
{
    internal bool SaveNamedProxies(IReadOnlyList<SavedProxyProfile> proxies)
    {
        var old = settings.SavedProxies;
        settings.SavedProxies = [..proxies];
        if (profile.SaveSettings()) return true;
        settings.SavedProxies = old;
        return false;
    }
}
