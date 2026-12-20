using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;

internal static partial class LibraryWindows
{
    // Preserve a prior profile’s explicitly chosen ordinary engine even if the engine is AI.
    private static string[] EngineChoices(BrowserSettings settings,bool ai,string? legacy=null)
    {
        var list=AddressBar.AvailableSearchEngines(settings,ai).ToList();
        if(!ai && !string.IsNullOrEmpty(legacy) && !list.Contains(legacy,StringComparer.OrdinalIgnoreCase) &&
            AddressBar.AvailableSearchEngines(settings).Contains(legacy,StringComparer.OrdinalIgnoreCase))list.Add(legacy);
        return list.ToArray();
    }

    private static void SearchPage(Window owner,StackPanel p,BrowserSettings settings,IReadOnlyList<SpaceState> spaces,Action save,Action redraw)
    {
        void Heading(string text) { var t=Label(text,16,true);t.Margin=new Thickness(0,20,0,8);AutomationProperties.SetHeadingLevel(t,AutomationHeadingLevel.Level2);p.Children.Add(t); }
        bool IsCurrent(string name,bool ai)=>name.Equals(ai?AddressBar.DefaultAI(settings):AddressBar.DefaultSearch(settings),StringComparison.OrdinalIgnoreCase);
        void SetDefault(string name,bool ai) { if(ai)settings.AIEngine=name;else settings.SearchEngine=name;save();redraw(); }
        Button DefaultButton(string name,bool ai)
        {
            bool isDefault=IsCurrent(name,ai);
            var button=Button(isDefault?L("Default","默认"):L("Set as default","设为默认"),()=>SetDefault(name,ai));
            button.IsEnabled=!isDefault;
            AutomationProperties.SetName(button,(isDefault?L("Default engine: ","默认引擎："):L("Set as default: ","设为默认："))+name);
            return button;
        }
        void BuiltIns(string title,bool ai)
        {
            var label=Label(title,12,true,muted:true);label.Margin=new Thickness(0,12,0,5);p.Children.Add(label);
            var group=new StackPanel();
            foreach(var name in AddressBar.SearchEngines.Where(n=>AddressBar.IsAIEngine(settings,n)==ai))
            {
                if(group.Children.Count!=0)
                {
                    var divider=new Border { Height=1, Margin=new Thickness(0,2,0,2) };
                    divider.SetResourceReference(Border.BackgroundProperty,"LinoSeparator");group.Children.Add(divider);
                }
                var action=DefaultButton(name,ai);
                var text=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
                text.Children.Add(Label(name,13,true));
                var aliases=Label(string.Join(", ",AddressBar.EngineAliases(settings,name)),11.5,muted:true);
                aliases.Margin=new Thickness(0,2,0,0);text.Children.Add(aliases);
                group.Children.Add(DetailRow(text,action));
            }
            p.Children.Add(Surface(group));
        }
        var add=Button(L("Add custom engine…","添加自定义引擎…"),()=>{
            if(EditEngine(owner,settings,null) is not {} engine)return;
            settings.CustomSearchEngines.Add(engine);save();redraw();
        });
        p.Children.Add(Surface(DetailRow(Label(L("Search engine library","搜索引擎库"),13,true),add)));
        Heading(L("Default engines","默认引擎"));
        var ordinary=AddressBar.DefaultSearch(settings);
        if(AddressBar.IsAIEngine(settings,ordinary))p.Children.Add(Label(L($"Previous ordinary search choice: {ordinary}. It remains active until you choose another.",$"此前选择的常规引擎：{ordinary}。改选前继续使用。"),12,muted:true));
        BuiltIns(L("Conventional search engines","常规搜索引擎"),false);
        BuiltIns(L("AI chat engines","AI 对话引擎"),true);
        var note=Label(L("The AI default is offered for question-like queries; the browser sends nothing to it until you choose that result. Set individual Space defaults in Spaces.",
            "对话式问题会显示默认 AI 的选项，只有你选择该项时浏览器才发送内容。也可在「空间」为每个空间单独设置。"),12,muted:true);
        note.Margin=new Thickness(0,5,0,10);p.Children.Add(note);

        foreach(var group in settings.CustomSearchEngines.GroupBy(e=>e.IsAI).OrderBy(g=>g.Key))
        {
            p.Children.Add(Label(group.Key?L("Custom AI engines","自定义 AI 引擎"):L("Custom search engines","自定义搜索引擎"),12,true,muted:true));
            foreach(var engine in group)
            {
                var row=new DockPanel{Margin=new Thickness(0,2,0,4)};
                var actions=new StackPanel{Orientation=Orientation.Horizontal};
                DockPanel.SetDock(actions,Dock.Right);row.Children.Add(actions);
                var edit=Button(L("Edit","编辑"),()=>{
                    if(EditEngine(owner,settings,engine) is not {} revised)return;
                    int index=settings.CustomSearchEngines.IndexOf(engine);if(index<0)return;
                    settings.CustomSearchEngines[index]=revised;
                    AddressBar.ReplaceEngineReferences(settings,spaces,engine,revised);
                    save();redraw();
                });
                var remove=Button(L("Remove","移除"),()=>{
                    settings.CustomSearchEngines.Remove(engine);
                    AddressBar.ReplaceEngineReferences(settings,spaces,engine,null);
                    save();redraw();
                });
                AutomationProperties.SetName(edit,L("Edit ","编辑 ")+engine.Name);AutomationProperties.SetName(remove,L("Remove ","移除 ")+engine.Name);
                actions.Children.Add(DefaultButton(engine.Name,engine.IsAI));actions.Children.Add(edit);actions.Children.Add(remove);
                var description=new StackPanel();
                description.Children.Add(Label(engine.Name,13,true));
                var template=Label(engine.Template,11,muted:true);template.TextWrapping=TextWrapping.NoWrap;template.TextTrimming=TextTrimming.CharacterEllipsis;template.ToolTip=engine.Template;
                description.Children.Add(template);
                if(engine.Aliases is {Length:>0})description.Children.Add(Label(string.Join(", ",engine.Aliases),11,muted:true));
                row.Children.Add(description);p.Children.Add(Surface(row));
            }
        }
    }

    private static CustomSearchEngine? EditEngine(Window owner,BrowserSettings settings,CustomSearchEngine? before)
    {
        var w=new Window{Owner=owner,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=460,
            SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Title=before==null?L("Add custom engine","添加自定义引擎"):L("Edit search engine","编辑搜索引擎")};
        ToolWindowAppearance.Apply(w);
        var body=new StackPanel(); w.Content=DialogContent(body);
        var heading=Label(w.Title,24,true); heading.Margin=new Thickness(0,0,0,14); body.Children.Add(heading);
        TextBox Field(string label,string text,int length)
        {
            var box=Entry(label,text);box.MaxLength=length;body.Children.Add(FormField(label,box));return box;
        }
        var name=Field(L("Name","名称"),before?.Name??"",64);
        var url=Field(L("HTTP(S) URL containing {query}","含 {query} 的 HTTP(S) 网址"),before?.Template??"",2048);
        var aliases=Field(L("Aliases, separated by commas (Tab selects an engine)","别名，用逗号分隔（Tab 选择引擎）"),string.Join(", ",before?.Aliases??[]),768);
        var ai=new CheckBox { Content=Label(L("AI chat engine","AI 对话引擎")),IsChecked=before?.IsAI??false,Margin=new Thickness(0,8,0,4) };SwitchStyle(ai);body.Children.Add(ai);
        var error=Label("",12);error.SetResourceReference(TextBlock.ForegroundProperty,"LinoDangerText");body.Children.Add(error);
        CustomSearchEngine? result=null;
        var row=new StackPanel{HorizontalAlignment=HorizontalAlignment.Right,Orientation=Orientation.Horizontal,Margin=new Thickness(0,9,0,0)};
        var cancel=Button(L("Cancel","取消"),()=>w.DialogResult=false);cancel.IsCancel=true;cancel.Margin=new Thickness(0,0,8,0);row.Children.Add(cancel);
        var save=Button(L("Save","保存"),()=>{
            if(!AddressBar.TryCreateCustomEngine(settings,name.Text,url.Text,aliases.Text,ai.IsChecked==true,before?.Name,out result,out var cause)){
                error.Text=cause switch {
                    "Choose a name not already used by another engine or alias."=>L(cause,"名称已被其他引擎或别名使用，或名称不可用。"),
                    "Use an HTTP(S) address containing exactly one {query} after the host."=>L(cause,"请输入 HTTP(S) 网址，且只在域名后使用一个 {query}。"),
                    "Use up to 16 simple aliases separated by commas."=>L(cause,"最多使用 16 个简单别名，以逗号分隔。"),
                    _=>L("An alias is repeated or already in use.","有别名重复或已被占用。")
                };return;
            }
            w.DialogResult=true;
        });save.IsDefault=true;ToolWindow.Accent(save);row.Children.Add(save);body.Children.Add(row);
        w.Loaded+=(_,_)=>{name.Focus();name.SelectAll();};
        return w.ShowDialog()==true?result:null;
    }
}
