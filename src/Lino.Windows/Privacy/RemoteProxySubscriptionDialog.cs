using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core.Privacy;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class RemoteProxySubscriptionDialog
{
    internal static IReadOnlyList<SavedProxyProfile>? Choose(Window owner,IReadOnlyList<SavedProxyProfile> existing) =>
        ChooseCore(owner,existing,null,null);

    internal static IReadOnlyList<SavedProxyProfile>? ChooseSaved(Window owner,IReadOnlyList<SavedProxyProfile> existing,
        ProxySubscriptionSource source,Func<bool> isCurrent) => ChooseCore(owner,existing,source,isCurrent);

    private static IReadOnlyList<SavedProxyProfile>? ChooseCore(Window owner,IReadOnlyList<SavedProxyProfile> existing,
        ProxySubscriptionSource? source,Func<bool>? isCurrent)
    {
        string title=source is null?L("Fetch HTTPS subscription","读取 HTTPS 订阅"):
            L("Refresh saved subscription","刷新已保存订阅");
        var dialog=new Window
        {
            Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=500,SizeToContent=SizeToContent.Height,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        var note=ToolWindow.Label(L(
            "This one-time fetch uses a direct HTTPS connection from this computer, not the Space or system proxy. The provider can see your direct IP. Only public IPv4 HTTPS on port 443 is supported; redirects are refused. Never fetched automatically.",
            "此次读取使用本机直连 HTTPS，不通过空间或系统代理。订阅方可能看到你的直连 IP。仅支持公网 IPv4 HTTPS 443 端口，不跟随重定向。不会自动读取。")+
            (source is null?L(" The URL is not saved."," 网址不保存。"):""),12,muted:true);
        note.TextWrapping=TextWrapping.Wrap;
        note.Margin=new Thickness(0,4,0,8);
        body.Children.Add(note);
        string urlLabel=L("Subscription URL (may contain a token; hidden)","订阅网址（可能含有令牌，隐藏输入）");
        var url=new PasswordBox {MaxLength=2048,MinHeight=32};
        AutomationProperties.SetName(url,urlLabel);
        AutomationProperties.SetAutomationId(url,"RemoteSubscriptionUrl");
        if(source is null)
        {
            body.Children.Add(ToolWindow.Label(urlLabel,12,true));
            body.Children.Add(url);
        }
        else
        {
            body.Children.Add(ToolWindow.Label(source.Name,15,true));
            body.Children.Add(ToolWindow.Label(L("Stored URL stays protected until you click Fetch. This refresh only adds new unique supported endpoints, never changes or removes existing ones.",
                "已保存的网址保持加密，直至明确点击读取。刷新仅添加不重复的受支持地址，不更改或删除现有地址。"),12,muted:true));
        }
        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var preview=ToolWindow.Label("",12,muted:true);
        var scroll=ToolWindow.Scroller(preview);
        scroll.MaxHeight=150;
        scroll.Visibility=Visibility.Collapsed;
        body.Children.Add(scroll);

        IReadOnlyList<SavedProxyProfile> candidate=[];
        IReadOnlyList<SavedProxyProfile>? result=null;
        CancellationTokenSource? pending=null;
        bool closed=false;
        var controls=new WrapPanel {Margin=new Thickness(0,10,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;
        cancel.IsDefault=true;
        controls.Children.Add(cancel);
        var accept=ToolWindow.Button(L("Add to draft","添加到草稿"),()=>{});
        accept.Click+=(_,_)=>{
            if(pending is not null || candidate.Count==0) return;
            if(source is not null)
            {
                try { if(isCurrent?.Invoke()!=true) {ResetPreview();return;} }
                catch(Exception error) when(error is InvalidOperationException or FormatException or Microsoft.Data.Sqlite.SqliteException or System.IO.IOException)
                {ResetPreview();return;}
            }
            result=candidate.ToArray();
            dialog.DialogResult=true;
        };
        accept.IsEnabled=false;
        AutomationProperties.SetAutomationId(accept,"RemoteSubscriptionConfirm");
        ToolWindow.Accent(accept);
        var fetch=ToolWindow.Button(L("Fetch via direct HTTPS","通过直连 HTTPS 读取"),()=>{});
        AutomationProperties.SetAutomationId(fetch,"RemoteSubscriptionFetch");
        fetch.IsEnabled=source is not null;
        controls.Children.Add(fetch);
        controls.Children.Add(accept);
        body.Children.Add(controls);

        bool clearing=false;
        void ResetPreview()
        {
            candidate=[];
            notice.Text="";
            preview.Text="";
            scroll.Visibility=Visibility.Collapsed;
            accept.IsEnabled=false;
        }
        url.PasswordChanged+=(_,_)=>{
            if(clearing) return;
            ResetPreview();
            using var secure=url.SecurePassword;
            fetch.IsEnabled=pending is null && secure.Length>0;
        };
        fetch.Click+=async (_,_)=>{
            if(closed || pending is not null) return;
            ResetPreview();
            var attempt=new CancellationTokenSource();
            pending=attempt;
            string input=source is null?url.Password:"";
            clearing=true;
            url.Clear();
            clearing=false;
            url.IsEnabled=false;
            fetch.IsEnabled=false;
            notice.Text=L("Fetching one bounded snapshot…","正在读取一次订阅快照…");
            try
            {
                if(source is not null)
                {
                    if(isCurrent?.Invoke()!=true) throw new InvalidOperationException();
                    input=VaultDpapi.OpenSubscriptionUrl(source.ProtectedUrl,source.Id);
                }
                var imported=await RemoteProxySubscription.PreviewAsync(input,existing.ToArray(),attempt.Token);
                if(closed || attempt.IsCancellationRequested) return;
                if(source is not null && isCurrent?.Invoke()!=true) throw new InvalidOperationException();
                candidate=imported.Profiles;
                notice.Text=L(
                    $"New: {candidate.Count}. Duplicate: {imported.Duplicates}. Unsupported or credentials omitted: {imported.Unsupported}. Save the catalog separately to keep these.",
                    $"新增 {candidate.Count} 项，重复 {imported.Duplicates} 项，跳过不支持或含凭据的条目 {imported.Unsupported} 项。需要另行保存代理目录。");
                preview.Text=string.Join(Environment.NewLine,candidate.Select(item=>$"{item.Name} — {item.Endpoint}"));
                scroll.Visibility=candidate.Count>0?Visibility.Visible:Visibility.Collapsed;
                accept.IsEnabled=candidate.Count>0;
            }
            catch(OperationCanceledException) when(attempt.IsCancellationRequested) {}
            catch(Exception error) when(error is FormatException or HttpRequestException or InvalidOperationException or ArgumentException or OperationCanceledException or System.Security.Cryptography.CryptographicException or Microsoft.Data.Sqlite.SqliteException or System.IO.IOException)
            {
                if(!closed) notice.Text=L("Could not read a supported public HTTPS subscription within its limits. Check the address and try again. Nothing was saved.",
                    "无法在限制内读取有效的公网 HTTPS 订阅。请检查地址后重试，未保存任何内容。");
            }
            finally
            {
                // No exception text, raw subscription text or URL is displayed/logged.
                input="";
                pending=null;
                attempt.Dispose();
                if(!closed){url.IsEnabled=true;fetch.IsEnabled=source is not null;}
            }
        };
        dialog.Closed+=(_,_)=>{
            closed=true;
            pending?.Cancel();
            clearing=true;
            url.Clear();
        };
        return dialog.ShowDialog()==true?result:null;
    }
}
