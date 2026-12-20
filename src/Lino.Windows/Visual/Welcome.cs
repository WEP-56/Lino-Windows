using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lino.Core;
using Lino.Core.Privacy;

namespace Lino.Windows;

// Port of OnboardingRootView/CoverStepView. The lower band uses a live native
// visual of this window, not a canned bitmap or a second browser profile.
public partial class MainWindow
{
    private Window? welcome;
    public void ShowWelcome()
    {
        if(welcome!=null){welcome.Activate();return;}
        if(!ready||privateMode)return;
        var existing=Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(win=>win!=this&&win.profile==profile&&win.welcome?.IsVisible==true);
        if(existing?.welcome is {} open){open.Activate();return;}
        var w=new Window{Owner=this,Title=L("Welcome to Lino","欢迎使用 Lino"),ShowInTaskbar=false,Width=Math.Min(920,SystemParameters.WorkArea.Width),Height=Math.Min(620,SystemParameters.WorkArea.Height),MinWidth=450,MinHeight=350,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolWindowAppearance.Apply(w);
        welcome=w;
        int step=0, highest=0; bool importing=false; string imported="";
        var destination=Space;
        string[] names() => [L("Welcome","欢迎"),L("Language","语言"),L("Appearance","外观"),L("Search","搜索"),L("Import","导入"),L("Privacy","隐私"),L("Spaces","空间"),L("Media & shortcuts","媒体与快捷键"),L("Ready","完成")];
        void Save()=>SaveSettings();
        void Finish(){settings.OnboardingComplete=true;Save();w.Close();}
        void Next(){if(step>=8){Finish();return;}step++;highest=Math.Max(highest,step);Draw();}
        void Previous(){step=Math.Max(0,step-1);Draw();}
        Button Cta(string title,Action? click=null,bool primary=false){
            var b=new Button{Content=title,Padding=new Thickness(16,7,16,7),MinHeight=35,FontWeight=FontWeights.SemiBold};
            if(primary){ToolWindow.Accent(b);b.IsDefault=true;}
            if(click!=null)b.Click+=(_,_)=>click();return b;
        }
        TextBlock Text(string value,double size,bool title=false){
            var t=Label(value,size,title?"LinoTextPrimary":"LinoTextSecondary");t.TextAlignment=TextAlignment.Center;t.TextTrimming=TextTrimming.None;t.TextWrapping=TextWrapping.Wrap;t.FontWeight=title?FontWeights.SemiBold:FontWeights.Normal;t.HorizontalAlignment=HorizontalAlignment.Center;return t;
        }
        void PageChange(FrameworkElement e)=>LinoMotion.RevealOpacity(e,.45);
        void Draw(){
            var frame=new Grid{ClipToBounds=true};frame.RowDefinitions.Add(new RowDefinition{Height=new GridLength(46)});frame.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});w.Content=frame;
            if(step==0){
                var center=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(35,0,35,42)};
                var mark=new System.Windows.Shapes.Path{Data=Mark.Data,Width=72,Height=72,Stretch=Stretch.Uniform,Opacity=.82,HorizontalAlignment=HorizontalAlignment.Center};mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");center.Children.Add(mark);
                var title=Text(L("Where every click feels light","每一次点击，都轻盈自在"),32,true);title.Margin=new Thickness(0,24,0,0);center.Children.Add(title);
                var desc=Text(L("A quiet, native browser for Windows","简洁、专注的 Windows 原生浏览器"),14.5);desc.Margin=new Thickness(0,10,0,0);center.Children.Add(desc);
                var start=Cta(L("Get started","开始使用"),Next,true);start.Margin=new Thickness(0,25,0,0);start.HorizontalAlignment=HorizontalAlignment.Center;center.Children.Add(start);Grid.SetRow(center,1);frame.Children.Add(center);
                PageChange(center);start.Focus();return;
            }
            var dots=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};frame.Children.Add(dots);
            for(int i=1;i<=8;i++){int n=i;var pill=new Border{Width=i==step?18:6,Height=6,CornerRadius=new CornerRadius(3)};pill.SetResourceReference(Border.BackgroundProperty,i==step?"Accent":i<=highest?"Faint":"Edge");var b=new Button{Content=pill,IsEnabled=i<=highest,Padding=new Thickness(3),Focusable=false,ToolTip=names()[i]};b.Click+=(_,_)=>{step=n;Draw();};AutomationProperties.SetName(b,names()[i]);dots.Children.Add(b);}
            var pane=new Grid();pane.RowDefinitions.Add(new RowDefinition{Height=new GridLength(3,GridUnitType.Star),MinHeight=196});pane.RowDefinitions.Add(new RowDefinition{Height=new GridLength(2,GridUnitType.Star)});Grid.SetRow(pane,1);frame.Children.Add(pane);
            var upper=new Grid{MaxWidth=780,Margin=new Thickness(24,0,24,12)};upper.RowDefinitions.Add(new RowDefinition());upper.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});pane.Children.Add(upper);
            var content=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            var contentScroll=ToolWindow.Scroller(content);
            upper.Children.Add(contentScroll);
            void Header(string title,string desc){content.Children.Add(Text(title,24,true));var caption=Text(desc,13.5);caption.Margin=new Thickness(0,6,0,14);content.Children.Add(caption);}
            void Choices(IEnumerable<(string Key,string Label)> choices,string current,Action<string> select){
                var row=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,MaxWidth=620};
                foreach(var val in choices){string v=val.Key;var b=Cta(val.Label,()=>{select(v);Save();Draw();});b.Padding=new Thickness(10,5,10,5);b.Margin=new Thickness(2,2,2,2);if(v==current)b.SetResourceReference(BackgroundProperty,"Selected");row.Children.Add(b);}content.Children.Add(row);
            }
            switch(step){
                case 1:
                    Header(L("Choose your language","选择显示语言"),L("The browser will remember your choice. Existing windows finish switching after restart.","浏览器会记住你的选择，当前窗口的其余文字将在重启后切换。"));
                    Choices([("System",L("System","跟随系统")),("en","English"),("zh-Hans","简体中文")],settings.Language,v=>{settings.Language=v;if(v=="System")System.Globalization.CultureInfo.CurrentUICulture=System.Globalization.CultureInfo.InstalledUICulture;else ApplyLanguage();});break;
                case 2:
                    Header(L("Appearance and sidebar","外观与侧栏"),L("Choose a theme and which side holds your vertical tabs.","选择主题，以及垂直标签页停靠的位置。"));
                    Choices([("System",L("Auto","自动")),("Light",L("Light","浅色")),("Dark",L("Dark","深色"))],settings.Theme,v=>settings.Theme=v);
                    Choices([("Left",L("Left Side Tabs","左侧标签栏")),("Right",L("Right Side Tabs","右侧标签栏"))],settings.SidebarRight?"Right":"Left",v=>settings.SidebarRight=v=="Right");
                    break;
                case 3:
                    Header(L("Default search engine","默认搜索引擎"),L("Choose your primary engine. Type an alias, then press Tab to use a different engine in the launcher.","选择常用引擎。也可在启动器输入别名，再按 Tab 使用其他引擎。"));
                    string[] originalEngines=["Google","DuckDuckGo","Bing","Kagi","Perplexity","ChatGPT","Claude","Gemini"];
                    var cards=new UniformGrid{Columns=4,MaxWidth=660};
                    foreach(var engine in originalEngines)
                    {
                        bool selected=AddressBar.DefaultSearch(settings).Equals(engine,StringComparison.OrdinalIgnoreCase);
                        var button=Cta(engine+(selected?"   ✓":""),()=>{settings.SearchEngine=engine;Save();Draw();},selected);
                        button.IsDefault=false;button.Height=38;button.Margin=new Thickness(3);
                        button.ToolTip=string.Join(", ",AddressBar.EngineAliases(settings,engine));
                        AutomationProperties.SetName(button,engine);cards.Children.Add(button);
                    }
                    content.Children.Add(cards);break;
                case 4:
                    Header(L("Import your browser data","导入浏览器数据"),L("Choose your own HTML export, Chromium Bookmarks or History file, or a copy of Firefox places.sqlite. Close your source browser before copying its profile database.",
                        "请选择 HTML 导出、Chromium Bookmarks / History，或 Firefox places.sqlite 的副本。复制数据库前请退出原浏览器。"));
                    var targets=session.Spaces.ToArray();
                    var targetRow=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
                    var choose=new ComboBox{ItemsSource=targets,SelectedItem=targets.FirstOrDefault(s=>s.Id==destination.Id)??Space,DisplayMemberPath="Name",Width=160,MinHeight=32,Margin=new Thickness(3)};
                    AutomationProperties.SetName(choose,L("Import destination Space","导入目标空间"));
                    choose.SelectionChanged+=(_,_)=>{if(choose.SelectedItem is SpaceState target)destination=target;};
                    targetRow.Children.Add(choose);
                    targetRow.Children.Add(Cta(L("+ New Space…","+ 新建空间…"),()=>{if(CreateWelcomeSpace(w) is {} target){destination=target;Draw();}}));
                    content.Children.Add(targetRow);
                    var imports=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
                    void ImportChoice(string caption,bool history,bool pins)
                    {
                        var button=Cta(caption);
                        button.Click+=async (_,_)=>{
                            if(importing)return;
                            importing=true;
                            try { if(await ImportForWelcome(w,destination,history,pins) is {} text){imported=text;if(w.IsVisible)Draw();} }
                            finally { importing=false; }
                        };
                        button.Margin=new Thickness(3);imports.Children.Add(button);
                    }
                    ImportChoice(L("Bookmarks…","书签…"),history:false,pins:false);
                    ImportChoice(L("Sidebar tabs…","侧栏标签…"),history:false,pins:true);
                    ImportChoice(L("History…","历史记录…"),history:true,pins:false);
                    content.Children.Add(imports);
                    if(imported!="")content.Children.Add(Text(imported,12));
                    break;
                case 5:
                    Header(L("Privacy and local access","隐私与本机访问"),L("Control request blocking, and whether local apps can list your tabs.","决定是否拦截广告域名，以及是否允许本机应用查看标签列表。"));
                    var ad=new CheckBox{Content=L("Block ad requests","拦截广告请求"),IsChecked=!(bool.TryParse(Space.Preferences.GetValueOrDefault(BrowserPrivacy.Ads),out var blocking)&&!blocking),Margin=new Thickness(0,6,0,6)};
                    ToolWindow.SwitchStyle(ad);ad.Click+=(_,_)=>{Space.Preferences[BrowserPrivacy.Ads]=(ad.IsChecked==true).ToString();ProfileChanged();};content.Children.Add(ad);
                    var agent=new CheckBox{Content=L("Allow read-only local Agent access","允许本机 Agent 只读访问"),IsChecked=settings.AgentEnabled};ToolWindow.SwitchStyle(agent);agent.Click+=(_,_)=>{settings.AgentEnabled=agent.IsChecked==true;Save();};content.Children.Add(agent);break;
                case 6:
                    Header(L("Switch and create Spaces","切换与创建空间"),
                        L("Select a Space from the bottom of the sidebar. Each keeps its own tabs, browsing data and settings.","从侧栏底部切换空间。每个空间都有独立的标签页、浏览数据和设置。"));
                    var trial=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
                    foreach(var item in session.Spaces)
                    {
                        var space=item;
                        var switcher=Cta(space.Icon+"  "+space.Name,()=>{SwitchSpace(space);Draw();},Space.Id==space.Id);
                        switcher.IsDefault=false;switcher.Margin=new Thickness(2);trial.Children.Add(switcher);
                    }
                    trial.Children.Add(Cta(L("+ Create a Space…","+ 创建空间…"),()=>{if(CreateWelcomeSpace(w)!=null)Draw();}));
                    content.Children.Add(trial);break;
                case 7:
                    Header(L("Media and fast shortcuts","媒体与快捷键"),
                        L("Control playback in your media card and switch between open pages with keyboard shortcuts.","用媒体卡片控制播放，也可用快捷键在已打开的页面间切换。"));
                    var video=new CheckBox {Content=L("Show media card and video preview","显示媒体卡片和视频预览"),IsChecked=settings.AutoPictureInPicture,
                        HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,8)};
                    ToolWindow.SwitchStyle(video);video.Click+=(_,_)=>{settings.AutoPictureInPicture=video.IsChecked==true;Save();};content.Children.Add(video);
                    var keys=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
                    foreach(var (chord,label) in new[]{("Ctrl+T",L("Open launcher","打开启动器")),("Ctrl+L",L("Focus address","聚焦地址栏")),("Ctrl+Tab",L("Next tab","下一个标签页"))})
                    {
                        var pill=Rounded(Text(ShortcutBindings.Hint(settings.ShortcutOverrides,chord)+"  ·  "+label,12),"Hover",8);
                        pill.Padding=new Thickness(9,5,9,5);pill.Margin=new Thickness(3);keys.Children.Add(pill);
                    }
                    content.Children.Add(keys);break;
                case 8:
                    Header(L("Ready to browse","准备开始浏览"),L("These preferences are always available in Settings.","你随时可以在设置中调整这些选项。"));
                    var register=Cta(L("Make Lino your default browser…","将 Lino 设为默认浏览器…"),ConfigureDefaultBrowser);register.HorizontalAlignment=HorizontalAlignment.Center;content.Children.Add(register);break;
            }
            var foot=new DockPanel{LastChildFill=false};
            var prev=Cta(L("Previous","上一步"),Previous);DockPanel.SetDock(prev,Dock.Left);foot.Children.Add(prev);
            var next=Cta(step==8?L("Start browsing","开始浏览"):L("Continue","继续"),Next,true);DockPanel.SetDock(next,Dock.Right);foot.Children.Add(next);Grid.SetRow(foot,1);upper.Children.Add(foot);
            // The native window stays mounted. Changes to theme/sidebar/shortcuts appear here immediately.
            var preview=new Border{Margin=new Thickness(24,0,24,8),ClipToBounds=true,BorderThickness=new Thickness(1),
                Background=new VisualBrush(ShellGrid){Stretch=Stretch.UniformToFill,AlignmentY=AlignmentY.Top}};
            preview.SetResourceReference(Border.BorderBrushProperty,"CardStrokeColorDefaultBrush");
            preview.SetResourceReference(Border.CornerRadiusProperty,"LinoRadiusCard");Grid.SetRow(preview,1);pane.Children.Add(preview);PageChange(content);
        }
        w.Closing+=(_,e)=>{if(importing)e.Cancel=true;};
        w.Closed+=(_,_)=>{welcome=null;if(!settings.OnboardingComplete){settings.OnboardingComplete=true;Save();}};
        Draw();w.ShowDialog();
    }
}
