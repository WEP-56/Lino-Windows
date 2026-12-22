using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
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

    internal Task<IReadOnlyList<SavedMediaPermission>> ReadSettingsSpaceMediaPermissionsAsync(Guid id) =>
        WithNormalSpace(id,(surface,space)=>surface.ReadSpaceMediaPermissionsAsync(space));

    internal Task<bool> ResetSettingsSpaceMediaPermissionAsync(Guid id,SavedMediaPermission selection) =>
        WithNormalSpace(id,(surface,space)=>surface.ResetSpaceMediaPermissionAsync(space,selection));

    internal Task<int> ClearSettingsSpaceHostCookiesAsync(Guid id,string host) =>
        WithNormalSpace(id,(surface,space)=>surface.ClearSpaceHostCookiesAsync(space,host));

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
        var manage=ToolWindow.Button(L("Manage camera and microphone choices…","管理相机和麦克风权限…"),
            ()=>OpenMediaPermissions(dialog,owner,target));
        manage.HorizontalAlignment=HorizontalAlignment.Left;
        manage.Content="›";manage.Width=34;panel.Children.Add(ToolWindow.SettingsCard(ToolWindow.Label(L("Manage camera and microphone choices","管理摄像头和麦克风权限")),manage));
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
        button.Content="›";button.Width=34;AutomationProperties.SetName(button,caption);panel.Children.Add(ToolWindow.SettingsCard(ToolWindow.Label(caption),button));
    }

    private static void OpenMediaPermissions(Window parent, MainWindow owner, SpaceState target)
    {
        var caption=L("Saved camera and microphone choices","已保存的相机和麦克风权限");
        var dialog=new Window {
            Title=caption+" · "+target.Name, Owner=parent, ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, Width=540, Height=410, MinWidth=365, MinHeight=300
        };
        ToolWindowAppearance.Apply(dialog);
        var layout=new DockPanel();
        dialog.Content=ToolWindow.DialogContent(layout);
        var help=ToolWindow.Label(L("Reset an individual site's choice so it can ask again. This does not stop active recording.",
            "重置某个网站的选择后，网站可再次询问。这不会停止已在使用的相机或麦克风。"),12.5,muted:true);
        DockPanel.SetDock(help,Dock.Top);
        layout.Children.Add(help);

        var footer=new StackPanel { Margin=new Thickness(0,10,0,0) };
        DockPanel.SetDock(footer,Dock.Bottom); layout.Children.Add(footer);
        var status=ToolWindow.Label("",12.5,muted:true);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        footer.Children.Add(actions);
        var close=ToolWindow.Button(L("Close","关闭"),()=>dialog.Close());
        close.IsCancel=true; close.IsDefault=true;
        var reset=new Button { Content=L("Reset selected…","重置所选…"),IsEnabled=false,MinHeight=32,Margin=new Thickness(0,0,8,0) };
        actions.Children.Add(reset); actions.Children.Add(close);

        var list=new ListBox { Margin=new Thickness(0,10,0,0) };
        AutomationProperties.SetName(list,caption);
        layout.Children.Add(list);
        bool busy=false;
        void UpdateSelection() => reset.IsEnabled=!busy && list.SelectedItem is ListBoxItem { Tag: SavedMediaPermission };
        list.SelectionChanged+=(_,_)=>UpdateSelection();

        string Choice(SavedMediaPermission item) => (item.Kind==CoreWebView2PermissionKind.Camera ? L("Camera","相机") : L("Microphone","麦克风"))+
            " · "+(item.State==CoreWebView2PermissionState.Allow?L("Allowed","允许"):L("Blocked","阻止"));

        async Task RefreshAsync(string? outcome=null)
        {
            busy=true;UpdateSelection();list.Items.Clear();
            try
            {
                var entries=await owner.ReadSettingsSpaceMediaPermissionsAsync(target.Id);
                if(!dialog.IsVisible)return;
                foreach(var entry in entries)
                {
                    var label=ToolWindow.Label(entry.Origin+" · "+Choice(entry),13);
                    list.Items.Add(new ListBoxItem { Content=label,Tag=entry,ToolTip=entry.Origin,MinHeight=32 });
                }
                status.Text=outcome??(entries.Count==0?L("No saved camera or microphone choices.","没有已保存的相机或麦克风权限。"):"");
            }
            catch(InvalidOperationException)
            {
                if(dialog.IsVisible)status.Text=L("Open a webpage in this Space first, then try again.","请先在该空间打开网页，再重试。");
            }
            catch(COMException)
            {
                if(dialog.IsVisible)status.Text=L("WebView2 could not read this Space's permissions.","WebView2 未能读取该空间的权限。");
            }
            finally {busy=false;UpdateSelection();}
        }

        reset.Click+=async (_,_)=>{
            if(busy || list.SelectedItem is not ListBoxItem { Tag: SavedMediaPermission entry })return;
            if(MessageBox.Show(dialog,L($"Reset {entry.Origin} ({Choice(entry)}) in {target.Name}?",
                    $"重置 {target.Name} 中 {entry.Origin} 的权限（{Choice(entry)}）？"),caption,
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            busy=true;UpdateSelection();
            try
            {
                bool changed=await owner.ResetSettingsSpaceMediaPermissionAsync(target.Id,entry);
                if(dialog.IsVisible)await RefreshAsync(changed?L("Saved choice removed.","已移除所选权限。"):
                    L("The saved choice changed. The list has been refreshed.","该权限已变更，列表已刷新。"));
            }
            catch(InvalidOperationException)
            {
                status.Text=L("Open a webpage in this Space first, then try again.","请先在该空间打开网页，再重试。");
            }
            catch(COMException)
            {
                status.Text=L("WebView2 could not reset this choice.","WebView2 未能重置所选权限。");
            }
            finally {busy=false;UpdateSelection();}
        };
        dialog.Loaded+=async (_,_)=>await RefreshAsync();
        dialog.ShowDialog();
    }

    private static void AddClearHostCookies(Panel panel,Window ownerWindow,MainWindow owner,SpaceState target)
    {
        var caption=L("Clear cookies for one host…","清除单个域名的 Cookie…");
        var host=ToolWindow.Entry(L("Exact host name","完整域名"),"");
        var explanation=ToolWindow.Label(L("Enter a host such as account.example.com. Other hosts and parent domains are left alone.",
            "输入 account.example.com 这样的完整域名。不会清除其他域名或上级域名的 Cookie。"),12.5,muted:true);
        explanation.Margin=new Thickness(0,6,0,4);
        host.Margin=new Thickness(0,0,0,4);
        var clear=new Button { Content=caption, HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=false };
        bool busy=false;
        void Refresh() => clear.IsEnabled=!busy && SiteCookieScope.NormalizeHost(host.Text)!=null;
        host.TextChanged+=(_,_)=>Refresh();
        clear.Click+=async (_,_)=>{
            if(busy || SiteCookieScope.NormalizeHost(host.Text) is not { } domain)return;
            if(MessageBox.Show(ownerWindow,L($"Remove cookies stored under {domain} in {target.Name}? This can sign you out on that site.",
                    $"清除 {target.Name} 中属于 {domain} 的 Cookie？该网站可能会退出登录。"),
                caption,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            busy=true;Refresh();
            try
            {
                int count=await owner.ClearSettingsSpaceHostCookiesAsync(target.Id,domain);
                if(ownerWindow.IsVisible)MessageBox.Show(ownerWindow,count==0?L("No cookies for this host.","该域名没有 Cookie。"):
                    L($"Removed {count} cookies for this host.",$"已清除该域名的 {count} 项 Cookie。"),caption);
            }
            catch(InvalidOperationException)
            {
                if(ownerWindow.IsVisible)MessageBox.Show(ownerWindow,L("Open a webpage in this Space first, then try again.",
                    "请先在该空间打开网页，再重试。"),caption);
            }
            catch(COMException)
            {
                if(ownerWindow.IsVisible)MessageBox.Show(ownerWindow,L("WebView2 could not finish clearing this host.",
                    "WebView2 未能完成该域名的 Cookie 清理。"),caption,MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally {busy=false;Refresh();}
        };
        panel.Children.Add(explanation);panel.Children.Add(host);panel.Children.Add(clear);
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
        button.Content="›";button.Width=34;AutomationProperties.SetName(button,caption);panel.Children.Add(ToolWindow.SettingsCard(ToolWindow.Label(caption),button));
    }
}
