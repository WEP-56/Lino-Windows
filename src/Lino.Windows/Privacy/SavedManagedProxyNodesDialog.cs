using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Data.Sqlite;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class SavedManagedProxyNodesDialog
{
    private sealed record Row(SavedManagedProxyNode Node,string Label);
    private static Row Present(SavedManagedProxyNode node)=>new(node,$"{node.Name} — {node.Protocol} · {node.Endpoint["https://".Length..]}");

    internal static readonly bool AdvancedImportEnabled=true;
    internal static void Manage(Window owner,BrowserStore store,bool fixtureAllowImport=false)
    {
        var before=store.LoadManagedProxyNodes();
        var draft=before.Nodes.ToList();
        string title=L("Saved advanced proxy nodes","已保存高级代理节点");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=520,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("Credentials and optional private CA are encrypted for this Windows account. Use these nodes through an explicitly selected Managed Temporary Space or frozen ordinary Space reservation. Replacing a node never rebinds an active connection; existing ordinary reservations require explicit recovery.",
            "凭据和可选私有 CA 由当前 Windows 账户加密。用于明确选择的托管临时空间或冻结的普通空间预留。替换节点不会改绑任何现有连接；既有普通预留须明确恢复。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(hint);
        var list=ToolWindow.CompactList(180);list.DisplayMemberPath=nameof(Row.Label);list.Margin=new Thickness(0,8,0,4);
        AutomationProperties.SetAutomationId(list,"SavedManagedNodeList");
        body.Children.Add(list);
        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var actions=new WrapPanel();
        var add=ToolWindow.Button(L("Add protected node…","添加受保护节点…"),()=>{});
        var edit=ToolWindow.CompactAction("✎",L("Replace node…","替换节点…"),()=>{});
        var remove=ToolWindow.CompactAction("−",L("Remove node","移除节点"),()=>{});
        AutomationProperties.SetAutomationId(add,"SavedManagedNodeAdd");
        AutomationProperties.SetAutomationId(edit,"SavedManagedNodeEdit");
        AutomationProperties.SetAutomationId(remove,"SavedManagedNodeRemove");
        actions.Children.Add(add);actions.Children.Add(edit);actions.Children.Add(remove);
        body.Children.Add(actions);
        var buttons=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.IsDefault=true;
        var save=ToolWindow.Button(L("Save nodes","保存节点"),()=>{
            try
            {
                if(!before.Nodes.SequenceEqual(draft)) store.SaveManagedProxyNodes(before,draft);
                dialog.DialogResult=true;
            }
            catch(Exception error) when(error is FormatException or InvalidOperationException or SqliteException)
            {
                notice.Text=L("Could not save protected nodes. Close and reopen this editor to check the current catalog.",
                    "无法保存受保护节点。请关闭并重新打开编辑器，检查当前目录。");
            }
        });
        AutomationProperties.SetAutomationId(save,"SavedManagedNodeSave");
        AutomationProperties.SetAutomationId(cancel,"SavedManagedNodeCancel");
        ToolWindow.Accent(save);
        buttons.Children.Add(cancel);buttons.Children.Add(save);body.Children.Add(buttons);
        void Refresh()
        {
            bool selected=list.SelectedItem is Row;
            add.IsEnabled=draft.Count<SavedManagedProxyNodes.MaxNodes;
            edit.IsEnabled=remove.IsEnabled=selected;
            save.IsEnabled=!before.Nodes.SequenceEqual(draft);
        }
        void Populate(Guid? id=null)
        {
            var rows=draft.Select(Present).ToArray();
            list.ItemsSource=rows;
            list.SelectedItem=id is {} key?rows.SingleOrDefault(row=>row.Node.Id==key):null;
            Refresh();
        }
        if(AdvancedImportEnabled || fixtureAllowImport)
        {
            foreach(bool remote in new[]{false,true})
            {
                var import=ToolWindow.Button(remote?L("Fetch advanced subscription…","获取高级订阅…"):L("Import advanced list…","导入高级列表…"),()=>{
                    if(draft.Count>=SavedManagedProxyNodes.MaxNodes)return;
                    try
                    {
                        if(AdvancedProxyImportDialog.Choose(dialog,store,draft.ToArray(),remote) is {Count:>0} nodes)
                        {draft.AddRange(nodes);Populate(nodes[0].Id);}
                    }
                    catch(Exception error) when(error is FormatException or InvalidOperationException or SqliteException or System.IO.IOException or System.Text.Json.JsonException)
                    {notice.Text=L("Could not import protected nodes. Nothing saved.","无法导入受保护节点，未保存任何内容。");}
                });
                AutomationProperties.SetAutomationId(import,remote?"SavedAdvancedImportRemote":"SavedAdvancedImportLocal");actions.Children.Add(import);
            }
        }
        list.SelectionChanged+=(_,_)=>Refresh();
        add.Click+=(_,_)=>{
            if(draft.Count>=SavedManagedProxyNodes.MaxNodes) return;
            if(EditNode(dialog,draft,null) is not {} node) return;
            draft.Add(node);Populate(node.Id);
        };
        edit.Click+=(_,_)=>{
            if(list.SelectedItem is not Row row || EditNode(dialog,draft,row.Node) is not {} node) return;
            int index=draft.IndexOf(row.Node);
            if(index<0) return;
            draft[index]=node;Populate(node.Id);
        };
        remove.Click+=(_,_)=>{
            if(list.SelectedItem is not Row row) return;
            if(MessageBox.Show(dialog,L("Remove this saved node from future selections? Existing windows are not switched.",
                "从以后可选择的列表中移除此节点？现有窗口不会切换线路。"),title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            draft.Remove(row.Node);Populate();
        };
        Populate();
        dialog.ShowDialog();
    }

    internal static ManagedProtocolRoute? ChooseForLaunch(Window owner,IReadOnlyList<SavedManagedProxyNode> catalog)
    {
        SavedManagedProxyNodes.Validate(catalog);
        var choices=catalog.Where(node=>Enum.TryParse<ManagedProtocol>(node.Protocol,out var protocol) &&
            ManagedProtocolDialog.Enabled.Contains(protocol)).Select(Present).ToArray();
        if(choices.Length==0) return null;
        string title=L("Choose saved advanced node","选择已保存高级节点");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=500,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        body.Children.Add(ToolWindow.Label(L("Only the explicitly selected node is opened for this temporary window.",
            "仅为本次临时窗口解密明确选中的节点。"),12,muted:true));
        var list=ToolWindow.CompactList(180);list.ItemsSource=choices;list.DisplayMemberPath=nameof(Row.Label);list.Margin=new Thickness(0,8,0,4);
        AutomationProperties.SetAutomationId(list,"SavedManagedLaunchList");
        body.Children.Add(list);
        var notice=ToolWindow.Label("",12);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var buttons=new WrapPanel();
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.IsDefault=true;
        buttons.Children.Add(cancel);
        ManagedProtocolRoute? route=null;
        var use=ToolWindow.Button(L("Use selected node","使用所选节点"),()=>{
            if(list.SelectedItem is not Row row) return;
            try {route=ManagedProtocolRoute.OpenSaved(row.Node);}
            catch(Exception error) when(error is CryptographicException or FormatException or ArgumentException or InvalidOperationException)
            {
                notice.Text=L("Could not open this protected node. Check or replace it in proxy settings.",
                    "无法解密此受保护节点，请在代理设置中检查或替换。");
                return;
            }
            dialog.DialogResult=true;
        });
        AutomationProperties.SetAutomationId(use,"SavedManagedLaunchConfirm");
        use.IsEnabled=false;ToolWindow.Accent(use);
        list.SelectionChanged+=(_,_)=>use.IsEnabled=list.SelectedItem is Row;
        buttons.Children.Add(use);body.Children.Add(buttons);
        try
        {
            if(dialog.ShowDialog()==true) return route;
            route?.Dispose();
            return null;
        }
        catch {route?.Dispose();throw;}
    }

    private static SavedManagedProxyNode? EditNode(Window owner,IReadOnlyList<SavedManagedProxyNode> existing,
        SavedManagedProxyNode? prior)
    {
        string title=prior is null?L("Name protected node","受保护节点名称"):L("Replace protected node","替换受保护节点");
        var dialog=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=450,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("The name is visible. Enter the endpoint and its credentials on the next screen; replacing a node requires entering them again.",
            "名称可见。下一页输入代理地址和凭据，替换节点需重新输入。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;body.Children.Add(hint);
        var name=ToolWindow.Entry(L("Name","名称"),prior?.Name??"");
        name.MaxLength=60;
        AutomationProperties.SetAutomationId(name,"ManagedNodeName");
        body.Children.Add(name);
        var notice=ToolWindow.Label("",12);body.Children.Add(notice);
        var actions=new WrapPanel();
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.IsDefault=true;
        actions.Children.Add(cancel);
        SavedManagedProxyNode? result=null;
        var next=ToolWindow.Button(L("Enter protected route…","输入受保护线路…"),()=>{
            try
            {
                string label=ProxySubscriptionSources.NormalizeName(name.Text);
                if(existing.Any(node=>node.Id!=prior?.Id && node.Name.Equals(label,StringComparison.OrdinalIgnoreCase))) throw new FormatException();
                using var route=ManagedProtocolDialog.Choose(dialog,saving:true);
                if(route is null) return;
                Guid id=prior?.Id??Guid.NewGuid();
                var node=route.ProtectForReuse(label,id);
                SavedManagedProxyNodes.Validate(existing.Where(item=>item.Id!=id).Append(node).ToArray());
                result=node;
                dialog.DialogResult=true;
            }
            catch(Exception error) when(error is FormatException or CryptographicException or ArgumentException or InvalidOperationException)
            {
                notice.Text=L("Could not create a unique protected node draft. The old node remains unchanged.",
                    "无法创建有效的受保护节点草稿，旧节点保持不变。");
            }
        });
        AutomationProperties.SetAutomationId(next,"ManagedNodeConfigure");
        ToolWindow.Accent(next);actions.Children.Add(next);body.Children.Add(actions);
        return dialog.ShowDialog()==true?result:null;
    }
}
