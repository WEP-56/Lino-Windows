using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class AdvancedProxyImportDialog
{
    internal sealed record Draft(IReadOnlyList<SavedManagedProxyNode> Nodes,int Unsupported,int Duplicate,int Full);
    private sealed record SourceChoice(ProxySubscriptionSource? Source,string Label);
    internal static Draft Protect(AdvancedProxyImportBatch batch,IReadOnlyList<SavedManagedProxyNode> existing)
    {
        var accepted=new List<SavedManagedProxyNode>();int unsupported=batch.Unsupported,duplicate=0,full=0;
        var names=existing.Select(node=>node.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var link in batch.Links)
        {
            try
            {
                if(!Enum.TryParse<ManagedProtocol>(link.Protocol,false,out var kind)||!ManagedProtocolDialog.Enabled.Contains(kind)) {unsupported++;continue;}
                using var credential=link.CopyCredential();
                using var route=new ManagedProtocolRoute(kind,link.Endpoint["https://".Length..],link.TlsServerName,link.Cipher,credential);
                string label;int n=1;do {label=route.Label+" "+n++;}while(names.Contains(label));
                var node=route.ProtectForReuse(label,Guid.NewGuid());
                // A snapshot cannot silently rotate credentials of an existing
                // endpoint/config. Treat the same route metadata as duplicate.
                if(existing.Concat(accepted).Any(old=>old.Protocol==node.Protocol && old.Endpoint==node.Endpoint &&
                    old.TlsServerName==node.TlsServerName && old.Cipher==node.Cipher)) {duplicate++;continue;}
                if(existing.Count+accepted.Count>=SavedManagedProxyNodes.MaxNodes){full++;continue;}
                names.Add(label);accepted.Add(node);
            }
            catch(Exception error) when(error is ArgumentException or FormatException or CryptographicException or InvalidOperationException)
            {unsupported++;}
        }
        SavedManagedProxyNodes.Validate(existing.Concat(accepted).ToArray());
        return new(accepted.AsReadOnly(),unsupported,duplicate,full);
    }

    internal static IReadOnlyList<SavedManagedProxyNode>? Choose(Window owner,BrowserStore store,IReadOnlyList<SavedManagedProxyNode> existing,bool remote)
    {
        var sources=remote?store.LoadProxySubscriptionSources():null;
        string title=remote?L("Fetch advanced subscription","获取高级代理订阅"):L("Import advanced proxy list","导入高级代理列表");
        var dialog=new Window{Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=520,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
        ToolWindowAppearance.Apply(dialog);var body=new StackPanel();dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        var explanation=ToolWindow.Label(remote?L("Explicit direct public IPv4 HTTPS fetch; the provider sees your direct IP. No redirects. Only supported basic TLS/AEAD nodes; embedded labels, plugins and insecure options are omitted. Credentials are protected for this Windows account; Save nodes separately. No route is started or replaced.",
            "明确通过公网 IPv4 直接 HTTPS 获取，提供方可看到您的直连 IP，不跟随重定向。仅支持基础 TLS/AEAD 节点，省略原标签、插件与不安全选项。凭据由当前 Windows 账户保护，需另行保存节点，不启动或替换线路。"):
            L("Choose one UTF-8 or Base64 text file with supported basic TLS/AEAD links. Credentials are protected, provider labels omitted. Save nodes separately; no route is started.",
            "选择包含基础 TLS/AEAD 链接的 UTF-8 或 Base64 文本文件。凭据受保护，省略原标签。需另行保存节点，不启动线路。"),12,muted:true);
        explanation.TextWrapping=TextWrapping.Wrap;body.Children.Add(explanation);
        var url=new PasswordBox{MaxLength=2048,MinHeight=32};AutomationProperties.SetAutomationId(url,"AdvancedImportUrl");
        var choices=new ComboBox{DisplayMemberPath=nameof(SourceChoice.Label),MinHeight=32};AutomationProperties.SetAutomationId(choices,"AdvancedImportSource");
        if(remote)
        {
            choices.ItemsSource=new[]{new SourceChoice(null,L("One-time URL (not saved)","单次地址（不保存）"))}.Concat(sources!.Sources.Select(source=>new SourceChoice(source,source.Name))).ToArray();
            choices.SelectedIndex=0;body.Children.Add(choices);body.Children.Add(url);
        }
        var notice=ToolWindow.Label("",12);notice.TextWrapping=TextWrapping.Wrap;body.Children.Add(notice);
        var preview=ToolWindow.Label("",12,muted:true);var scroll=ToolWindow.Scroller(preview);scroll.MaxHeight=180;scroll.Visibility=Visibility.Collapsed;body.Children.Add(scroll);
        var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);cancel.IsCancel=true;cancel.IsDefault=true;
        var fetch=ToolWindow.Button(remote?L("Fetch via direct HTTPS","通过直连 HTTPS 获取"):L("Choose local text file…","选择本地文本文件…"),()=>{});
        var confirm=ToolWindow.Button(L("Add to draft","添加到草稿"),()=>{});confirm.IsEnabled=false;ToolWindow.Accent(confirm);
        AutomationProperties.SetAutomationId(fetch,"AdvancedImportFetch");AutomationProperties.SetAutomationId(confirm,"AdvancedImportConfirm");
        buttons.Children.Add(cancel);buttons.Children.Add(fetch);buttons.Children.Add(confirm);body.Children.Add(buttons);
        Draft? candidate=null;IReadOnlyList<SavedManagedProxyNode>? result=null;CancellationTokenSource? pending=null;bool closed=false,clearing=false;
        bool Current(ProxySubscriptionSource? source)
        {
            if(source is null)return true;
            var now=store.LoadProxySubscriptionSources();return now.Revision==sources?.Revision && now.Sources.Contains(source);
        }
        void Reset()
        {
            candidate=null;preview.Text="";notice.Text="";scroll.Visibility=Visibility.Collapsed;confirm.IsEnabled=false;
        }
        void Controls()
        {
            bool useSaved=choices.SelectedItem is SourceChoice{Source:not null};
            url.Visibility=useSaved?Visibility.Collapsed:Visibility.Visible;
            if(!remote){fetch.IsEnabled=pending is null;return;}
            using var secure=url.SecurePassword;fetch.IsEnabled=pending is null&&(useSaved||secure.Length>0);
            choices.IsEnabled=pending is null;url.IsEnabled=pending is null;
        }
        choices.SelectionChanged+=(_,_)=>{if(!clearing){Reset();clearing=true;url.Clear();clearing=false;Controls();}};
        url.PasswordChanged+=(_,_)=>{if(!clearing){Reset();Controls();}};
        confirm.Click+=(_,_)=>{
            if(pending is not null||candidate is not {Nodes.Count:>0})return;
            try {if(remote&&!Current((choices.SelectedItem as SourceChoice)?.Source)){Reset();return;}}
            catch(Exception error) when(error is IOException or FormatException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException){Reset();return;}
            result=candidate.Nodes.ToArray();dialog.DialogResult=true;
        };
        fetch.Click+=async (_,_)=>{
            if(closed||pending is not null)return;Reset();var attempt=new CancellationTokenSource();pending=attempt;
            string input="";var source=(choices.SelectedItem as SourceChoice)?.Source;
            try
            {
                if(remote)
                {
                    if(!Current(source))throw new InvalidOperationException();
                    input=source is null?url.Password:VaultDpapi.OpenSubscriptionUrl(source.ProtectedUrl,source.Id);
                    clearing=true;url.Clear();clearing=false;Controls();
                    notice.Text=L("Fetching one bounded snapshot…","正在获取一份有界快照…");
                    using var batch=await RemoteProxySubscription.PreviewAdvancedAsync(input,attempt.Token);
                    if(closed||attempt.IsCancellationRequested||!Current(source))return;
                    candidate=Protect(batch,existing);
                }
                else
                {
                    Controls();var picker=new OpenFileDialog{Filter=L("Text files (*.txt)|*.txt","文本文件 (*.txt)|*.txt"),CheckFileExists=true,Multiselect=false};
                    if(picker.ShowDialog(dialog)!=true)return;
                    string path=picker.FileName;if(!Path.IsPathFullyQualified(path)||Path.GetPathRoot(path) is not {Length:3} drive||new DriveInfo(drive).DriveType!=DriveType.Fixed)throw new FormatException();
                    using var file=File.OpenRead(path);using var batch=AdvancedProxySubscriptionContent.Preview(SavedProxySubscriptionContent.ReadText(file));
                    candidate=Protect(batch,existing);
                }
                notice.Text=L($"New protected: {candidate.Nodes.Count}; duplicate: {candidate.Duplicate}; unsupported: {candidate.Unsupported}; capacity: {candidate.Full}. Save nodes separately.",
                    $"新增受保护节点 {candidate.Nodes.Count}；重复 {candidate.Duplicate}；不支持 {candidate.Unsupported}；超容量 {candidate.Full}。需另行保存节点。");
                preview.Text=string.Join(Environment.NewLine,candidate.Nodes.Select(node=>$"{node.Name} · {node.Protocol} · {node.Endpoint["https://".Length..]}"));
                scroll.Visibility=candidate.Nodes.Count>0?Visibility.Visible:Visibility.Collapsed;confirm.IsEnabled=candidate.Nodes.Count>0;
            }
            catch(OperationCanceledException) when(attempt.IsCancellationRequested){}
            catch(Exception error) when(error is IOException or FormatException or ArgumentException or InvalidOperationException or System.Net.Http.HttpRequestException or CryptographicException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
            {if(!closed)notice.Text=L("Could not read a supported list. Nothing saved.","无法读取支持的列表，未保存任何内容。");}
            finally {input="";pending=null;attempt.Dispose();if(!closed)Controls();}
        };
        dialog.Closed+=(_,_)=>{closed=true;pending?.Cancel();clearing=true;url.Clear();};Controls();
        return dialog.ShowDialog()==true?result:null;
    }
}
