using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class ManagedProtocolDialog
{
    // Enable each option independently after real native positive/negative
    // protocol evidence. Never offer unverified advanced routes as ordinary fixed proxies.
    internal static IReadOnlyList<ManagedProtocol> Enabled {get;}=Array.AsReadOnly(new[]
        {ManagedProtocol.Vless,ManagedProtocol.VMess,ManagedProtocol.Shadowsocks,ManagedProtocol.Trojan,ManagedProtocol.Hysteria2});

    internal static ManagedProtocolRoute? Choose(Window owner,bool saving=false)
    {
        if(Enabled.Count==0) return null;
        string title=saving?L("Advanced protected node","高级受保护节点"):L("Advanced proxy (this window only)","高级代理（仅限本窗口）");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=470,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        var description=ToolWindow.Label(saving
            ? L("Credentials and optional CA are protected for this Windows account. The node is not activated or bound to an ordinary Space by saving it.",
                "凭据和可选 CA 由当前 Windows 账户保护。保存节点不会激活线路，也不会绑定普通空间。")
            : L("This temporary route is never saved. No raw configuration, insecure TLS, transport plugins or persistent proxy settings.",
                "仅在临时窗口使用此配置，不保存。此处不支持原始配置、不安全 TLS、传输插件或持久代理设置。"),12,muted:true);
        description.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(description);

        body.Children.Add(ToolWindow.Label(L("Protocol","协议"),12,true));
        var kinds=new ComboBox {ItemsSource=Enabled.Select(Display).ToArray(),MinHeight=32};
        AutomationProperties.SetName(kinds,L("Protocol","协议"));
        AutomationProperties.SetAutomationId(kinds,"ManagedProtocolKind");
        body.Children.Add(kinds);
        string serverLabel=L("Server and port (host:port)","服务器与端口（host:port）");
        body.Children.Add(ToolWindow.Label(serverLabel,12,true));
        var authority=ToolWindow.Entry(serverLabel,"");
        authority.MaxLength=300;
        AutomationProperties.SetAutomationId(authority,"ManagedProtocolServer");
        body.Children.Add(authority);
        string secretLabel=L("Credential (UUID or password)","凭据（UUID 或密码）");
        body.Children.Add(ToolWindow.Label(secretLabel,12,true));
        var secret=new PasswordBox {MaxLength=256};
        AutomationProperties.SetName(secret,secretLabel);
        AutomationProperties.SetAutomationId(secret,"ManagedProtocolSecret");
        body.Children.Add(secret);

        var methodArea=new StackPanel {Visibility=Visibility.Collapsed};
        methodArea.Children.Add(ToolWindow.Label(L("Shadowsocks cipher","Shadowsocks 加密方式"),12,true));
        var method=new ComboBox {ItemsSource=ManagedProtocolRoute.ShadowsocksMethods,MinHeight=32};
        AutomationProperties.SetName(method,L("Shadowsocks cipher","Shadowsocks 加密方式"));
        methodArea.Children.Add(method);
        body.Children.Add(methodArea);
        var tlsArea=new StackPanel {Visibility=Visibility.Collapsed};
        string sniLabel=L("TLS certificate server name (optional)","TLS 证书服务器名称（可选）");
        tlsArea.Children.Add(ToolWindow.Label(sniLabel,12,true));
        var serverName=ToolWindow.Entry(sniLabel,"");
        serverName.MaxLength=253;
        tlsArea.Children.Add(serverName);
        tlsArea.Children.Add(ToolWindow.Label(saving ? L("Standard certificate validation is required. A private CA is scoped to this saved node in future connections until replaced.", "必须验证服务器证书；私有 CA 仅适用于此保存节点及其后续连接，直至替换。") : L("Standard certificate validation is required. A private CA may be explicitly trusted for this route only.",
            "必须验证服务器证书；仅可为本次连接显式信任私有 CA。"),12,muted:true));
        string? ca=null;
        var caLabel=ToolWindow.Label(L("System certificate trust","系统证书信任"),12,muted:true);
        caLabel.TextWrapping=TextWrapping.Wrap;
        var chooseCa=ToolWindow.Button(L("Choose public CA PEM…","选择 CA 公共证书 PEM…"),()=>
        {
            var picker=new OpenFileDialog
            {
                Title=L("Choose a trusted public CA certificate","选择可信 CA 公共证书"),CheckFileExists=true,Multiselect=false,
                Filter=L("PEM certificates (*.pem;*.crt)|*.pem;*.crt","PEM 证书 (*.pem;*.crt)|*.pem;*.crt")
            };
            if(picker.ShowDialog(dialog)!=true) return;
            try
            {
                string path=picker.FileName;
                if(!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not {Length:3} root ||
                    root[1]!=':' || new DriveInfo(root).DriveType!=DriveType.Fixed) throw new FormatException();
                var loaded=ManagedProtocolRoute.ReadPublicCa(path);
                string subject=new(loaded.Subject.Where(c=>!char.IsControl(c)).Take(200).ToArray());
                var answer=MessageBox.Show(dialog,saving ? L(
                    $"Trust this public CA for this saved node and its future connections until replaced? Windows system trust will not change.\n\n{subject}\nSHA-256: {loaded.Thumbprint}",
                    $"为此保存节点及其后续连接信任此 CA，直至替换？不会改变 Windows 系统信任。\n\n{subject}\nSHA-256：{loaded.Thumbprint}") : L(
                    $"Trust this public CA only for this proxy session?\n\n{subject}\nSHA-256: {loaded.Thumbprint}",
                    $"仅为本次代理连接信任此 CA？\n\n{subject}\nSHA-256：{loaded.Thumbprint}"),
                    title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No);
                if(answer!=MessageBoxResult.Yes) return;
                ca=loaded.Pem;
                caLabel.Text=subject+"\nSHA-256: "+loaded.Thumbprint;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                MessageBox.Show(dialog,L("Choose one valid PEM CA public certificate, not a private key or bundle.",
                    "请选择单个有效 PEM CA 公共证书，不支持私钥或证书集合。"),title,MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        });
        var clearCa=ToolWindow.Button(L("Use system trust","使用系统证书信任"),()=>
        {
            ca=null;
            caLabel.Text=L("System certificate trust","系统证书信任");
        });
        var caButtons=new WrapPanel();
        caButtons.Children.Add(chooseCa);
        caButtons.Children.Add(clearCa);
        tlsArea.Children.Add(caButtons);
        tlsArea.Children.Add(caLabel);
        body.Children.Add(tlsArea);

        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;
        cancel.IsDefault=true;
        buttons.Children.Add(cancel);
        ManagedProtocolRoute? result=null;
        var accept=ToolWindow.Button(saving?L("Keep protected draft","保留受保护草稿"):L("Use route","使用该线路"),()=>
        {
            if(kinds.SelectedIndex<0) return;
            var selected=Enabled[kinds.SelectedIndex];
            bool shadowsocks=selected==ManagedProtocol.Shadowsocks;
            using var password=secret.SecurePassword;
            try
            {
                result=new ManagedProtocolRoute(selected,authority.Text.Trim(),shadowsocks?null:serverName.Text.Trim(),
                    shadowsocks?method.SelectedItem as string:null,password,shadowsocks?null:ca);
            }
            catch(FormatException)
            {
                notice.Text=L("Check the server (host:port), UUID/password, selected cipher and TLS certificate name.",
                    "请检查服务器（host:port）、UUID/密码、加密方式和 TLS 证书名称。");
                return;
            }
            dialog.DialogResult=true;
        });
        accept.IsEnabled=false;
        AutomationProperties.SetAutomationId(accept,"ManagedProtocolConfirm");
        ToolWindow.Accent(accept);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);
        kinds.SelectionChanged+=(_,_)=>{
            secret.Clear();
            method.SelectedIndex=-1;
            serverName.Clear();
            ca=null;
            caLabel.Text=L("System certificate trust","系统证书信任");
            bool valid=kinds.SelectedIndex>=0;
            bool ss=valid && Enabled[kinds.SelectedIndex]==ManagedProtocol.Shadowsocks;
            methodArea.Visibility=ss?Visibility.Visible:Visibility.Collapsed;
            tlsArea.Visibility=valid && !ss?Visibility.Visible:Visibility.Collapsed;
            accept.IsEnabled=valid;
        };
        try
        {
            if(dialog.ShowDialog()==true) return result;
            result?.Dispose();
            return null;
        }
        catch {result?.Dispose();throw;}
        finally {secret.Clear();}
    }

    private static string Display(ManagedProtocol protocol)=>protocol switch
    {
        ManagedProtocol.Vless=>"VLESS / TLS",ManagedProtocol.VMess=>"VMess AEAD / TLS",
        ManagedProtocol.Shadowsocks=>"Shadowsocks AEAD",ManagedProtocol.Trojan=>"Trojan / TLS",
        ManagedProtocol.Hysteria2=>"Hysteria2 / QUIC TLS",_=>throw new ArgumentOutOfRangeException(nameof(protocol))
    };
}
