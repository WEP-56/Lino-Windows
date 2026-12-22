using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
namespace Lino.Windows;

public partial class MainWindow
{
    // A shell-owned page, never submitted to WebView2. about:blank remains a
    // genuine guest document for popups and the independently authorized Agent.
    internal const string NewTabUrl = "lino://newtab";
    private static bool IsNewTab(TabState? tab) => tab?.Url == NewTabUrl;
    private static bool IsHomePage(TabState? tab) => tab is null || IsNewTab(tab);
    private bool homeEditing;
    private readonly Stack<(HomeShortcut Entry,int Index)> homeUndo = new();
    private DispatcherTimer? homeClockTimer;
    private Point? homeDragStart;
    private HomeShortcut? homeDragEntry;

    private void OpenNewTab()
    {
        if(!ready || !CanWriteWindowSpace(Space.Id))return;
        // Held managed Spaces retain the already verified address-launch flow.
        if(HasManagedPersistentLatch){OpenLauncher(false);return;}
        OpenTab(Space,new TabState{Url=NewTabUrl,Title=L("New Tab","新建标签页")});
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            if(IsNewTab(Active))FocusHomeSearch();
        }));
    }
    private void FocusHomeSearch()
    {
        if(!IsHomePage(Active))return;
        homeLauncher?.Editor.Focus();
        if(homeLauncher?.Editor is {} editor)Keyboard.Focus(editor);
    }
    private void NavigateHome(string address)
    {
        if(!IsHomePage(Active)||!CanWriteWindowSpace(Space.Id))return;
        var uri=AddressBar.Resolve(address,settings,Space);
        if(uri==null)return;
        if(Active is not {} tab){OpenUrl(uri.AbsoluteUri);return;}
        if(!profile.Windows.CanWrite(cursor,tab.Id))return;
        tab.Url=uri.AbsoluteUri;tab.Title=HostTitle(uri.AbsoluteUri);
        homeEditing=false;homeUndo.Clear();
        ProfileChanged();_=ShowActive();
    }

    private string HomeSearchHint()
    {
        string name=AddressBar.DefaultSearch(settings,Space);
        string translated=name switch {"Bing"=>L("Bing","必应"),"Baidu"=>L("Baidu","百度"),_=>name};
        return L($"Search with {translated}, or enter a URL",$"使用{translated}搜索，或输入网址");
    }

    private void InitializeNewTabPage()
    {
        HomeEditButton.Content=new TextBlock{Text="\uE70F",FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=18};
        HomeEditButton.ToolTip=L("Edit new tab page","编辑新标签页");
        AutomationProperties.SetName(HomeEditButton,(string)HomeEditButton.ToolTip);
        HomeEditButton.Click+=(_,_)=>SetHomeEditing(true);
        Home.IsVisibleChanged+=(_,_)=>{
            if(Home.IsVisible){UpdateHomeClock();homeClockTimer?.Start();}
            else{homeClockTimer?.Stop();homeEditing=false;homeUndo.Clear();}
        };
        homeClockTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(2)};
        homeClockTimer.Tick+=(_,_)=>{if(Home.IsVisible)UpdateHomeClock();};
        if(Home.IsVisible)homeClockTimer.Start();
        Closed+=(_,_)=>homeClockTimer.Stop();
        Home.PreviewKeyDown+=(_,e)=>{
            if(homeEditing&&e.Key==Key.Escape){SetHomeEditing(false);e.Handled=true;}
        };
        UpdateHomeClock();
    }

    private void LayoutNewTabPage(LauncherView search)
    {
        double w=Viewport.ActualWidth,h=Viewport.ActualHeight;
        if(!double.IsFinite(w)||!double.IsFinite(h)||w<=0||h<=0)return;
        bool narrow=w<=640, tiny=w<430;
        double width=Math.Max(100,Math.Min(720,w-40));
        double top=narrow?88:Math.Clamp(h*.23,80,260);
        double font=Math.Clamp(w*.15,tiny?58:80,120);
        double clockHeight=font*1.04+(tiny?39:0);
        Hero.Width=width;Hero.Height=clockHeight;Hero.Margin=new Thickness(0,top,0,0);
        HomeTitle.FontSize=font;
        HomeTitle.VerticalAlignment=tiny?VerticalAlignment.Top:VerticalAlignment.Bottom;
        HomeCalendar.Margin=new Thickness(0,0,0,tiny?0:12);
        HomeCalendar.HorizontalAlignment=tiny?HorizontalAlignment.Left:HorizontalAlignment.Right;
        double searchTop=top+clockHeight+32;
        HomeLauncherHost.Width=width;HomeLauncherHost.Margin=new Thickness(0,searchTop,0,0);
        search.ResultScroll.MaxHeight=Math.Clamp(h-searchTop-64,60,320);
        ShortcutTiles.Width=width;ShortcutTiles.Columns=narrow?2:4;
        ShortcutTiles.Margin=new Thickness(0,searchTop+48+24,0,0);
        double rows=Math.Ceiling((ShortcutTiles.Children.Count)/(double)ShortcutTiles.Columns);
        HomeEditBar.MaxWidth=width;
        NewTabCanvas.MinHeight=Math.Max(h,searchTop+72+rows*64+(homeEditing?116:44));
    }

    private void UpdateHomeClock()
    {
        var now=DateTimeOffset.Now;
        string region="";
        if(!ExcludesPublicIntegrations)
        {
            string? zone=Space.Preferences.GetValueOrDefault(BrowserTimeDisplay.Preference);
            bool exit=BrowserTimeDisplay.IsFollowingProxy(Space.Preferences);
            if(exit)zone=profile.CachedFixedProxyZone(Space.Id);
            if(zone!=null&&BrowserTimeDisplay.IsResolvedProxyZoneSupported(zone))
            {
                if(TimeZoneInfo.TryFindSystemTimeZoneById(zone,out var tz))now=TimeZoneInfo.ConvertTime(now,tz);
                string place=zone.Split('/').Last().Replace('_',' ');
                place=zone switch {"Asia/Shanghai"=>L("Shanghai","上海"),"Asia/Tokyo"=>L("Tokyo","东京"),"Asia/Singapore"=>L("Singapore","新加坡"),"Europe/London"=>L("London","伦敦"),"America/New_York"=>L("New York","纽约"),"America/Los_Angeles"=>L("Los Angeles","洛杉矶"),_=>place};
                region=exit?L($"{place} · Exit time zone",$"{place} · 出口时区"):L($"{place} · Website time zone",$"{place} · 网页时区");
            }
        }
        HomeTitle.Text=now.ToString("HH:mm",CultureInfo.InvariantCulture);
        var culture=Chinese?CultureInfo.GetCultureInfo("zh-CN"):CultureInfo.CurrentUICulture;
        HomeDate.Text=now.ToString(Chinese?"M月d日 dddd":"MMM d, dddd",culture);
        HomeRegion.Text=region;HomeRegion.Visibility=region.Length==0?Visibility.Collapsed:Visibility.Visible;
    }

    private void ApplyHomePalette()
    {
        bool high=SystemParameters.HighContrast;
        bool dark=high?LinoTheme.IsDark:settings.HomeTheme switch {"Light"=>false,"Dark"=>true,_=>LinoTheme.IsDark};
        var p=dark?LinoPalette.Dark:LinoPalette.Light;
        SolidColorBrush BrushOf(int rgb)=>new(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        var r=Home.Resources;
        void Set(string key,int rgb,Color hc){r[key]=high?new SolidColorBrush(hc):BrushOf(rgb);}
        Set("LinoSurfaceCanvas",dark?0x1d2024:0xf0f3f7,SystemColors.WindowColor);
        Set("LinoTextPrimary",p.Ink,SystemColors.WindowTextColor);Set("Ink",p.Ink,SystemColors.WindowTextColor);
        Set("LinoTextSecondary",p.Secondary,SystemColors.WindowTextColor);Set("Secondary",p.Secondary,SystemColors.WindowTextColor);
        Set("LinoStateHover",dark?0x292e34:0xe5ebf1,SystemColors.ControlColor);
        Set("LinoStateSelected",p.Selected,SystemColors.HighlightColor);
        Set("LinoSurfaceCard",dark?0x292d33:0xfafcfe,SystemColors.WindowColor);
        Set("LinoSurfaceRaised",dark?0x292d33:0xfafcfe,SystemColors.WindowColor);
        Set("LinoSurfaceFlyout",dark?0x2b2e33:0xfbfcfd,SystemColors.WindowColor);
        Set("LinoCardStroke",dark?0x343a41:0xd7dde5,SystemColors.WindowTextColor);
        Set("LinoHomeSearch",dark?0x171a1d:0xffffff,SystemColors.WindowColor);
        Set("LinoAccent",p.DefaultAccent,SystemColors.HighlightColor);
        Set("LinoOnAccent",LinoPalette.OnAccent(p.DefaultAccent),SystemColors.HighlightTextColor);
        Home.Background=(Brush)r["LinoSurfaceCanvas"];
        if(high)NewTabCanvas.Background=new SolidColorBrush(SystemColors.WindowColor);
        else{
            var glow=new RadialGradientBrush{Center=new Point(.75,0),GradientOrigin=new Point(.75,0),RadiusX=1.2,RadiusY=.9};
            glow.GradientStops.Add(new GradientStop(dark?Color.FromRgb(27,35,45):Color.FromRgb(232,239,248),0));
            // Bake the CSS tint over its own opaque base. WPF's transparent white
            // stop otherwise reveals the outer browser surface through the ScrollViewer template.
            glow.ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation;
            glow.GradientStops.Add(new GradientStop(dark?Color.FromRgb(29,32,36):Color.FromRgb(240,243,247),1));
            glow.Freeze();
            NewTabCanvas.Background=glow;
        }
    }

    private void SetHomeEditing(bool on)
    {
        if(ExcludesPublicIntegrations||!IsHomePage(Active))return;
        homeEditing=on;homeUndo.Clear();
        CollapseHomeLauncher(false);DrawShortcuts();
        if(!on)HomeEditButton.Focus();
    }

    private void EnsureHomeShortcuts()
    {
        if(settings.HomeShortcutsInitialized||ExcludesPublicIntegrations)return;
        settings.HomeShortcutsInitialized=true;
        if(settings.HomeShortcuts.Count==0)
            foreach(var (title,url) in new[]{
                ("Outlook","https://outlook.live.com/"),("OneDrive","https://onedrive.live.com/"),
                ("Copilot","https://copilot.microsoft.com/"),("GitHub","https://github.com/"),
                (L("Bilibili","哔哩哔哩"),"https://www.bilibili.com/"),(L("Zhihu","知乎"),"https://www.zhihu.com/"),
                (L("Weibo","微博"),"https://weibo.com/"),(L("Douban","豆瓣"),"https://www.douban.com/")})
                settings.HomeShortcuts.Add(new HomeShortcut{Title=title,Url=url});
        profile.SaveSettings();
    }

    private void DrawShortcuts()
    {
        if(!IsHomePage(Active))return;
        ApplyHomePalette();UpdateHomeClock();
        ShortcutTiles.Children.Clear();HomeEditActions.Children.Clear();
        HomeEditButton.Visibility=ExcludesPublicIntegrations||homeEditing?Visibility.Collapsed:Visibility.Visible;
        HomeEditBar.Visibility=homeEditing&&!ExcludesPublicIntegrations?Visibility.Visible:Visibility.Collapsed;
        if(ExcludesPublicIntegrations){if(homeLauncher!=null)LayoutNewTabPage(homeLauncher);return;}
        EnsureHomeShortcuts();
        // Reuse only icons already acquired in this Space; opening a new tab
        // must not ping every shortcut's origin or bypass the selected proxy.
        var cached=store.GetBookmarkTree(Space.Id).Where(n=>n.Url!=null&&n.FaviconPng is {Length:>0}).ToList();
        foreach(var entry in settings.HomeShortcuts.ToArray())
        {
            var tile=new Grid{Height=56,Margin=new Thickness(4)};
            var b=new Button{Padding=new Thickness(11,0,homeEditing?34:8,0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            b.SetResourceReference(StyleProperty,"ChromeButton");
            var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(32)});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement plateChild=new TextBlock{Text=string.IsNullOrEmpty(entry.Title)?"?":StringInfo.GetNextTextElement(entry.Title).ToUpperInvariant(),
                Foreground=new SolidColorBrush(Color.FromRgb(48,52,58)),FontWeight=FontWeights.SemiBold,FontSize=14,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            var live=VisibleTabs(Space).FirstOrDefault(t=>Uri.TryCreate(t.Url,UriKind.Absolute,out var a)&&Uri.TryCreate(entry.Url,UriKind.Absolute,out var u)&&a.Host==u.Host&&icons.ContainsKey(t.Id));
            if(live!=null)plateChild=new Image{Source=icons[live.Id],Width=20,Height=20};
            else if(cached.FirstOrDefault(n=>Uri.TryCreate(n.Url,UriKind.Absolute,out var a)&&Uri.TryCreate(entry.Url,UriKind.Absolute,out var u)&&a.Host==u.Host)?.FaviconPng is {} bytes)
            {
                try{using var stream=new System.IO.MemoryStream(bytes);var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();plateChild=new Image{Source=bitmap,Width=20,Height=20};}
                catch(Exception e) when(e is System.IO.IOException or ArgumentException or NotSupportedException or FormatException){}
            }
            var plate=new Border{Child=plateChild,CornerRadius=new CornerRadius(4),Background=new SolidColorBrush(Color.FromRgb(236,238,241)),Width=32,Height=32};
            row.Children.Add(plate);
            var label=Label(entry.Title,14);label.Margin=new Thickness(12,0,0,0);Grid.SetColumn(label,1);row.Children.Add(label);
            b.Content=row;b.ToolTip=entry.Url;AutomationProperties.SetName(b,entry.Title);
            b.Click+=(_,_)=>{if(homeEditing)EditHomeShortcut(entry);else NavigateHome(entry.Url);};
            tile.Children.Add(b);
            if(homeEditing)
            {
                b.SetResourceReference(BackgroundProperty,"LinoSurfaceCard");
                var del=IconButton("Close",L("Remove shortcut","删除快捷方式"),()=>{
                    if(!settings.HomeShortcuts.Contains(entry))return;
                    int i=settings.HomeShortcuts.IndexOf(entry);homeUndo.Push((entry,i));settings.HomeShortcuts.RemoveAt(i);SaveSettings();
                });
                del.Width=28;del.Height=32;del.HorizontalAlignment=HorizontalAlignment.Right;del.VerticalAlignment=VerticalAlignment.Center;tile.Children.Add(del);
                b.PreviewMouseLeftButtonDown+=(_,e)=>{homeDragStart=e.GetPosition(b);homeDragEntry=entry;};
                b.PreviewMouseLeftButtonUp+=(_,_)=>{homeDragStart=null;homeDragEntry=null;};
                b.PreviewMouseMove+=(_,e)=>{
                    if(homeDragEntry!=entry||homeDragStart is not {} start||e.LeftButton!=MouseButtonState.Pressed)return;
                    var delta=e.GetPosition(b)-start;
                    if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                    homeDragStart=null;homeDragEntry=null;
                    DragDrop.DoDragDrop(b,new DataObject("LinoHomeShortcut",entry.Id.ToString()),DragDropEffects.Move);
                };
                b.AllowDrop=true;
                b.Drop+=(_,e)=>{
                    if(!homeEditing||!Guid.TryParse(e.Data.GetData("LinoHomeShortcut") as string,out var id))return;
                    var source=settings.HomeShortcuts.FirstOrDefault(x=>x.Id==id);
                    if(source==null||source==entry)return;
                    MoveHomeShortcut(source,settings.HomeShortcuts.IndexOf(entry));e.Handled=true;
                };
                b.PreviewKeyDown+=(_,e)=>{
                    if(Keyboard.Modifiers!=ModifierKeys.Control)return;
                    int step=e.Key is Key.Left or Key.Up?-1:e.Key is Key.Right or Key.Down?1:0;
                    if(step!=0){MoveHomeShortcut(entry,settings.HomeShortcuts.IndexOf(entry)+step);e.Handled=true;}
                };
            }
            ShortcutTiles.Children.Add(tile);
        }
        if(homeEditing||settings.HomeShortcuts.Count==0)
        {
            var add=new Button{Height=56,Margin=new Thickness(4),Content=Inline("Add",L("Add shortcut","添加快捷方式"),14,"LinoTextSecondary"),
                HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(11,0,0,0)};
            add.SetResourceReference(StyleProperty,"ChromeButton");add.Click+=(_,_)=>EditHomeShortcut(null);ShortcutTiles.Children.Add(add);
        }
        if(homeEditing)BuildHomeEditBar();
        if(homeLauncher!=null)LayoutNewTabPage(homeLauncher);
    }

    private void MoveHomeShortcut(HomeShortcut entry,int index)
    {
        if(!homeEditing||ExcludesPublicIntegrations||index<0||index>=settings.HomeShortcuts.Count||!settings.HomeShortcuts.Remove(entry))return;
        settings.HomeShortcuts.Insert(index,entry);SaveSettings();
    }
    private void EditHomeShortcut(HomeShortcut? entry)
    {
        if(ExcludesPublicIntegrations||!IsHomePage(Active))return;
        var values=EditFields(entry==null?L("Add shortcut","添加快捷方式"):L("Edit shortcut","编辑快捷方式"),
            (L("Website address","网址"),entry?.Url??""),(L("Name","名称"),entry?.Title??""));
        if(values==null||ExcludesPublicIntegrations)return;
        var uri=AddressBar.Resolve(values[0],settings,Space);
        if(uri==null||AddressBar.IsPlainSearchQuery(values[0])||!IsWebUrl(uri.AbsoluteUri)||uri.UserInfo.Length!=0)
        {
            LinoContentDialog.Notice(this,L("Invalid shortcut address","快捷方式地址无效"),L("Enter an HTTP or HTTPS address.","请输入 HTTP 或 HTTPS 地址。"));return;
        }
        if(entry==null){entry=new HomeShortcut();settings.HomeShortcuts.Add(entry);}
        entry.Url=uri.AbsoluteUri;entry.Title=string.IsNullOrWhiteSpace(values[1])?uri.Host:values[1].Trim();
        SaveSettings();
    }

    private void BuildHomeEditBar()
    {
        void Choice(string text,bool selected,Action click,bool primary=false)
        {
            var button=new Button{Content=text,Padding=new Thickness(10,4,10,4),Margin=new Thickness(2),MinHeight=32};
            button.SetResourceReference(StyleProperty,"ChromeButton");
            if(primary){button.SetResourceReference(BackgroundProperty,"LinoAccent");button.SetResourceReference(ForegroundProperty,"LinoOnAccent");}
            else if(selected)button.SetResourceReference(BackgroundProperty,"LinoStateSelected");
            button.Click+=(_,_)=>click();HomeEditActions.Children.Add(button);
        }
        foreach(var (mode,label) in new[]{("System",L("Follow system","跟随系统")),("Light",L("Light","浅色")),("Dark",L("Dark","深色"))})
            Choice(label,settings.HomeTheme==mode,()=>{settings.HomeTheme=mode;SaveSettings();});
        var currentEngine=AddressBar.DefaultSearch(settings,Space);
        var names=new[]{"Bing","Baidu","Google"}.Concat(new[]{currentEngine}).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(var engine in names)
        {
            string label=engine switch {"Bing"=>L("Bing","必应"),"Baidu"=>L("Baidu","百度"),_=>engine};
            Choice(label,currentEngine.Equals(engine,StringComparison.OrdinalIgnoreCase),()=>{
                if(!homeEditing||ExcludesPublicIntegrations)return;
                Space.Preferences[AddressBar.SpaceSearchEnginePreference]=engine;
                CollapseHomeLauncher(false);ProfileChanged();
            });
        }
        // The compact primary choices match the prototype; all other configured
        // engines remain available through the existing Search settings page.
        if(homeUndo.Count>0)Choice(L("Undo","撤销删除"),false,()=>{
            var (entry,i)=homeUndo.Pop();settings.HomeShortcuts.Insert(Math.Min(i,settings.HomeShortcuts.Count),entry);SaveSettings();
        });
        Choice(L("Done","完成"),true,()=>SetHomeEditing(false),primary:true);
    }
}
