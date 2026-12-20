using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lino.Core;
using static Lino.Windows.MainWindow;

namespace Lino.Windows;

internal static class SpaceEditDialog
{
    private static readonly Lazy<JsonElement> EmojiSet=new(()=>{
        using var stream=typeof(SpaceEditDialog).Assembly.GetManifestResourceStream("Lino.Windows.EmojiSet");
        using var json=JsonDocument.Parse(stream!);
        return json.RootElement.Clone();
    });

    internal static (string Name,string Icon)? Show(Window owner, SpaceState? space)
    {
        var caption=space==null?L("Create a new Space","创建新空间"):L("Edit Space","编辑空间");
        var w=new Window { Owner=owner, Title=caption, Width=480, Height=350, MinHeight=320,
            ResizeMode=ResizeMode.NoResize, WindowStartupLocation=WindowStartupLocation.CenterOwner, ShowInTaskbar=false };
        ToolWindowAppearance.Apply(w);
        var body=new DockPanel();
        var sheet=ToolWindow.DialogContent(body);
        w.Content=sheet;

        var footer=new DockPanel { Margin=new Thickness(0,16,0,0) };
        var save=ToolWindow.Button(L("Save","保存"),()=>w.DialogResult=true);save.IsDefault=true;
        ToolWindow.Accent(save);
        DockPanel.SetDock(save,Dock.Right);footer.LastChildFill=false;footer.Children.Add(save);
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>w.DialogResult=false);cancel.IsCancel=true;

        DockPanel.SetDock(cancel,Dock.Left);footer.Children.Add(cancel);
        DockPanel.SetDock(footer,Dock.Bottom);body.Children.Add(footer);

        var form=new StackPanel();
        var heading=ToolWindow.Label(caption,24,true);heading.Margin=new Thickness(0,0,0,5);form.Children.Add(heading);
        form.Children.Add(ToolWindow.Label(space==null?L("Choose a name and icon","选择名称和图标"):L("Update the name and icon","修改名称和图标"),13,muted:true));
        var nameLabel=ToolWindow.Label(L("Space name","空间名称")); nameLabel.Margin=new Thickness(0,18,0,6);form.Children.Add(nameLabel);
        var row=new DockPanel();
        string icon=string.IsNullOrWhiteSpace(space?.Icon)?"•":space.Icon;
        var iconButton=ToolWindow.Button(icon=="•"?"+":icon,()=>{
            if(PickIcon(w) is not {} chosen)return;
            icon=chosen;
            if(row.Children[0] is Button b) b.Content=icon=="•" ? Glyph("Add",17) : SpaceEmoji.Create(icon);
        });
        iconButton.Width=34;iconButton.Height=34;iconButton.Padding=new Thickness(0);
        iconButton.Content=icon=="•" ? Glyph("Add",17) : SpaceEmoji.Create(icon);

        AutomationProperties.SetName(iconButton,L("Choose Space icon","选择空间图标"));
        DockPanel.SetDock(iconButton,Dock.Left);row.Children.Add(iconButton);
        var name=ToolWindow.Entry(L("Space name","空间名称"),space?.Name??"");
        AutomationProperties.SetLabeledBy(name,nameLabel);
        name.Height=34;name.Margin=new Thickness(8,0,0,0);name.MaxLength=80;row.Children.Add(name);
        form.Children.Add(row);
        var info=ToolWindow.Label(L("Each Space keeps its own tabs, history and browsing data.","每个空间都独立保存标签页、历史和浏览数据。"),12,muted:true);
        info.Margin=new Thickness(0,12,0,0);form.Children.Add(info);
        save.IsEnabled=!string.IsNullOrWhiteSpace(name.Text);
        name.TextChanged+=(_,_)=>save.IsEnabled=!string.IsNullOrWhiteSpace(name.Text);
        w.Loaded+=(_,_)=>{LinoMotion.RevealOpacity(sheet,.8);name.Focus();name.SelectAll();};
        body.Children.Add(form);
        return w.ShowDialog()==true && !string.IsNullOrWhiteSpace(name.Text)?(name.Text.Trim(),icon):null;
    }

    private static string? PickIcon(Window owner)
    {
        var w=new Window { Owner=owner, Width=425, Height=435, Title=L("Choose an icon","选择图标"),
            WindowStartupLocation=WindowStartupLocation.CenterOwner, ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false };
        ToolWindowAppearance.Apply(w);
        var layout=new DockPanel{ Margin=new Thickness(14) };w.Content=layout;
        var query=ToolWindow.Entry(L("Search emoji","搜索表情图标"),"");
        DockPanel.SetDock(query,Dock.Top);layout.Children.Add(query);
        string? result=null;
        var categoryStrip=new WrapPanel { Margin=new Thickness(0,7,0,0) };
        DockPanel.SetDock(categoryStrip,Dock.Bottom);layout.Children.Add(categoryStrip);
        var grid=new WrapPanel();
        var scroll=ToolWindow.Scroller(grid);scroll.Margin=new Thickness(0,7,0,0);
        layout.Children.Add(scroll);
        var categories=EmojiSet.Value.EnumerateArray().ToArray();
        int selected=0;
        void Accept(string symbol){result=symbol;w.DialogResult=true;}
        var icons=new[] {"😀","🐾","🍴","☀️","🎁","♥","🏁"};
        for(int i=0;i<categories.Length;i++){
            int idx=i;var category=categories[i][0].GetString()??"";
            var b=ToolWindow.Button(i<icons.Length?icons[i]:category,()=>{selected=idx;if(query.Text.Length!=0)query.Clear();else Draw();});
            if (i<icons.Length) b.Content=SpaceEmoji.Create(icons[i],17);
            b.ToolTip=category;AutomationProperties.SetName(b,category);categoryStrip.Children.Add(b);
        }
        categoryStrip.Children.Add(ToolWindow.Button(L("Default","默认"),()=>Accept("•")));
        foreach(var btn in categoryStrip.Children.OfType<Button>())btn.Margin=new Thickness(1,0,1,1);
        void Draw()
        {
            string term=query.Text.Trim();
            var source=term.Length==0?categories[selected][1].EnumerateArray().AsEnumerable():categories.SelectMany(c=>c[1].EnumerateArray().AsEnumerable());
            grid.Children.Clear();
            var items=source.Where(item=>term.Length==0||item[1].GetString()!.Contains(term,StringComparison.OrdinalIgnoreCase)||item[0].GetString()!.Contains(term,StringComparison.Ordinal)).ToArray();
            if(items.Length==0){grid.Children.Add(ToolWindow.Label(L("No emojis match your search.","没有匹配的图标。"),12,muted:true));return;}
            int count=0;
            void Append()
            {
                int end=Math.Min(items.Length,count+104);
                for(;count<end;count++) {
                    var item=items[count];var symbol=item[0].GetString()!;var desc=item[1].GetString()!;
                    var b=ToolWindow.Button(symbol,()=>Accept(symbol));b.Content=SpaceEmoji.Create(symbol);b.ToolTip=desc;
                    b.FontSize=17;b.Width=34;b.Height=34;b.Padding=new Thickness(0);b.Margin=new Thickness(1);
                    AutomationProperties.SetName(b,desc);grid.Children.Add(b);
                }
                if(count<items.Length) {
                    Button more=null!;more=ToolWindow.Button(L("More…","更多…"),()=>{grid.Children.Remove(more);Append();});
                    grid.Children.Add(more);
                }
            }
            Append();scroll.ScrollToHome();
            for(int i=0;i<categories.Length;i++)if(categoryStrip.Children[i] is Button b) {
                if(term.Length==0&&i==selected)b.SetResourceReference(Control.BackgroundProperty,"Selected");else b.ClearValue(Control.BackgroundProperty);
            }
        }
        query.TextChanged+=(_,_)=>Draw();
        w.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;w.DialogResult=false;}};
        w.Loaded+=(_,_)=>query.Focus();
        Draw();return w.ShowDialog()==true?result:null;
    }
}
