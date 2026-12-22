using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class SavedHttpAdvancedChainsDialog
{
    private sealed record Row(SavedHttpAdvancedChain Chain,string Label);
    internal static void Manage(Window owner,BrowserStore store)
    {
        var before=store.LoadHttpAdvancedChains();var draft=before.Chains.ToList();
        var ordinary=store.LoadSettings().SavedProxies.Where(node=>node.Endpoint.StartsWith("http://",StringComparison.Ordinal)).ToArray();
        var nodes=store.LoadManagedProxyNodes().Nodes.Where(node=>node.Protocol=="Vless").ToArray();
        string title=L("Saved HTTP/VLESS pairs","已保存 HTTP/VLESS 双跳链");var dialog=new Window{Owner=owner,Title=title,Width=520,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
        ToolWindowAppearance.Apply(dialog);var body=new StackPanel();dialog.Content=ToolWindow.DialogContent(body);body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("An ordinary unauthenticated HTTP entry forwards to a saved protected VLESS TLS exit. Save the named pair first, then explicitly reserve it for an eligible Space. No automatic route switching; removing or changing a frozen pair requires recovery.",
            "普通无认证 HTTP 入口转发至已保存的 VLESS TLS 出口。先保存具名双跳链，再明确为合适空间预留。不自动切换线路，删除或修改冻结双跳链需要恢复。"),12,muted:true);hint.TextWrapping=TextWrapping.Wrap;body.Children.Add(hint);
        var list=ToolWindow.CompactList(150);list.DisplayMemberPath=nameof(Row.Label);AutomationProperties.SetAutomationId(list,"MixedChainList");body.Children.Add(list);
        var name=ToolWindow.Entry(L("Pair name","双跳链名称"),"");name.MaxLength=60;AutomationProperties.SetAutomationId(name,"MixedChainName");body.Children.Add(name);
        body.Children.Add(ToolWindow.Label(L("First: HTTP entry","第一跳：HTTP 入口"),12,true));
        var first=new ComboBox{ItemsSource=ordinary,DisplayMemberPath=nameof(SavedProxyProfile.Name),MinHeight=32};AutomationProperties.SetAutomationId(first,"MixedChainEntry");body.Children.Add(first);
        body.Children.Add(ToolWindow.Label(L("Last: protected VLESS exit","最后一跳：受保护 VLESS 出口"),12,true));
        var second=new ComboBox{ItemsSource=nodes,DisplayMemberPath=nameof(SavedManagedProxyNode.Name),MinHeight=32};AutomationProperties.SetAutomationId(second,"MixedChainExit");body.Children.Add(second);
        var notice=ToolWindow.Label("",12,muted:true);notice.TextWrapping=TextWrapping.Wrap;body.Children.Add(notice);
        var actions=new WrapPanel();var add=ToolWindow.Button(L("Add named pair","添加具名双跳链"),()=>{});var remove=ToolWindow.CompactAction("−",L("Remove selected pair","删除所选双跳链"),()=>{});
        AutomationProperties.SetAutomationId(add,"MixedChainAdd");AutomationProperties.SetAutomationId(remove,"MixedChainRemove");actions.Children.Add(add);actions.Children.Add(remove);body.Children.Add(actions);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);cancel.IsCancel=true;cancel.IsDefault=true;
        var save=ToolWindow.Button(L("Save pairs","保存双跳链"),()=>{
            try {store.SaveHttpAdvancedChains(before,draft);dialog.DialogResult=true;}
            catch(Exception error) when(error is FormatException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or System.IO.IOException)
            {notice.Text=L("The pair catalog or nodes changed. Reopen to review.","双跳链目录或节点已变化，请重新打开核对。");}
        });AutomationProperties.SetAutomationId(cancel,"MixedChainCancel");AutomationProperties.SetAutomationId(save,"MixedChainSave");buttons.Children.Add(cancel);buttons.Children.Add(save);body.Children.Add(buttons);
        void Populate()
        {
            list.ItemsSource=draft.Select(chain=>new Row(chain,SavedHttpAdvancedChains.TryResolve(chain,ordinary,nodes,out var a,out var b)?$"{chain.Name} · {a.Name} → {b.Name}":chain.Name+" (unavailable)")).ToArray();
            save.IsEnabled=!before.Chains.SequenceEqual(draft);remove.IsEnabled=false;
        }
        list.SelectionChanged+=(_,_)=>remove.IsEnabled=list.SelectedItem is Row;
        add.Click+=(_,_)=>{
            try
            {
                if(first.SelectedItem is not SavedProxyProfile a || second.SelectedItem is not SavedManagedProxyNode b)throw new FormatException();
                var chain=new SavedHttpAdvancedChain(Guid.NewGuid(),ProxySubscriptionSources.NormalizeName(name.Text),a.Id,b.Id);
                if(!SavedHttpAdvancedChains.TryResolve(chain,ordinary,nodes,out _,out _))throw new FormatException();
                SavedHttpAdvancedChains.Validate(draft.Append(chain).ToArray());draft.Add(chain);Populate();
            }
            catch(FormatException){notice.Text=L("Choose two distinct supported nodes and a unique pair name.","请选择两个不同的受支持节点及唯一链名称。");}
        };
        remove.Click+=(_,_)=>{if(list.SelectedItem is Row row && MessageBox.Show(dialog,L("Remove this named pair? A frozen reservation will remain held.","移除此具名双跳链？冻结的预留仍将保持暂停。"),title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){draft.Remove(row.Chain);Populate();}};
        Populate();dialog.ShowDialog();
    }
}
