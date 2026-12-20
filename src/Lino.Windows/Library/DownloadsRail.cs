using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows.Engine;

namespace Lino.Windows;

public partial class MainWindow
{
    private Border? downloadsRail;
    private TextBox downloadSearch = null!;
    private Grid downloadResults = null!;
    private ScrollViewer downloadScroll = null!;
    private TextBlock downloadFeedback = null!;
    private Button clearDownloads = null!;
    private const int DownloadPageSize=50;
    private readonly Dictionary<Guid, Action<DownloadEntry>> downloadStatusRows=[];
    private System.Windows.Controls.ContextMenu? downloadMenu;
    private readonly DispatcherTimer downloadRefresh = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly TranslateTransform downloadsSlide = new();
    private readonly TranslateTransform spacesSlide = new();
    private readonly ScaleTransform spacesScale = new();
    private List<DownloadEntry>? displayedDownloads;
    private Guid downloadSpace;
    private int downloadOffset;
    private bool downloadsOpen;
    private KeyboardNavigationMode oldTabNavigation, oldControlTabNavigation, oldDirectionalNavigation;

    private void AttachDownloadsRail()
    {
        if (privateMode) return;
        var grid = new Grid();
        foreach (var size in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1,GridUnitType.Star), GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = size });
        var header=new DockPanel{MinHeight=40,Margin=new Thickness(0,2,0,6)};
        clearDownloads=ToolWindow.Button(L("Clear history…","清除下载记录…"),ClearDownloadHistory);
        clearDownloads.Visibility=Visibility.Collapsed;DockPanel.SetDock(clearDownloads,Dock.Right);header.Children.Add(clearDownloads);
        var heading = Label(L("Downloads","下载"),20,"LinoTextPrimary");
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);
        heading.FontWeight=FontWeights.SemiBold;heading.VerticalAlignment=VerticalAlignment.Center;heading.Margin=new Thickness(2,0,0,0);
        header.Children.Add(heading);grid.Children.Add(header);
        downloadSearch = new TextBox { Padding = new Thickness(30,0,32,0), MinHeight=34,
            VerticalContentAlignment=VerticalAlignment.Center,ToolTip=L("Search files…","搜索下载文件…") };
        AutomationProperties.SetName(downloadSearch,(string)downloadSearch.ToolTip);
        var searchHint=Label((string)downloadSearch.ToolTip,12,"LinoTextSecondary");
        searchHint.Margin=new Thickness(31,0,32,0);searchHint.IsHitTestVisible=false;
        var searchGlyph=Glyph("Search",14,"LinoTextSecondary");searchGlyph.Margin=new Thickness(9,0,0,0);
        searchGlyph.HorizontalAlignment=HorizontalAlignment.Left;searchGlyph.IsHitTestVisible=false;
        var clearQuery=IconButton("Close",L("Clear search","清除搜索"),()=>{
            downloadSearch.Clear();downloadSearch.Focus();
        });
        clearQuery.Width=28;clearQuery.Height=28;clearQuery.MinHeight=0;
        clearQuery.Margin=new Thickness(0,0,3,0);clearQuery.HorizontalAlignment=HorizontalAlignment.Right;
        clearQuery.VerticalAlignment=VerticalAlignment.Center;clearQuery.Visibility=Visibility.Collapsed;
        var searchField=new Grid{Margin=new Thickness(2,0,3,12)};
        searchField.Children.Add(downloadSearch);searchField.Children.Add(searchGlyph);
        searchField.Children.Add(searchHint);searchField.Children.Add(clearQuery);
        Grid.SetRow(searchField,1);grid.Children.Add(searchField);
        downloadSearch.TextChanged += (_,_)=>{
            bool empty=downloadSearch.Text.Length==0;
            searchHint.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
            clearQuery.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            downloadOffset=0;
            if(downloadsOpen){RefreshDownloadsRail(true);downloadScroll.ScrollToHome();}
        };
        downloadResults=new Grid { Margin = new Thickness(0,3,0,0) };
        Grid.SetRow(downloadResults,2);grid.Children.Add(downloadResults);
        downloadScroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        var footer=new StackPanel { Margin=new Thickness(8,9,8,9) };
        downloadFeedback=Label("",11,"Secondary");
        downloadFeedback.TextWrapping=TextWrapping.Wrap;downloadFeedback.TextTrimming=TextTrimming.None;
        footer.Children.Add(downloadFeedback);
        var back=ToolWindow.Button(L("Spaces","空间"),()=>DismissDownloadsRail());
        back.Content=Inline("Back",L("Spaces","空间"),13,"LinoTextPrimary");
        AutomationProperties.SetName(back,L("Back to spaces","返回空间"));
        back.HorizontalAlignment = HorizontalAlignment.Left;
        footer.Children.Add(back);
        Grid.SetRow(footer,3);grid.Children.Add(footer);
        var border=new Border { Child=grid, Padding=new Thickness(12,8,10,0), ClipToBounds=true,RenderTransform=downloadsSlide };
        border.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceWindow");
        // Wrapper, rather than clipping ShellGrid itself, keeps card shadows outside the rail.
        var clip=new Grid { ClipToBounds=true, IsHitTestVisible=false };
        clip.Children.Add(border); border.Visibility=Visibility.Collapsed;
        Panel.SetZIndex(clip,2);
        RailPane.Children.Add(clip);
        var transform=new TransformGroup();transform.Children.Add(spacesScale);transform.Children.Add(spacesSlide);
        Rail.RenderTransformOrigin=new Point(.5,.5);Rail.RenderTransform=transform;
        downloadsRail=border;
        downloadRefresh.Tick+=(_,_)=>RefreshDownloadsRail();
        Closed+=(_,_)=>downloadRefresh.Stop();
        Rail.IsVisibleChanged+=(_,_)=>{if(!Rail.IsVisible && downloadsOpen) DismissDownloadsRail(moveFocus:false, immediate:true);};
    }

    private void OpenDownloadsRail()
    {
        if(downloadsRail==null || fullscreen) return;
        if(downloadsOpen){DismissDownloadsRail();return;}
        if(!settings.ShowSidebar&&!OpenFloatingRail(focus:true))return;
        downloadsOpen=true;
        downloadSpace=Space.Id;
        displayedDownloads=null;downloadOffset=0;
        downloadSearch.Clear();downloadFeedback.Text="";
        RefreshDownloadsRail(true);
        downloadsRail.Visibility=Visibility.Visible;
        ((UIElement)downloadsRail.Parent).IsHitTestVisible=true;
        Rail.IsHitTestVisible=false;
        oldTabNavigation=KeyboardNavigation.GetTabNavigation(Rail);
        oldControlTabNavigation=KeyboardNavigation.GetControlTabNavigation(Rail);
        oldDirectionalNavigation=KeyboardNavigation.GetDirectionalNavigation(Rail);
        KeyboardNavigation.SetTabNavigation(Rail,KeyboardNavigationMode.None);
        KeyboardNavigation.SetControlTabNavigation(Rail,KeyboardNavigationMode.None);
        KeyboardNavigation.SetDirectionalNavigation(Rail,KeyboardNavigationMode.None);
        downloadsSlide.X=(settings.SidebarRight?1:-1)*Math.Max(260,Rail.ActualWidth);
        AnimateDownloads(true,false);
        downloadRefresh.Start();
        downloadSearch.Focus();Keyboard.Focus(downloadSearch);
    }

    private bool DismissDownloadsRail(bool moveFocus=true, bool immediate=false)
    {
        if(!downloadsOpen || downloadsRail==null)return false;
        downloadsOpen=false;downloadRefresh.Stop();
        if(downloadMenu!=null)downloadMenu.IsOpen=false;downloadMenu=null;
        downloadStatusRows.Clear();
        ((UIElement)downloadsRail.Parent).IsHitTestVisible=false;
        Rail.IsHitTestVisible=true;
        KeyboardNavigation.SetTabNavigation(Rail,oldTabNavigation);
        KeyboardNavigation.SetControlTabNavigation(Rail,oldControlTabNavigation);
        KeyboardNavigation.SetDirectionalNavigation(Rail,oldDirectionalNavigation);
        if(moveFocus && DownloadsSlot.Children.OfType<Button>().FirstOrDefault() is {} button)
            button.Focus();
        AnimateDownloads(false,immediate);
        return true;
    }

    private void AnimateDownloads(bool open,bool immediate)
    {
        var rail=downloadsRail!;
        double width=Math.Max(260,Rail.ActualWidth);
        double hidden=(settings.SidebarRight?1:-1)*width;
        double push=-hidden*.07;
        if(immediate || !LinoMotion.Enabled)
        {
            rail.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            downloadsSlide.BeginAnimation(TranslateTransform.XProperty,null);downloadsSlide.X=open?0:hidden;
            Rail.BeginAnimation(OpacityProperty,null);Rail.Opacity=open?0:1;
            spacesSlide.BeginAnimation(TranslateTransform.XProperty,null);spacesSlide.X=open?push:0;
            spacesScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);spacesScale.ScaleX=open?.97:1;
            spacesScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);spacesScale.ScaleY=open?.97:1;
            return;
        }
        var duration=open?LinoMotion.PanelReveal:LinoMotion.PanelDismiss;
        void Apply(Animatable target,DependencyProperty property,double end,Action? finished=null)
        {
            // Start at the current effective value so an immediate reversal cannot flash.
            var from=(double)target.GetValue(property);
            target.BeginAnimation(property,null);
            target.SetValue(property,end);
            var animation=LinoMotion.Tween(from,end,duration);
            if(finished!=null) animation.Completed+=(_,_)=>finished();
            target.BeginAnimation(property,animation);
        }
        Apply(downloadsSlide,TranslateTransform.XProperty,open?0:hidden,()=>{
            if(!downloadsOpen)rail.Visibility=Visibility.Collapsed;
        });
        Apply(spacesSlide,TranslateTransform.XProperty,open?push:0);
        Apply(spacesScale,ScaleTransform.ScaleXProperty,open?.97:1);
        Apply(spacesScale,ScaleTransform.ScaleYProperty,open?.97:1);
        var from=Rail.Opacity;Rail.BeginAnimation(OpacityProperty,null);Rail.Opacity=open?0:1;
        Rail.BeginAnimation(OpacityProperty,LinoMotion.Tween(from,Rail.Opacity,duration));
    }

    private (TabSurface? Surface,DownloadControls Controls) LiveDownload(Guid id)
    {
        foreach(var window in Application.Current.Windows.OfType<MainWindow>().Where(w=>w.profile==profile&&!w.privateMode)) {
            var controls=window.Surface.GetDownloadControls(id);
            if(controls.CanCancel||controls.CanPause||controls.CanResume)return(window.Surface,controls);
        }
        return default;
    }

    private bool ConfirmDownloadMetadataRemoval(string title,string text)=>
        MessageBox.Show(this,text,title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    private void ClearDownloadHistory()
    {
        var target=downloadSpace;
        if(!downloadsOpen || !ConfirmDownloadMetadataRemoval(L("Clear download history","清除下载记录"),
            L("Remove all finished download entries from this Space? Downloaded files and active transfers are kept.",
                "移除此空间所有已结束的下载记录？下载文件与进行中的任务会保留。")))return;
        store.ForgetDownloadHistory(target);
        downloadOffset=0;RefreshDownloadsRail(true);downloadScroll.ScrollToHome();
    }

    private string DateHeading(DownloadDateGroup group)=>group switch {
        DownloadDateGroup.Today=>L("Today","今天"),DownloadDateGroup.Yesterday=>L("Yesterday","昨天"),
        DownloadDateGroup.ThisWeek=>L("This week","本周"),DownloadDateGroup.LastWeek=>L("Last week","上周"),
        DownloadDateGroup.TwoWeeks=>L("Two weeks ago","两周前"),DownloadDateGroup.LastMonth=>L("Last month","上个月"),
        DownloadDateGroup.TwoMonths=>L("Two months ago","两个月前"),DownloadDateGroup.ThreeMonths=>L("Three months ago","三个月前"),
        DownloadDateGroup.SixMonths=>L("Six months ago","半年前"),DownloadDateGroup.LastYear=>L("Last year","一年前"),
        _=>L("Older","更早")
    };

    private void RefreshDownloadsRail(bool force=false)
    {
        if(!downloadsOpen||!ready)return;
        if(downloadSpace!=Space.Id){DismissDownloadsRail(moveFocus:false);return;}
        var incoming=store.GetDownloads(downloadSpace,DownloadPageSize+1,downloadOffset,downloadSearch.Text.Trim());
        if(downloadOffset>0 && incoming.Count==0) {
            downloadOffset=Math.Max(0,downloadOffset-DownloadPageSize);RefreshDownloadsRail(true);return;
        }
        bool canClear=store.HasDownloadHistory(downloadSpace);
        clearDownloads.Visibility=canClear?Visibility.Visible:Visibility.Collapsed;
        if(!canClear&&clearDownloads.IsKeyboardFocused)downloadSearch.Focus();
        if(!force) {
            // Progress and time update in place, even with the row or its menu under keyboard focus.
            foreach(var entry in incoming)
                if(downloadStatusRows.TryGetValue(entry.Id,out var update))update(entry);
            if(downloadMenu?.IsOpen==true||downloadResults.IsKeyboardFocusWithin||
                displayedDownloads!=null&&displayedDownloads.Select(e=>(e.Id,e.State)).SequenceEqual(incoming.Select(e=>(e.Id,e.State))))return;
        }
        displayedDownloads=incoming;
        downloadStatusRows.Clear();downloadResults.Children.Clear();
        if(incoming.Count==0)
        {
            var centered=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12)};
            bool empty=string.IsNullOrWhiteSpace(downloadSearch.Text);
            if(empty){
                var glyph=Glyph("Downloads",34,"Secondary");glyph.HorizontalAlignment=HorizontalAlignment.Center;centered.Children.Add(glyph);
            }
            void EmptyText(string text,double size,string key)
            {
                var t=Label(text,size,key);t.TextAlignment=TextAlignment.Center;t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;
                t.Margin=new Thickness(0,9,0,0);centered.Children.Add(t);
            }
            if(empty) {
                EmptyText(L("No downloads","暂无下载"),14,"Ink");
                EmptyText(L("Files you download will appear here.","下载的文件会显示在这里。"),12,"Secondary");
            }
            else EmptyText(L($"No results for “{downloadSearch.Text.Trim()}”",$"没有与「{downloadSearch.Text.Trim()}」匹配的下载"),13,"Secondary");
            downloadResults.Children.Add(centered);return;
        }
        var list=new StackPanel();
        if(downloadOffset>0)list.Children.Add(ToolWindow.Button(L("‹  Newer downloads","‹  较新的下载"),()=>{
            downloadOffset-=DownloadPageSize;RefreshDownloadsRail(true);downloadScroll.ScrollToHome();
        }));
        var today=DateTime.Today;
        var weekStart=CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        foreach(var group in incoming.Take(DownloadPageSize).GroupBy(e=>e.State is "Paused" or "InProgress" or "Resumable"
                     ? -1 : (int)DownloadHistory.DateGroup(e.UpdatedAt.LocalDateTime,today,weekStart)).OrderBy(g=>g.Key))
        {
            var label=Label(group.Key<0?L("Active","进行中"):DateHeading((DownloadDateGroup)group.Key),12,"LinoTextSecondary");
            label.Margin=new Thickness(6,10,0,4);label.FontWeight=FontWeights.SemiBold;list.Children.Add(label);
            foreach(var item in group)list.Children.Add(DownloadRow(item));
        }
        if(incoming.Count>DownloadPageSize)
            list.Children.Add(ToolWindow.Button(L("Older downloads  ›","较早的下载  ›"),()=>{
                downloadOffset+=DownloadPageSize;RefreshDownloadsRail(true);downloadScroll.ScrollToHome();
            }));
        double y=downloadScroll.VerticalOffset;
        downloadScroll.Content=list;
        downloadResults.Children.Add(downloadScroll);
        downloadScroll.ScrollToVerticalOffset(y);
    }

    private string RelativeDownloadTime(DateTimeOffset time)
    {
        var ago=DateTimeOffset.Now-time;
        if(ago<TimeSpan.FromMinutes(1))return L("Just now","刚刚");
        if(ago<TimeSpan.FromHours(1))return L($"{(int)ago.TotalMinutes} min ago",$"{(int)ago.TotalMinutes} 分钟前");
        if(ago<TimeSpan.FromDays(1))return L($"{(int)ago.TotalHours} hr ago",$"{(int)ago.TotalHours} 小时前");
        if(ago<TimeSpan.FromDays(7))return L($"{(int)ago.TotalDays} d ago",$"{(int)ago.TotalDays} 天前");
        return time.LocalDateTime.ToString("d",CultureInfo.CurrentCulture);
    }

    private FrameworkElement DownloadRow(DownloadEntry item)
    {
        string name=DownloadHistory.FileName(item.Path);
        var source=Uri.TryCreate(item.Url,UriKind.Absolute,out var u)&&u.Scheme is "http" or "https"?u.IdnHost:"";
        if(source.StartsWith("www.",StringComparison.OrdinalIgnoreCase))source=source[4..];
        if(name.Length==0)name=source.Length>0?source:L("Downloaded file","下载文件");
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(40)});
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(24)});
        var icon=new Image{Width=32,Height=32,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
        var fallback=Glyph("Downloads",20,"Secondary");var iconCell=new Grid{Width=32};
        iconCell.Children.Add(fallback);iconCell.Children.Add(icon);layout.Children.Add(iconCell);
        async void LoadIcon(object sender,RoutedEventArgs e){
            icon.Loaded-=LoadIcon;
            if(await DownloadFileActions.IconFor(name) is {} native){icon.Source=native;fallback.Visibility=Visibility.Hidden;}
        }
        icon.Loaded+=LoadIcon;
        var data=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var title=Label(name,12);title.FontWeight=FontWeights.Medium;
        title.ToolTip=name;data.Children.Add(title);
        var state=Label("",11,"LinoTextSecondary");data.Children.Add(state);
        var progress=new ProgressBar{Height=3,Margin=new Thickness(0,3,0,0),Minimum=0,Maximum=1};
        progress.SetResourceReference(Control.ForegroundProperty,"Accent");
        AutomationProperties.SetName(progress,L("Download progress","下载进度"));data.Children.Add(progress);
        DownloadEntry latest=item;
        void UpdateStatus(DownloadEntry current)
        {
            latest=current;
            var live=LiveDownload(current.Id);
            string received=DownloadHistory.FormatBytes(current.BytesReceived);
            string size=current.TotalBytes is >0?received+" / "+DownloadHistory.FormatBytes(current.TotalBytes.Value):received;
            string status=current.State switch {
                "InProgress" when live.Controls.CanPause=>size+(current.TotalBytes is >0?$" · {DownloadHistory.Fraction(current.BytesReceived,current.TotalBytes):P0}":""),
                "Paused" when live.Controls.CanCancel=>L("Paused","已暂停")+" · "+size,
                "Resumable" when live.Controls.CanResume=>L("Can resume","可继续")+" · "+size,
                "Completed"=>RelativeDownloadTime(current.UpdatedAt)+" · "+received,
                "Canceled"=>L("Canceled","已取消"),_=>L("Interrupted","已中断")
            };
            if(live.Surface?.GetDownloadEstimate(current.Id) is {} end) {
                var remaining=end-DateTimeOffset.Now;
                if(remaining.TotalSeconds is >0 and <86400)
                    status+=" · "+(remaining.TotalSeconds<60?L($"{Math.Ceiling(remaining.TotalSeconds)}s left",$"剩 {Math.Ceiling(remaining.TotalSeconds)} 秒"):
                        L($"{Math.Ceiling(remaining.TotalMinutes)} min left",$"剩 {Math.Ceiling(remaining.TotalMinutes)} 分钟"));
            }
            state.Text=(source.Length>0?source+" · ":"")+status;
            state.ToolTip=state.Text;
            progress.Visibility=live.Controls.CanPause?Visibility.Visible:Visibility.Collapsed;
            progress.IsIndeterminate=current.TotalBytes is null or <=0;
            progress.Value=DownloadHistory.Fraction(current.BytesReceived,current.TotalBytes);
        }
        downloadStatusRows[item.Id]=UpdateStatus;UpdateStatus(item);
        Grid.SetColumn(data,1);layout.Children.Add(data);

        var row=ToolWindow.Box(layout,8);row.Background=Brushes.Transparent;
        row.Margin=new Thickness(0,0,2,0);
        var menu=new System.Windows.Controls.ContextMenu();
        menu.Opened+=(_,_)=>{
            downloadMenu=menu;menu.Items.Clear();
            var current=LiveDownload(item.Id);
            void MenuAction(string name,Action run){var entry=new MenuItem{Header=name};entry.Click+=(_,_)=>run();menu.Items.Add(entry);}
            void Transfer(bool enabled,string title,DownloadAction action)
            {
                if(!enabled)return;
                MenuAction(title,()=>{
                    if(action==DownloadAction.Cancel && MessageBox.Show(this,L("Cancel this download?","取消此下载？"),L("Downloads","下载"),
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    var active=LiveDownload(item.Id).Surface;
                    downloadFeedback.Text=active?.TryDownloadAction(item.Id,action)==true?"":L("This download is no longer active.","此下载已不在运行。");
                    UpdateStatus(latest);
                });
            }
            Transfer(current.Controls.CanPause,L("Pause download","暂停下载"),DownloadAction.Pause);
            Transfer(current.Controls.CanResume,L("Resume download","继续下载"),DownloadAction.Resume);
            Transfer(current.Controls.CanCancel,L("Cancel download…","取消下载…"),DownloadAction.Cancel);
            if(latest.State=="Completed"&&latest.Path.Length>0) {
                MenuAction(L("Show in File Explorer","在文件资源管理器中显示"),()=>{
                    downloadFeedback.Text=DownloadFileActions.Reveal(latest.Path)?"":L("The downloaded file could not be located.","无法定位下载文件。");
                });
                MenuAction(L("Copy file path","复制文件路径"),()=>{
                    if(DownloadFileActions.LocalFilePath(latest.Path) is not {} path)return;
                    try { Clipboard.SetText(path);downloadFeedback.Text=L("Path copied.","已复制路径。"); }
                    catch(ExternalException) { downloadFeedback.Text=L("The clipboard could not be opened.","无法打开剪贴板。"); }
                });
            }
            if(current.Surface==null && latest.State is "Completed" or "Canceled" or "Interrupted") {
                if(menu.Items.Count>0)menu.Items.Add(new Separator());
                MenuAction(L("Remove from Lino…","从 Lino 移除…"),()=>{
                    if(!ConfirmDownloadMetadataRemoval(L("Remove download entry","移除下载记录"),
                        L($"Remove “{name}” from Lino? The downloaded file is kept.",$"从 Lino 移除「{name}」？下载文件会保留。")))return;
                    if(LiveDownload(item.Id).Surface!=null)return;
                    store.ForgetDownloadHistory(item.SpaceId,item.Id);
                    RefreshDownloadsRail(true);downloadSearch.Focus();
                });
            }
            if(menu.Items.Count==0)menu.Items.Add(new MenuItem{Header=L("No actions available","暂无可用操作"),IsEnabled=false});
        };
        menu.Closed+=(_,_)=>{if(downloadMenu==menu)downloadMenu=null;};
        row.ContextMenu=menu;
        var more=IconButton("More",L($"Actions for {name}",$"「{name}」的操作"),()=>{menu.PlacementTarget=row;menu.IsOpen=true;});
        more.Opacity=0;more.IsHitTestVisible=false;more.Width=24;more.Height=24;more.MinHeight=0;
        void Hover()
        {
            bool shown=row.IsMouseOver||row.IsKeyboardFocusWithin||menu.IsOpen;
            LinoMotion.FadeTo(more,shown?1:0);more.IsHitTestVisible=shown;
            if(shown)row.SetResourceReference(Border.BackgroundProperty,"LinoStateHover");else row.Background=Brushes.Transparent;
        }
        row.MouseEnter+=(_,_)=>Hover();row.MouseLeave+=(_,_)=>Hover();row.IsKeyboardFocusWithinChanged+=(_,_)=>Hover();
        menu.Opened+=(_,_)=>Hover();menu.Closed+=(_,_)=>Hover();
        Grid.SetColumn(more,2);layout.Children.Add(more);return row;
    }
}
