using System.Windows;
using Lino.Windows.Privacy;

namespace Lino.Windows;

public partial class MainWindow
{
    internal void OpenSavedProxySubscriptions(Window owner)
    {
        if(!ready || ExcludesPublicIntegrations || SharedManagedSpaceLatched) return;
        try
        {
            var preview=SavedProxySubscriptionsDialog.Choose(owner,store,()=>settings.SavedProxies);
            if(preview is null || preview.Count==0 || !ready || ExcludesPublicIntegrations || SharedManagedSpaceLatched) return;
            ProxyProfilePicker.EditCatalogWithPreview(owner,()=>settings.SavedProxies,()=>SpaceSettingsTargets,
                ()=>settings.SavedHttpChains ?? [],SaveNamedProxyCatalog,preview);
        }
        catch(Exception error) when(error is FormatException or InvalidOperationException or System.IO.IOException or
            Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
        {
            if(ready && owner.IsLoaded)
                MessageBox.Show(owner,L("Could not open the protected subscription sources or proxy catalog. No route changed.",
                    "无法打开受保护的订阅源或代理目录，没有更改线路。"),L("Proxy subscriptions","代理订阅"),
                    MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}
