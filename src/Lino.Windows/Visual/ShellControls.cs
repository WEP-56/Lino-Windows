using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
using System.IO;
using Lino.Core;
namespace Lino.Windows;

public partial class MainWindow
{
    private Guid? lastActiveIndicator;
    private bool animateTabIndicator;
    internal static TextBlock Label(string text,double size=13,string key="Ink")
    {
        var t=new TextBlock{Text=text,FontSize=size,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};t.SetResourceReference(TextBlock.ForegroundProperty,key);return t;
    }
    internal static FluentShellIcon Glyph(string icon,double size=20,string key="LinoTextPrimary")
        =>new(icon,size,key);
    internal static Button IconButton(string icon,string tip,Action action){
        var b=new Button{Content=Glyph(icon,20),ToolTip=tip,Width=32,Height=32,Padding=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};
        b.SetResourceReference(StyleProperty,"ChromeButton");
        AutomationProperties.SetName(b,tip); b.Click+=(_,_)=>action(); return b;
    }
    private static Grid Inline(string icon,string text,double size,string brush="Ink")
    {
        var g=new Grid();g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});g.ColumnDefinitions.Add(new ColumnDefinition());var i=Glyph(icon,20,brush);i.Margin=new Thickness(0,0,8,0);g.Children.Add(i);
        var l=Label(text,size,brush);Grid.SetColumn(l,1);g.Children.Add(l);return g;
    }
    private static void AddMenu(ContextMenu m,string text,Action act,bool enabled=true) {
        var i=new MenuItem{Header=text,IsEnabled=enabled}; i.Click+=(_,_)=>act();m.Items.Add(i);
    }
    private static Border Rounded(FrameworkElement child,string brush,double radius=10){
        var b=new Border{Child=child,CornerRadius=new CornerRadius(radius)};b.SetResourceReference(Border.BackgroundProperty,brush);return b;
    }
    private FrameworkElement DropHint(TabKind kind)
    {
        bool fav=kind==TabKind.Favorite;
        // Use a quiet Settings-style empty row: label + hint, aligned to the
        // tab icons below. Only a valid drag paints the drop-target outline.
        var column=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var title=Label(fav?L("Favorites","收藏"):L("Pinned tabs","固定标签页"),13,"LinoTextPrimary");
        title.FontWeight=FontWeights.SemiBold;
        column.Children.Add(title);
        var hint=Label(fav?L("Drag a tab here to add it","拖入标签页以添加收藏")
            :L("Drag a tab here to pin it","拖入标签页以固定"),12,"LinoTextSecondary");
        hint.Margin=new Thickness(0,2,0,0);
        column.Children.Add(hint);
        var row=new DockPanel{Margin=new Thickness(12,0,8,0),LastChildFill=true};
        var icon=Glyph(fav?"Star":"Pin",16,"LinoTextSecondary");
        icon.Margin=new Thickness(0,0,8,0);
        DockPanel.SetDock(icon,Dock.Left);
        row.Children.Add(icon);row.Children.Add(column);
        var grid=new Grid{Height=48,Background=Brushes.Transparent};
        var wash=Rounded(row,"LinoStateHover",4);
        wash.IsHitTestVisible=false;
        wash.Background=Brushes.Transparent;
        grid.Children.Add(wash);
        var stroke=new Rectangle{RadiusX=4,RadiusY=4,StrokeThickness=1,
            StrokeDashArray=new DoubleCollection{4,4},IsHitTestVisible=false,Visibility=Visibility.Collapsed};
        stroke.SetResourceReference(Shape.StrokeProperty,"LinoAccent");grid.Children.Add(stroke);
        void Highlight(bool active){
            stroke.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            if(active)wash.SetResourceReference(Border.BackgroundProperty,"LinoStateHover");
            else wash.Background=Brushes.Transparent;
        }
        grid.PreviewDragOver+=(_,e)=>Highlight(e.Data.GetDataPresent(DragFormat));
        grid.PreviewDragLeave+=(_,_)=>Highlight(false);
        grid.PreviewDrop+=(_,_)=>Highlight(false);
        return grid;
    }

    private const string DragFormat="LinoBrowser.Tab.Private";
    private Point dragOrigin;
    private readonly Dictionary<Guid,ImageSource> icons=new();
    private readonly Dictionary<Guid,(bool Playing,bool Muted)> audio=new();
    private void ReceiveIcon(string id,byte[] png){
        if(!ready||!Guid.TryParse(id,out var key))return;
        if(png.Length==0)icons.Remove(key);
        else try{
            using var stream=new MemoryStream(png,false);var bmp=new BitmapImage();bmp.BeginInit();bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.DecodePixelWidth=32;bmp.StreamSource=stream;bmp.EndInit();bmp.Freeze();icons[key]=bmp;
        } catch(Exception ex) when(ex is IOException or FormatException or NotSupportedException or ArgumentException){icons.Remove(key);}
        UpdateMediaThumbnailFallback(id);
        if(Space.Tabs.Any(t=>t.Id==key))QueueRender();
    }
    private FrameworkElement SiteIcon(TabState t,double size,string key="Ink")=>icons.TryGetValue(t.Id,out var image)?new Image{Source=image,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}:Glyph("Globe",size,key);
    private FrameworkElement TabRow(TabState t,bool tile)
    {
        bool selected=Active==t;
        var info=LocalDetails(t);
        var g=new Grid{Height=tile?48:36,Margin=tile?new Thickness(2):new Thickness(0,1,0,1)};
        var item=new Button{HorizontalContentAlignment=tile?HorizontalAlignment.Center:HorizontalAlignment.Stretch,
            Padding=new Thickness(10,0,tile?10:(audio.ContainsKey(t.Id)?48:28),0),ToolTip=info.Title+"\n"+info.Url};
        item.SetResourceReference(StyleProperty,"ChromeButton");
        if(tile)item.Content=SiteIcon(t,20);
        else
        {
            var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon=SiteIcon(t,16);icon.Margin=new Thickness(0,0,8,0);row.Children.Add(icon);
            var label=Label(info.Title,13,"LinoTextPrimary");
            if(selected)label.FontWeight=FontWeights.SemiBold;
            Grid.SetColumn(label,1);row.Children.Add(label);item.Content=row;
        }
        AutomationProperties.SetName(item,info.Title);
        if(selected||tile)item.SetResourceReference(BackgroundProperty,"LinoStateHover");
        item.Click+=(_,_)=>SelectTab(t);item.PreviewMouseLeftButtonDown+=(_,e)=>dragOrigin=e.GetPosition(item);
        item.PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed)return;var here=e.GetPosition(item);
            if(Math.Abs(here.X-dragOrigin.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(here.Y-dragOrigin.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            DragDrop.DoDragDrop(item,new DataObject(DragFormat,t.Id.ToString()),DragDropEffects.Move);
        };
        item.PreviewMouseDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;CloseTab(t);}};
        item.ContextMenu=TabMenu(t);g.Children.Add(item);
        if(selected)
        {
            var indicator=new Border{Width=3,Height=16,CornerRadius=new CornerRadius(1.5),
                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,0,0),IsHitTestVisible=false};
            indicator.SetResourceReference(Border.BackgroundProperty,"LinoAccent");
            g.Children.Add(indicator);
            if(animateTabIndicator&&LinoMotion.Enabled)
            {
                var scale=new ScaleTransform(1,1);
                indicator.RenderTransformOrigin=new Point(.5,.5);indicator.RenderTransform=scale;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,LinoMotion.Tween(.4,1,167));
            }
        }
        if(!tile){
            var close=IconButton("Close",L("Close tab","关闭标签页"),()=>CloseTab(t));
            close.Content=Glyph("Close",12,"LinoTextSecondary");close.Width=24;close.Height=24;close.MinHeight=0;
            close.HorizontalAlignment=HorizontalAlignment.Right;close.Margin=new Thickness(0,0,2,0);
            close.Opacity=0;close.IsHitTestVisible=false;
            void ShowClose(){
                bool show=g.IsMouseOver||g.IsKeyboardFocusWithin;
                close.IsHitTestVisible=show;
                LinoMotion.FadeTo(close,show?1:0);
            }
            g.MouseEnter+=(_,_)=>ShowClose();g.MouseLeave+=(_,_)=>ShowClose();
            g.IsKeyboardFocusWithinChanged+=(_,_)=>ShowClose();g.Children.Add(close);
        }
        if(audio.TryGetValue(t.Id,out var sound)){
            var mute=IconButton(sound.Muted?"Mute":"Sound",sound.Muted?L("Unmute tab","取消静音"):L("Mute tab","静音标签"),()=>Surface.SetMuted(t.Id.ToString(),!sound.Muted));
            mute.Width=20;mute.Height=20;mute.MinHeight=0;mute.Padding=new Thickness(0);mute.HorizontalAlignment=HorizontalAlignment.Right;mute.VerticalAlignment=tile?VerticalAlignment.Bottom:VerticalAlignment.Center;mute.Margin=new Thickness(0,0,tile?1:25,0);g.Children.Add(mute);
        }
        WireDrop(g,t.Kind,t.Id);return g;
    }
    // An old flyout can outlive the latch or its original tab. In a held
    // window, only a live tab in the exact writable managed Space may mutate.
    private bool CanActOnShellTab(TabState tab) =>
        !HasManagedPersistentLatch || Space.Tabs.Any(candidate=>ReferenceEquals(candidate,tab)) && CanWriteWindowSpace(Space.Id);

    private ContextMenu TabMenu(TabState t){
        var m=new ContextMenu();
        if(audio.TryGetValue(t.Id,out var sound))AddMenu(m,sound.Muted?L("Unmute","取消静音"):L("Mute","静音"),()=>Surface.SetMuted(t.Id.ToString(),!sound.Muted));
        if(!privateMode)AddMenu(m,t.Kind==TabKind.Pinned?L("Unpin tab","取消固定"):L("Pin tab","固定标签页"),()=>{if(CanActOnShellTab(t))SetKind(t,t.Kind==TabKind.Pinned?TabKind.Normal:TabKind.Pinned);});
        if(!privateMode)AddMenu(m,t.Kind==TabKind.Favorite?L("Remove from favorites","移出收藏"):L("Add to favorites","加入收藏"),()=>{if(CanActOnShellTab(t))SetKind(t,t.Kind==TabKind.Favorite?TabKind.Normal:TabKind.Favorite);});
        if(t.Kind!=TabKind.Normal&&t.SavedUrl is {} original&&original!=t.Url)AddMenu(m,L("Restore original address","恢复原始网址"),()=>{if(!CanActOnShellTab(t))return;SelectTab(t);Surface.Navigate(original);});
        if(!privateMode)AddMenu(m,L("Bookmark page","添加书签"),()=>{
            if(!CanActOnShellTab(t))return;
            store.AddBookmark(Space.Id,t.Url,DisplayTitle(t));DrawShortcuts();
        },IsWebUrl(t.Url));
        AddMenu(m,L("Duplicate tab","复制标签页"),()=>{if(CanActOnShellTab(t))OpenUrl(t.Url);});
        if(!HasManagedPersistentLatch&&session.Spaces.Count>1){var move=new MenuItem{Header=L("Move to Space","移至空间")};foreach(var dest in session.Spaces.Where(x=>x.Id!=Space.Id)){var s=new MenuItem{Header=dest.Icon+"  "+dest.Name};s.Click+=(_,_)=>MoveTab(t,dest);move.Items.Add(s);}m.Items.Add(move);}
        m.Items.Add(new Separator());AddMenu(m,L("Close tab","关闭标签页"),()=>CloseTab(t));return m;
    }
    private void WireDrop(FrameworkElement element,TabKind kind,Guid? before=null){
        // Reusable sections are re-rendered; avoid accumulating handlers. Row elements are transient.
        if(element.AllowDrop)return;
        element.AllowDrop=true;
        bool CanDropHere() => !HasManagedPersistentLatch || CanWriteWindowSpace(Space.Id) &&
            (before is not { } target || Space.Tabs.Any(tab=>tab.Id==target));
        element.DragOver+=(_,e)=>{e.Effects=CanDropHere()&&e.Data.GetDataPresent(DragFormat)&&e.Data.GetData(DragFormat) is string?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
        element.Drop+=(_,e)=>{
            if(!CanDropHere()){e.Effects=DragDropEffects.None;e.Handled=true;return;}
            if(e.Data.GetData(DragFormat) is not string raw||!Guid.TryParse(raw,out var id)||Space.Tabs.FirstOrDefault(x=>x.Id==id) is not {} t)return;
            e.Handled=true; if(before==id)return;t.Kind=kind;t.SavedUrl=kind==TabKind.Normal?null:t.SavedUrl??t.Url;Space.Tabs.Remove(t);int index=before.HasValue?Space.Tabs.FindIndex(x=>x.Id==before.Value):0;Space.Tabs.Insert(Math.Max(0,index),t);ProfileChanged();
        };
    }
    private void DrawShortcuts(){
        if(Active!=null)return;
        ShortcutTiles.Children.Clear();if(ExcludesPublicIntegrations)return;
        foreach(var entry in settings.HomeShortcuts){
            var tile=Shortcut("Globe",entry.Title,()=>OpenUrl(entry.Url));
            var m=new ContextMenu();AddMenu(m,L("Remove shortcut","移除快捷方式"),()=>{if(HasManagedPersistentLatch)return;settings.HomeShortcuts.Remove(entry);SaveSettings();});tile.ContextMenu=m;tile.ToolTip=entry.Url;ShortcutTiles.Children.Add(tile);
        }
        ShortcutTiles.Children.Add(Shortcut("Add",L("Add Shortcut","添加快捷方式"),AddShortcut));
    }
    private Button Shortcut(string icon,string label,Action run){
        var col=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var badge=Rounded(Glyph(icon,20,"LinoTextPrimary"),"LinoStateHover",4);
        badge.Width=36;badge.Height=36;badge.HorizontalAlignment=HorizontalAlignment.Center;col.Children.Add(badge);
        var name=Label(label,12,"LinoTextSecondary");name.Margin=new Thickness(4,6,4,0);
        name.TextAlignment=TextAlignment.Center;col.Children.Add(name);
        var b=new Button{Content=col,Width=104,Height=64,Margin=new Thickness(4,0,4,4),Padding=new Thickness(0),
            HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        b.SetResourceReference(StyleProperty,"ChromeButton");
        AutomationProperties.SetName(b,label);b.Click+=(_,_)=>run();return b;
    }

    private void AddShortcut(){
        if(HasManagedPersistentLatch)return;
        var result=EditFields(L("Add Shortcut","添加快捷方式"),(L("Name","名称"),""),(L("Website address","网站地址"),""));
        if(result==null||HasManagedPersistentLatch)return;
        var u=AddressBar.Resolve(result[1]);if(u==null||!Uri.TryCreate(result[1].Contains("://")?result[1]:"https://"+result[1],UriKind.Absolute,out var link)||link.Scheme is not ("http" or "https")||string.IsNullOrWhiteSpace(link.Host)||link.UserInfo.Length!=0||link!=u){LinoContentDialog.Notice(this,L("Invalid shortcut address","快捷方式地址无效"),L("Enter an HTTP or HTTPS address.","请输入 HTTP 或 HTTPS 地址。"));return;}
        settings.HomeShortcuts.Add(new HomeShortcut{Url=link.AbsoluteUri,Title=string.IsNullOrWhiteSpace(result[0])?link.Host:result[0].Trim()});SaveSettings();
    }
    private void SpaceEditor(SpaceState? s){
        if(HasManagedPersistentLatch || SpaceEditDialog.Show(this,s) is not {} value || HasManagedPersistentLatch)return;
        bool create=s==null; s??=new SpaceState{Id=Guid.NewGuid()};
        s.Name=value.Name;s.Icon=value.Icon;
        if(create){session.Spaces.Add(s);store.SaveSession(session);}
        ProfileChanged();SwitchSpace(s);
    }
    private string[]? EditFields(string title,params (string Label,string Value)[] fields){
        var w=new Window{Title=title,Owner=this,Width=390,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var body=new StackPanel{Margin=new Thickness(20)};var boxes=new List<TextBox>();
        var heading=Label(title,20);heading.FontWeight=FontWeights.SemiBold;heading.Margin=new Thickness(0,0,0,14);body.Children.Add(heading);
        foreach(var (label,value) in fields){var l=Label(label,12,"Secondary");l.Margin=new Thickness(0,6,0,4);body.Children.Add(l);var input=new TextBox{Text=value,Padding=new Thickness(8,6,8,6)};AutomationProperties.SetName(input,label);boxes.Add(input);body.Children.Add(input);}
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};var cancel=new Button{Content=L("Cancel","取消"),IsCancel=true,Padding=new Thickness(11,5,11,5)};var ok=new Button{Content=L("Save","保存"),IsDefault=true,Margin=new Thickness(8,0,0,0),Padding=new Thickness(13,5,13,5)};ok.SetResourceReference(BackgroundProperty,"Selected");ok.Click+=(_,_)=>w.DialogResult=true;actions.Children.Add(cancel);actions.Children.Add(ok);body.Children.Add(actions);w.Content=body;
        w.Loaded+=(_,_)=>{boxes[0].Focus();boxes[0].SelectAll();};return w.ShowDialog()==true?boxes.Select(b=>b.Text).ToArray():null;
    }
}
