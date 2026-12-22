using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

// Source metadata edits are a separate explicit transaction. Refresh never
// removes or rewrites an existing proxy; it returns sanitized new rows for
// the existing ordinary catalog editor's distinct Save confirmation.
internal static class SavedProxySubscriptionsDialog
{
    internal static IReadOnlyList<SavedProxyProfile>? Choose(Window owner,BrowserStore store,
        Func<IReadOnlyList<SavedProxyProfile>> readNodes)
    {
        var before=store.LoadProxySubscriptionSources();
        var draft=before.Sources.ToList();
        string title=L("Saved proxy subscriptions","已保存代理订阅");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=500,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("URLs are protected by this Windows account. Refresh only when requested; add unique supported endpoints to the ordinary draft, never replace existing nodes or routes. Removing a source does not remove its imported proxies.",
            "订阅网址由当前 Windows 账户加密保护，仅在明确请求时刷新。刷新只将不重复的受支持地址加入普通目录草稿，不替换现有地址或线路。删除订阅源不会删除已导入的代理。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(hint);
        var list=ToolWindow.CompactList(160);list.DisplayMemberPath=nameof(ProxySubscriptionSource.Name);list.Margin=new Thickness(0,8,0,4);
        AutomationProperties.SetAutomationId(list,"SavedSubscriptionList");
        body.Children.Add(list);
        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var actions=new WrapPanel();
        body.Children.Add(actions);
        IReadOnlyList<SavedProxyProfile>? result=null;
        var add=ToolWindow.Button(L("Add source…","添加订阅源…"),()=>{});
        var edit=ToolWindow.CompactAction("✎",L("Replace source…","更改订阅源…"),()=>{});
        var remove=ToolWindow.CompactAction("−",L("Remove source","移除订阅源"),()=>{});
        var refresh=ToolWindow.CompactAction("↻",L("Refresh selected source…","刷新所选订阅源…"),()=>{});
        AutomationProperties.SetAutomationId(add,"SavedSubscriptionAdd");
        AutomationProperties.SetAutomationId(edit,"SavedSubscriptionEdit");
        AutomationProperties.SetAutomationId(remove,"SavedSubscriptionRemove");
        AutomationProperties.SetAutomationId(refresh,"SavedSubscriptionRefresh");
        actions.Children.Add(add);actions.Children.Add(edit);actions.Children.Add(remove);actions.Children.Add(refresh);

        var buttons=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.IsDefault=true;
        var save=ToolWindow.Button(L("Save sources","保存订阅源"),()=>{
            try
            {
                if(!before.Sources.SequenceEqual(draft)) store.SaveProxySubscriptionSources(before,draft);
                dialog.DialogResult=true;
            }
            catch(Exception error) when(error is FormatException or InvalidOperationException or SqliteException)
            {
                notice.Text=L("Could not save the sources. They may have changed; close and reopen the editor.",
                    "无法保存订阅源，可能已发生变化。请关闭并重新打开编辑器。");
            }
        });
        AutomationProperties.SetAutomationId(cancel,"SavedSubscriptionCancel");
        AutomationProperties.SetAutomationId(save,"SavedSubscriptionSave");
        ToolWindow.Accent(save);
        buttons.Children.Add(cancel);buttons.Children.Add(save);body.Children.Add(buttons);

        void RefreshButtons()
        {
            bool selected=list.SelectedItem is ProxySubscriptionSource;
            add.IsEnabled=draft.Count<ProxySubscriptionSources.MaxSources;
            edit.IsEnabled=remove.IsEnabled=selected;
            bool changed=!before.Sources.SequenceEqual(draft);
            refresh.IsEnabled=selected&&!changed;
            save.IsEnabled=changed;
            if(changed) notice.Text=L("Save edited sources before refreshing.","请先保存修改后的订阅源再刷新。");
            else notice.Text="";
        }
        void Populate(Guid? id=null)
        {
            list.ItemsSource=draft.ToArray();
            list.SelectedItem=id is {} chosen?draft.SingleOrDefault(source=>source.Id==chosen):null;
            RefreshButtons();
        }
        list.SelectionChanged+=(_,_)=>RefreshButtons();
        add.Click+=(_,_)=>{
            if(draft.Count>=ProxySubscriptionSources.MaxSources) return;
            if(EditSource(dialog,draft,null) is not {} made) return;
            draft.Add(made);
            Populate(made.Id);
        };
        edit.Click+=(_,_)=>{
            if(list.SelectedItem is not ProxySubscriptionSource previous ||
                EditSource(dialog,draft,previous) is not {} made) return;
            int index=draft.IndexOf(previous);
            if(index<0) return;
            draft[index]=made;
            Populate(made.Id);
        };
        remove.Click+=(_,_)=>{
            if(list.SelectedItem is not ProxySubscriptionSource selected) return;
            if(MessageBox.Show(dialog,L("Remove this saved source? Existing imported proxies are unchanged.",
                "移除此订阅源？现有已导入代理保持不变。"),title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            draft.Remove(selected);
            Populate();
        };
        refresh.Click+=(_,_)=>{
            if(list.SelectedItem is not ProxySubscriptionSource selected || !before.Sources.SequenceEqual(draft)) return;
            var nodes=readNodes().ToArray();
            bool Current()
            {
                var live=store.LoadProxySubscriptionSources();
                return live.Revision==before.Revision && live.Sources.Contains(selected) && nodes.SequenceEqual(readNodes());
            }
            try
            {
                if(!Current()) throw new BrowserStateConflictException();
                var rows=RemoteProxySubscriptionDialog.ChooseSaved(dialog,nodes,selected,Current);
                if(rows is null) return;
                if(!Current()) throw new BrowserStateConflictException();
                result=rows;
                dialog.DialogResult=true;
            }
            catch(Exception error) when(error is FormatException or InvalidOperationException or SqliteException or System.IO.IOException)
            {
                notice.Text=L("The sources or proxy catalog changed. Reopen this editor before refreshing.",
                    "订阅源或代理目录已变化，请重新打开编辑器后刷新。");
            }
        };
        Populate();
        return dialog.ShowDialog()==true?result:null;
    }

    private static ProxySubscriptionSource? EditSource(Window owner,IReadOnlyList<ProxySubscriptionSource> existing,
        ProxySubscriptionSource? previous)
    {
        string title=previous is null?L("Add protected subscription source","添加受保护订阅源"):L("Replace subscription URL","替换订阅网址");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=460,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("Use a visible label and a public HTTPS subscription URL. The URL will be encrypted on this Windows account. Editing requires entering the URL again; it is never revealed here or fetched by Save.",
            "输入可见名称和公网 HTTPS 订阅网址。网址由当前 Windows 账户加密。修改时需要重新输入网址，不会显示原网址，也不会在保存时获取。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(hint);
        string label=L("Name","名称");
        var name=ToolWindow.Entry(label,previous?.Name??"");
        name.MaxLength=60;
        AutomationProperties.SetAutomationId(name,"SubscriptionSourceName");
        body.Children.Add(ToolWindow.FormField(label,name));
        string address=L("Subscription URL (hidden)","订阅网址（隐藏）");
        var url=new PasswordBox {MaxLength=2048,MinHeight=32};
        AutomationProperties.SetName(url,address);
        AutomationProperties.SetAutomationId(url,"SubscriptionSourceUrl");
        body.Children.Add(ToolWindow.Label(address,12,true));
        body.Children.Add(url);
        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var actions=new WrapPanel {Margin=new Thickness(0,10,0,0)};
        ProxySubscriptionSource? result=null;
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.IsDefault=true;
        AutomationProperties.SetAutomationId(cancel,"SubscriptionSourceCancel");
        var save=ToolWindow.Button(L("Add to sources draft","添加到订阅源草稿"),()=>{
            string input=url.Password;
            try
            {
                string normalized=ProxySubscriptionSources.NormalizeName(name.Text);
                if(existing.Any(source=>source.Id!=previous?.Id && source.Name.Equals(normalized,StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException();
                RemoteProxySubscription.RequireSupportedUrl(input);
                Guid id=previous?.Id??Guid.NewGuid();
                var encrypted=VaultDpapi.ProtectSubscriptionUrl(input,id);
                result=new(id,normalized,encrypted);
                ProxySubscriptionSources.Validate(existing.Where(source=>source.Id!=id).Append(result).ToArray());
                dialog.DialogResult=true;
            }
            catch(Exception error) when(error is FormatException or CryptographicException or ArgumentException)
            {
                result=null;
                notice.Text=L("Enter a unique visible name and valid public HTTPS URL (port 443). Nothing was saved.",
                    "请输入唯一名称及有效的公网 HTTPS 网址（443 端口），未保存任何内容。");
            }
            finally {input="";url.Clear();}
        });
        AutomationProperties.SetAutomationId(save,"SubscriptionSourceDraft");
        ToolWindow.Accent(save);
        actions.Children.Add(cancel);actions.Children.Add(save);body.Children.Add(actions);
        try {return dialog.ShowDialog()==true?result:null;}
        finally {url.Clear();}
    }
}
