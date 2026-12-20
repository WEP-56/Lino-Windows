using System.Windows;
using System.Windows.Controls;
using Lino.Core;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    internal IReadOnlyList<SpaceState> SpaceSettingsTargets=>session.Spaces;
    internal void SaveLibraryPreferences(bool broadcast)
    {
        if(broadcast)SaveSettings();else profile.SaveSettings();
    }
    internal Task ClearSettingsSpaceDataAsync(Guid id,CoreWebView2BrowsingDataKinds kind) =>
        WithNormalSpace(id,(surface,space)=>surface.ClearSpaceDataAsync(space,kind));

    internal Task<int> ResetSettingsSpaceMediaPermissionsAsync(Guid id) =>
        WithNormalSpace(id,(surface,space)=>surface.ResetSpaceMediaPermissionsAsync(space));

    private T WithNormalSpace<T>(Guid id, Func<Lino.Windows.Engine.TabSurface,string,T> run)
    {
        // Search only our profile's normal windows; never touch private or unrelated Spaces.
        foreach(var win in Application.Current.Windows.OfType<MainWindow>().Where(w=>w.profile==profile && !w.privateMode))
            try { return run(win.Surface,id.ToString()); }
            catch(InvalidOperationException) { }
        throw new InvalidOperationException("Open a page in the requested Space first.");
    }
}

internal static partial class LibraryWindows
{
    private static void AddResetMediaPermissionButton(Panel panel,Window dialog,MainWindow owner,SpaceState target)
    {
        var caption=L("Reset camera and microphone permissions…","重置相机和麦克风权限…");
        var button=new Button { Content=caption, HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,2,0,0) };
        button.Click+=async (_,_)=>{
            var ask=L($"Remove saved camera and microphone choices for all sites in {target.Name}? Sites can ask again. This does not stop active camera or microphone use.",
                $"移除 {target.Name} 中所有网站已记住的相机和麦克风权限选择？网站可再次询问。正在使用的相机或麦克风不会因此停止。");
            if(MessageBox.Show(dialog,ask,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            button.IsEnabled=false;
            try {
                int count=await owner.ResetSettingsSpaceMediaPermissionsAsync(target.Id);
                if(dialog.IsVisible)MessageBox.Show(dialog,count==0?L("No saved media permissions.","没有已保存的相机或麦克风权限。"):
                    L($"Reset {count} media permission choices.",$"已重置 {count} 项相机或麦克风权限选择。"),caption);
            }
            catch(InvalidOperationException) {
                if(dialog.IsVisible)MessageBox.Show(dialog,L("Open a webpage in this Space first, then try again.","请先在该空间打开网页，再重试。"),caption);
            }
            catch(System.Runtime.InteropServices.COMException) {
                if(dialog.IsVisible)MessageBox.Show(dialog,L("WebView2 could not finish resetting permissions.","WebView2 未能完成权限重置。"),caption,
                    MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally { button.IsEnabled=true; }
        };
        panel.Children.Add(button);
    }

    private static void AddClearProfileButton(Panel panel,Window dialog,MainWindow owner,SpaceState target,string caption,CoreWebView2BrowsingDataKinds kind,string ask)
    {
        var button=new Button { Content=caption, HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,2,0,0) };
        button.Click+=async (_,_)=>{
            if(MessageBox.Show(dialog,ask,caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            button.IsEnabled=false;
            try
            {
                await owner.ClearSettingsSpaceDataAsync(target.Id,kind);
                if(dialog.IsVisible)MessageBox.Show(dialog,L("Data cleared for this Space.","已清除该空间的数据。"),caption);
            }
            catch(InvalidOperationException) {
                if(dialog.IsVisible)MessageBox.Show(dialog,L("Open a webpage in this Space first, then try again.","请先在该空间打开网页，再重试。"),caption,MessageBoxButton.OK,MessageBoxImage.Information);
            }
            catch(System.Runtime.InteropServices.COMException) {
                if(dialog.IsVisible)MessageBox.Show(dialog,L("WebView2 could not clear the requested data.","WebView2 未能清除指定数据。"),caption,MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally { button.IsEnabled=true; }
        };
        panel.Children.Add(button);
    }
}
