using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class ManagedTemporarySpaceDialog
{
    internal sealed record Selection(SavedProxyProfile Profile,string ArchivePath,ManagedUpstreamCredentials? Credentials=null,
        SavedProxyProfile? SecondHop=null,SavedHttpProxyChain? Preset=null,ManagedProtocolRoute? Protocol=null,SavedManagedProxyNode? SavedNode=null);

    // Enable only after the real window-to-pinned-child HTTPS path is verified.
    private static readonly bool SessionHttpsAuthenticationEnabled=true;
    // Only enable after the native route can prove authenticated CONNECT and rejection.
    private static readonly bool SessionSocksAuthenticationEnabled=true;

    internal static bool CanUseSessionCredentials(SavedProxyProfile profile) =>
        (SessionHttpsAuthenticationEnabled && profile.Endpoint.StartsWith("https://",StringComparison.Ordinal)) ||
        (SessionSocksAuthenticationEnabled && profile.Endpoint.StartsWith("socks5://",StringComparison.Ordinal));
    private static readonly bool SessionHttpChainEnabled=true;

    internal static Selection? SelectPreset(SavedHttpProxyChain pair,string archivePath,
        IReadOnlyList<SavedProxyProfile> nodes,IReadOnlyList<SavedHttpProxyChain> presets) =>
        SessionHttpChainEnabled && SavedHttpProxyChains.TryResolve(pair,nodes,presets,out var first,out var second) &&
        CanPair(first,second) ? new(first,archivePath,SecondHop:second,Preset:pair) : null;

    // Only collects a draft. The launcher must revalidate the live catalog and
    // verify the archive before starting any process or opening a window.
    internal static Selection? Choose(Window owner, IReadOnlyList<SavedProxyProfile> catalog,IReadOnlyList<SavedHttpProxyChain> presets,
        IReadOnlyList<SavedManagedProxyNode>? savedNodes=null)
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
        if(SessionHttpsAuthenticationEnabled || SessionSocksAuthenticationEnabled)
        {
            requireAuthentication=new CheckBox
            {
                Content=L("Use proxy credentials for this window only","仅在本窗口使用代理凭据"),
                IsEnabled=false,Margin=new Thickness(0,6,0,0)
            };
            body.Children.Add(requireAuthentication);
        }
        CheckBox? useChain=null;
        ComboBox? secondPicker=null;
        TextBlock? exitLabel=null;
        SavedProxyProfile[] secondChoices=[];
        if(SessionHttpChainEnabled)
        {
            useChain=new CheckBox
            {
                Content=L("Use two HTTP proxies for this window","仅在本窗口使用两个 HTTP 代理"),
                IsEnabled=false,Margin=new Thickness(0,6,0,0)
            };
            secondPicker=new ComboBox {MinHeight=32,Visibility=Visibility.Collapsed};
            AutomationProperties.SetName(secondPicker,L("Second saved HTTP proxy","第二个已保存的 HTTP 代理"));
            exitLabel=ToolWindow.Label(L("Exit (second proxy)","出口（第二跳代理）"),13,true);
            exitLabel.Margin=new Thickness(0,8,0,0);
            exitLabel.Visibility=Visibility.Collapsed;
            body.Children.Add(useChain);
            body.Children.Add(exitLabel);
            body.Children.Add(secondPicker);
        }
        if (choices.Count == 0)
            body.Children.Add(ToolWindow.Label(L("No eligible saved proxies.", "没有可用的已保存代理。"), 12, muted: true));

        var visiblePairs=SessionHttpChainEnabled?presets.Where(p=>p is not null).ToArray():[];
        ComboBox? presetPicker=null;
        if(visiblePairs.Length>0)
        {
            string label=L("Saved HTTP pair","已保存的 HTTP 代理组合");
            presetPicker=new ComboBox {MinHeight=32,Margin=new Thickness(0,6,0,0)};
            AutomationProperties.SetName(presetPicker,label);
            presetPicker.ItemsSource=new[]{L("Choose proxies manually","手动选择代理")}.Concat(visiblePairs.Select(p=>
                SelectPreset(p,"",catalog,presets) is { SecondHop:{} exit } resolved
                    ?$"{p.Name} · {resolved.Profile.Name} → {exit.Name}"
                    :$"{p.Name} · {L("Unavailable","不可用")}")).ToArray();
            presetPicker.SelectedIndex=0;
            body.Children.Add(ToolWindow.Label(label,13,true));
            body.Children.Add(presetPicker);
        }
        string? archivePath = null;
        var archive = ToolWindow.Label(
            L("Requires the verified official sing-box 1.14.7 Windows x64 runtime. Choose or get it explicitly.",
              "需要已校验的官方 sing-box 1.14.7 Windows x64 运行时。请明确选择或获取。"), 12, muted: true);
        archive.TextWrapping = TextWrapping.Wrap;
        var choose = ToolWindow.Button(L("Choose runtime…", "选择运行时…"), () =>
        {
            if(RuntimeArchiveDialog.Choose(dialog) is not { } path) return;
            archivePath=path;
            archive.Text=Path.GetFileName(path)+L(" (verified; checked again at launch)","（已校验，启动时再次验证）");
        });
        AutomationProperties.SetAutomationId(choose,"ManagedRuntimePicker");
        var archiveCard = ToolWindow.SettingsCard(archive, choose);
        archiveCard.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(archiveCard);

        Selection? result = null;
        if(ManagedProtocolDialog.Enabled.Count>0)
        {
            var advanced=ToolWindow.Button(L("Advanced protocol…","高级代理协议…"),()=>{
                if(archivePath is not { } path) return;
                var protocol=ManagedProtocolDialog.Choose(dialog);
                if(protocol is null) return;
                result=new(protocol.Profile,path,Protocol:protocol);
                dialog.DialogResult=true;
            });
            advanced.IsEnabled=false;
            AutomationProperties.SetAutomationId(advanced,"ManagedAdvancedRoute");
            choose.Click+=(_,_)=>advanced.IsEnabled=archivePath is not null;
            body.Children.Add(advanced);
        }
        if(savedNodes is {Count:>0})
        {
            var saved=ToolWindow.Button(L("Use saved advanced node…","使用已保存高级节点…"),()=>{
                if(archivePath is not {} path) return;
                var protocol=SavedManagedProxyNodesDialog.ChooseForLaunch(dialog,savedNodes);
                if(protocol is null) return;
                if(protocol.SavedNodeOrigin is not {} node) {protocol.Dispose();return;}
                result=new(protocol.Profile,path,Protocol:protocol,SavedNode:node);
                dialog.DialogResult=true;
            });
            saved.IsEnabled=false;
            AutomationProperties.SetAutomationId(saved,"ManagedSavedAdvancedRoute");
            choose.Click+=(_,_)=>saved.IsEnabled=archivePath is not null;
            body.Children.Add(saved);
        }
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
            if (archivePath is not { } path) return;
            if(presetPicker is {SelectedIndex:>0})
            {
                result=SelectPreset(visiblePairs[presetPicker.SelectedIndex-1],path,catalog,presets);
                if(result is not null) dialog.DialogResult=true;
                return;
            }
            if(proxy.SelectedIndex<0) return;
            var selected=choices[proxy.SelectedIndex];
            var second=useChain?.IsChecked==true && secondPicker!.SelectedIndex>=0?
                secondChoices[secondPicker.SelectedIndex]:null;
            if(useChain?.IsChecked==true && second is null) return;
            bool wantsCredentials=second is null && requireAuthentication?.IsChecked==true;
            var credentials=wantsCredentials?PromptCredentials(dialog,selected):null;
            if(wantsCredentials && credentials is null) return;
            result=new(selected,path,credentials,second);
            dialog.DialogResult = true;
        });
        proceed.IsEnabled = false;
        void Refresh()
        {
            bool manual=presetPicker is not {SelectedIndex:>0};
            proxy.IsEnabled=manual;
            if(!manual)
            {
                if(requireAuthentication is not null) requireAuthentication.IsEnabled=false;
                if(useChain is not null) useChain.IsEnabled=false;
                if(secondPicker is not null) secondPicker.IsEnabled=false;
                proceed.IsEnabled=archivePath is { } path &&
                    SelectPreset(visiblePairs[presetPicker!.SelectedIndex-1],path,catalog,presets) is not null;
                return;
            }
            if(requireAuthentication is not null) requireAuthentication.IsEnabled=proxy.SelectedIndex>=0 &&
                CanUseSessionCredentials(choices[proxy.SelectedIndex]);
            if(useChain is not null) useChain.IsEnabled=secondChoices.Length>0;
            if(secondPicker is not null) secondPicker.IsEnabled=true;
            if(secondPicker is not null && exitLabel is not null)
                secondPicker.Visibility=exitLabel.Visibility=useChain?.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            proceed.IsEnabled=proxy.SelectedIndex>=0 && archivePath is not null &&
                (useChain?.IsChecked!=true || secondPicker!.SelectedIndex>=0);
        }
        proxy.SelectionChanged += (_, _) =>
        {
            if(requireAuthentication is not null)
            {
                requireAuthentication.IsChecked=false;
                requireAuthentication.IsEnabled=proxy.SelectedIndex>=0 &&
                    CanUseSessionCredentials(choices[proxy.SelectedIndex]);
            }
            if(useChain is not null && secondPicker is not null)
            {
                useChain.IsChecked=false;
                secondChoices=proxy.SelectedIndex>=0?choices.Where(candidate=>CanPair(choices[proxy.SelectedIndex],candidate)).ToArray():[];
                secondPicker.ItemsSource=secondChoices.Select(profile=>$"{profile.Name} ({profile.Endpoint})").ToArray();
                secondPicker.SelectedIndex=-1;
                useChain.IsEnabled=secondChoices.Length>0;
            }
            Refresh();
        };
        if(useChain is not null && secondPicker is not null)
        {
            useChain.Checked+=(_,_)=>{if(requireAuthentication is not null) requireAuthentication.IsChecked=false;Refresh();};
            useChain.Unchecked+=(_,_)=>{secondPicker.SelectedIndex=-1;Refresh();};
            secondPicker.SelectionChanged+=(_,_)=>Refresh();
            if(requireAuthentication is not null)
                requireAuthentication.Checked+=(_,_)=>useChain.IsChecked=false;
        }
        if(presetPicker is not null) presetPicker.SelectionChanged+=(_,_)=>Refresh();
        choose.Click += (_, _) => Refresh();
        buttons.Children.Add(cancel);
        proceed.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(proceed);
        body.Children.Add(buttons);
        try
        {
            if(dialog.ShowDialog()==true) return result;
            result?.Credentials?.Dispose();result?.Protocol?.Dispose();
            return null;
        }
        catch {result?.Credentials?.Dispose();result?.Protocol?.Dispose();throw;}
    }

    private static bool CanPair(SavedProxyProfile first,SavedProxyProfile second)
    {
        try {ManagedSingBoxConfig.RequireHttpChain(first,second);return true;}
        catch(FormatException) {return false;}
    }

    private static ManagedUpstreamCredentials? PromptCredentials(Window owner,SavedProxyProfile profile) => PromptCredentialsWithPicker(owner,profile,null);

    internal static ManagedUpstreamCredentials? PromptCredentialsWithPicker(Window owner,SavedProxyProfile profile,Func<Window,string?>? pickPublicCa)
    {
        if(!CanUseSessionCredentials(profile)) return null;
        bool socks=profile.Endpoint.StartsWith("socks5://",StringComparison.Ordinal);
        string title=socks?L("SOCKS5 proxy credentials","SOCKS5 代理凭据"):L("HTTPS proxy credentials","HTTPS 代理凭据");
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
        CheckBox? acknowledge=null;
        if(socks)
        {
            var warning=ToolWindow.Label(L("SOCKS5 sends the username and password in plain text to the proxy server. Use a trusted route only.",
                "SOCKS5 会以明文向代理服务器发送用户名和密码。请仅使用可信的连接。"),12,true);
            warning.TextWrapping=TextWrapping.Wrap;
            body.Children.Add(warning);
            acknowledge=new CheckBox {Content=L("I understand this proxy-hop risk","我了解此连接风险"),Margin=new Thickness(0,6,0,8)};
            AutomationProperties.SetName(acknowledge,L("Accept SOCKS5 plaintext proxy-hop risk","确认 SOCKS5 明文连接风险"));
            body.Children.Add(acknowledge);
        }
        string? publicCa=null;
        if(!socks)
        {
            var caLabel=ToolWindow.Label(L("Default system certificate trust","默认系统证书信任"),12,muted:true);
            caLabel.TextWrapping=TextWrapping.Wrap;
            var choose=ToolWindow.Button(L("Choose public CA PEM…","选择 CA 公钥证书 PEM…"),()=>
            {
                var picker=new Microsoft.Win32.OpenFileDialog{Title=L("Choose a trusted public CA certificate","选择可信 CA 公钥证书"),CheckFileExists=true,Multiselect=false,Filter="PEM certificates (*.pem;*.crt)|*.pem;*.crt"};
                string? chosenPath=pickPublicCa is null?(picker.ShowDialog(dialog)==true?picker.FileName:null):pickPublicCa(dialog);
                if(chosenPath is null)return;
                try
                {
                    string path=chosenPath;
                    if(!Path.IsPathFullyQualified(path)||Path.GetPathRoot(path) is not {Length:3} root||root[1]!=':'||new DriveInfo(root).DriveType!=DriveType.Fixed)throw new FormatException();
                    var loaded=ManagedProtocolRoute.ReadPublicCa(path);
                    string subject=new(loaded.Subject.Where(c=>!char.IsControl(c)).Take(200).ToArray());
                    if(MessageBox.Show(dialog,L($"Use this public CA instead of default system trust, only for this HTTPS proxy session? The proxy server name must still match. Windows trust will not change.\n\n{subject}\nSHA-256: {loaded.Thumbprint}",$"仅本次 HTTPS 代理会话使用此 CA 取代默认系统证书信任？仍须匹配代理服务器名称，不更改 Windows 信任。\n\n{subject}\nSHA-256: {loaded.Thumbprint}"),title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    publicCa=loaded.Pem;caLabel.Text=subject+"\nSHA-256: "+loaded.Thumbprint;
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Security.Cryptography.CryptographicException)
                {MessageBox.Show(dialog,L("Choose one valid PEM public CA certificate, not a private key or bundle.","请选择单个有效的 PEM CA 公钥证书，不支持私钥或证书集合。"),title,MessageBoxButton.OK,MessageBoxImage.Warning);}
            });
            var clear=ToolWindow.Button(L("Use system trust","使用系统证书信任"),()=>{publicCa=null;caLabel.Text=L("Default system certificate trust","默认系统证书信任");});
            AutomationProperties.SetAutomationId(choose,"HttpsCredentialsChooseCa");
            AutomationProperties.SetAutomationId(clear,"HttpsCredentialsClearCa");
            AutomationProperties.SetAutomationId(caLabel,"HttpsCredentialsCaStatus");
            var row=new WrapPanel();row.Children.Add(choose);row.Children.Add(clear);body.Children.Add(row);body.Children.Add(caLabel);
        }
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
            if(acknowledge is not null && acknowledge.IsChecked!=true) return;
            using var secret=password.SecurePassword;
            try {credentials=new ManagedUpstreamCredentials(profile,user.Text,secret,publicCa);}
            catch(FormatException)
            {
                notice.Text=L("Enter a valid username and password for this proxy endpoint.","请输入此代理端点的有效用户名和密码。");
                return;
            }
            dialog.DialogResult=true;
        });
        accept.IsDefault=!socks;
        if(acknowledge is not null)
        {
            accept.IsEnabled=false;
            acknowledge.Checked+=(_,_)=>accept.IsEnabled=true;
            acknowledge.Unchecked+=(_,_)=>accept.IsEnabled=false;
        }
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
