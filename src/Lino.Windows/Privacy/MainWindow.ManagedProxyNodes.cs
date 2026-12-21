using System.Windows;
using Lino.Windows.Privacy;

namespace Lino.Windows;

public partial class MainWindow
{
    internal bool OffersMixedChains=>ManagedPersistentMixedEnabled;
    internal void OpenSavedMixedChains(Window owner)
    {
        if(!OffersMixedChains||!ready||ExcludesPublicIntegrations||SharedManagedSpaceLatched)return;
        try{SavedHttpAdvancedChainsDialog.Manage(owner,store);}
        catch(Exception error) when(error is FormatException or InvalidOperationException or System.IO.IOException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
        {MessageBox.Show(owner,L("Could not open saved mixed chains.","无法打开已保存混合双跳链。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }

    internal void OpenSavedManagedProxyNodes(Window owner)
    {
        if(!ready || ExcludesPublicIntegrations || SharedManagedSpaceLatched) return;
        try {SavedManagedProxyNodesDialog.Manage(owner,store);}
        catch(Exception error) when(error is FormatException or InvalidOperationException or System.IO.IOException or
            Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
        {
            if(ready && owner.IsLoaded)
                MessageBox.Show(owner,L("Could not open the protected advanced node catalog. No route changed.",
                    "无法打开受保护高级节点目录，没有更改线路。"),L("Advanced nodes","高级节点"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}
