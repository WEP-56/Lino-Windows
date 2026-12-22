using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class SavedHttpProxyChainDialog
{
    internal static void Edit(Window owner,Func<IReadOnlyList<SavedProxyProfile>> nodes,
        Func<IReadOnlyList<SavedHttpProxyChain>> presets,Func<IReadOnlyList<SavedHttpProxyChain>,bool> save)
    {
        var title=L("Saved HTTP pairs","已保存的 HTTP 代理组合");
        var window=new Window {Title=title,Owner=owner,ShowInTaskbar=false,Width=510,
            SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolWindowAppearance.Apply(window);
        var body=new StackPanel();
        window.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,19,true));
        var hint=ToolWindow.Label(L("For managed Temporary Spaces only. Changing or removing a proxy can make its pair unavailable.",
            "仅用于托管临时空间。修改或删除代理可能导致组合不可用。"),13,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(hint);
        var list=ToolWindow.CompactList(210);list.Margin=new Thickness(0,8,0,5);
        AutomationProperties.SetName(list,title);
        body.Children.Add(list);
        SavedHttpProxyChain[] shown=[];
        var notice=ToolWindow.Label("",12,muted:true);
        notice.TextWrapping=TextWrapping.Wrap;
        var remove=ToolWindow.Button(L("Remove selected pair","删除所选组合"),()=>
        {
            if(list.SelectedIndex<0) return;
            var item=shown[list.SelectedIndex];
            if(!save(presets().Where(p=>p!=item).ToArray())) {Failed();return;}
            notice.Text="";
            Refresh();
        });
        remove.IsEnabled=false;
        list.SelectionChanged+=(_,_)=>remove.IsEnabled=list.SelectedIndex>=0;
        body.Children.Add(remove);
        var editor=new StackPanel{Margin=new Thickness(0,6,0,4)};
        ComboBox Picker(string label)
        {
            editor.Children.Add(ToolWindow.Label(label,13,true));
            var picker=new ComboBox {MinHeight=32};
            AutomationProperties.SetName(picker,label);
            editor.Children.Add(picker);
            return picker;
        }
        string nameLabel=L("Name the new pair","为新组合命名");
        editor.Children.Add(ToolWindow.Label(nameLabel,13,true));
        var name=ToolWindow.Entry(nameLabel,"");
        name.MaxLength=60;
        editor.Children.Add(name);
        var first=Picker(L("Entry proxy (first)","入口代理（第一跳）"));
        var second=Picker(L("Exit proxy (second)","出口代理（第二跳）"));
        var eligible=nodes().Where(p=>p.Endpoint.StartsWith("http://",StringComparison.Ordinal)).ToArray();
        first.ItemsSource=second.ItemsSource=eligible.Select(p=>$"{p.Name} · {p.Endpoint}").ToArray();
        var add=ToolWindow.Button(L("Save new pair","保存新组合"),()=>
        {
            if(first.SelectedIndex<0 || second.SelectedIndex<0) return;
            var a=eligible[first.SelectedIndex];
            var b=eligible[second.SelectedIndex];
            var current=nodes();
            if(!current.Contains(a) || !current.Contains(b)) {Failed();return;}
            var existing=presets();
            try
            {
                ManagedSingBoxConfig.RequireHttpChain(a,b);
                var created=SavedHttpProxyChains.Create(name.Text,a,b,current,existing);
                if(!save([..existing,created])) {Failed();return;}
            }
            catch(FormatException)
            {
                notice.Text=L("Use a unique name and two different, available HTTP proxies.",
                    "请使用唯一的名称，并选择两个不同且可用的 HTTP 代理。");
                return;
            }
            name.Clear();
            first.SelectedIndex=second.SelectedIndex=-1;
            notice.Text=L("Pair saved.","组合已保存。");
            Refresh();
        });
        add.IsEnabled=false;
        first.SelectionChanged+=(_,_)=>add.IsEnabled=first.SelectedIndex>=0 && second.SelectedIndex>=0;
        second.SelectionChanged+=(_,_)=>add.IsEnabled=first.SelectedIndex>=0 && second.SelectedIndex>=0;
        editor.Children.Add(add);
        body.Children.Add(new Expander{Header=L("New chain","新建链式代理"),Content=editor,IsExpanded=true,Margin=new Thickness(0,8,0,6)});
        body.Children.Add(notice);
        var done=ToolWindow.Button(L("Done","完成"),()=>window.Close());
        done.IsCancel=true;
        body.Children.Add(done);
        Refresh();
        window.ShowDialog();

        void Failed()=>notice.Text=L("Could not save. The proxy settings may have changed. Close and try again.",
            "未能保存。代理设置可能已变更，请关闭后重试。");

        void Refresh()
        {
            var current=presets();
            shown=current.Where(p=>p is not null).ToArray();
            list.ItemsSource=shown.Select(p=>SavedHttpProxyChains.TryResolve(p,nodes(),current,out var a,out var b)
                ?$"{p.Name} · {a.Name} → {b.Name}"
                :$"{p.Name} · {L("Unavailable","不可用")}").ToArray();
            list.SelectedIndex=-1;
        }
    }
}
