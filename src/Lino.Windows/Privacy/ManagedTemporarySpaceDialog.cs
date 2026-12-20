using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class ManagedTemporarySpaceDialog
{
    internal sealed record Selection(SavedProxyProfile Profile,string ArchivePath,ManagedUpstreamCredentials? Credentials=null);

    // Enable only after the real window-to-pinned-child HTTPS path is verified.
    private static readonly bool SessionHttpsAuthenticationEnabled=false;

    // Only collects a draft. The launcher must revalidate the live catalog and
    // verify the archive before starting any process or opening a window.
    internal static Selection? Choose(Window owner, IReadOnlyList<SavedProxyProfile> catalog)
    {
        var choices = new List<SavedProxyProfile>();
        foreach (var item in catalog.GroupBy(profile => profile.Id).Where(group => group.Count() == 1).Select(group => group.Single()))
        {
            try { choices.Add(SavedProxyProfiles.Create(item.Name, item.Endpoint, [], item.Id)); }
            catch (Exception e) when (e is ArgumentException or FormatException) { }
        }

        var title = L("Managed Temporary Space", "托管临时空间");
        var dialog = new Window
        {
            Title = title, Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = 460, ResizeMode = ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body = new StackPanel();
        dialog.Content = ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title, 24, true));
        var warning = ToolWindow.Label(
            L("Experimental: the proxy applies to HTTP(S) browsing in this new Temporary Space only. It is not a VPN or a WebRTC protection mode. Existing windows and saved settings stay unchanged.",
              "实验功能：代理仅用于新开的临时空间中的 HTTP(S) 浏览。这不是 VPN，也不保证 WebRTC 走代理。现有窗口和已保存的设置不变。"), 13, muted: true);
        warning.TextWrapping = TextWrapping.Wrap;
        warning.Margin = new Thickness(0, 8, 0, 16);
        body.Children.Add(warning);

        var proxyLabel = L("Saved proxy", "已保存的代理");
        var proxy = new ComboBox
        {
            ItemsSource = choices.Select(profile => $"{profile.Name} · {profile.Endpoint}").ToArray(), MinHeight = 32
        };
        AutomationProperties.SetName(proxy, proxyLabel);
        body.Children.Add(ToolWindow.Label(proxyLabel, 13, true));
        body.Children.Add(proxy);
        CheckBox? requireAuthentication=null;
        if(SessionHttpsAuthenticationEnabled)
        {
            requireAuthentication=new CheckBox
            {
                Content=L("Use HTTPS proxy credentials for this window only","仅在本窗口使用 HTTPS 代理凭据"),
                IsEnabled=false,Margin=new Thickness(0,6,0,0)
            };
            body.Children.Add(requireAuthentication);
        }
        if (choices.Count == 0)
            body.Children.Add(ToolWindow.Label(L("No eligible saved proxies.", "没有可用的已保存代理。"), 12, muted: true));

        string? archivePath = null;
        var archive = ToolWindow.Label(
            L("Requires the official sing-box 1.14.7 Windows x64 ZIP. Lino does not download it or save your selection.",
              "需要官方 sing-box 1.14.7 Windows x64 ZIP。Lino 不会自动下载，也不会保存本次选择。"), 12, muted: true);
        archive.TextWrapping = TextWrapping.Wrap;
        var choose = ToolWindow.Button(L("Choose local archive…", "选择本地压缩包…"), () =>
        {
            var picker = new OpenFileDialog
            {
                Title = L("Choose the official sing-box 1.14.7 Windows x64 ZIP", "选择官方 sing-box 1.14.7 Windows x64 ZIP"),
                CheckFileExists = true, Multiselect = false,
                Filter = L("ZIP archives (*.zip)|*.zip", "ZIP 压缩包 (*.zip)|*.zip")
            };
            if (picker.ShowDialog(dialog) != true) return;
            string path = picker.FileName;
            archivePath = Path.IsPathFullyQualified(path) && Path.GetPathRoot(path) is { Length: 3 } root &&
                          root[1] == ':' && new DriveInfo(root).DriveType == DriveType.Fixed ? path : null;
            archive.Text = archivePath is null
                ? L("Choose a ZIP on a local fixed drive.", "请选择本地固定磁盘上的 ZIP 文件。")
                : Path.GetFileName(archivePath);
        });
        var archiveCard = ToolWindow.SettingsCard(archive, choose);
        archiveCard.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(archiveCard);

        Selection? result = null;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = ToolWindow.Button(L("Cancel", "取消"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        var proceed = ToolWindow.Button(L("Continue", "继续"), () =>
        {
            if (proxy.SelectedIndex < 0 || archivePath is not { } path) return;
            var selected=choices[proxy.SelectedIndex];
            var credentials=requireAuthentication?.IsChecked==true?PromptCredentials(dialog,selected):null;
            if(requireAuthentication?.IsChecked==true && credentials is null) return;
            result=new(selected,path,credentials);
            dialog.DialogResult = true;
        });
        proceed.IsEnabled = false;
        void Refresh() => proceed.IsEnabled = proxy.SelectedIndex >= 0 && archivePath is not null;
        proxy.SelectionChanged += (_, _) =>
        {
            if(requireAuthentication is not null)
            {
                requireAuthentication.IsChecked=false;
                requireAuthentication.IsEnabled=proxy.SelectedIndex>=0 &&
                    choices[proxy.SelectedIndex].Endpoint.StartsWith("https://",StringComparison.Ordinal);
            }
            Refresh();
        };
        choose.Click += (_, _) => Refresh();
        buttons.Children.Add(cancel);
        proceed.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(proceed);
        body.Children.Add(buttons);
        try
        {
            if(dialog.ShowDialog()==true) return result;
            result?.Credentials?.Dispose();
            return null;
        }
        catch {result?.Credentials?.Dispose();throw;}
    }

    private static ManagedUpstreamCredentials? PromptCredentials(Window owner,SavedProxyProfile profile)
    {
        if(!SessionHttpsAuthenticationEnabled || !profile.Endpoint.StartsWith("https://",StringComparison.Ordinal))
            return null;
        string title=L("HTTPS proxy credentials","HTTPS 代理凭据");
        var dialog=new Window
        {
            Title=title,Owner=owner,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=410,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        body.Children.Add(ToolWindow.Label(profile.Endpoint,12,muted:true));
        body.Children.Add(ToolWindow.Label(L("Used only for this window. Lino does not save these credentials.",
            "凭据仅用于本窗口，Lino 不会保存。"),12,muted:true));
        string userLabel=L("Proxy username","代理用户名");
        string passwordLabel=L("Proxy password","代理密码");
        body.Children.Add(ToolWindow.Label(userLabel,12));
        var user=ToolWindow.Entry(userLabel,"");
        user.MaxLength=128;
        body.Children.Add(user);
        body.Children.Add(ToolWindow.Label(passwordLabel,12));
        var password=new PasswordBox {MaxLength=256};
        AutomationProperties.SetName(password,passwordLabel);
        body.Children.Add(password);
        var notice=ToolWindow.Label("",12);
        body.Children.Add(notice);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;
        buttons.Children.Add(cancel);
        ManagedUpstreamCredentials? credentials=null;
        var accept=ToolWindow.Button(L("Continue","继续"),()=>
        {
            using var secret=password.SecurePassword;
            try {credentials=new ManagedUpstreamCredentials(profile,user.Text,secret);}
            catch(FormatException)
            {
                notice.Text=L("Enter a valid username and password for this HTTPS endpoint.","请输入此 HTTPS 端点的有效用户名和密码。");
                return;
            }
            dialog.DialogResult=true;
        });
        accept.IsDefault=true;
        ToolWindow.Accent(accept);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);
        try
        {
            if(dialog.ShowDialog()==true) return credentials;
            credentials?.Dispose();
            return null;
        }
        catch {credentials?.Dispose();throw;}
        finally {password.Clear();user.Clear();}
    }
}
