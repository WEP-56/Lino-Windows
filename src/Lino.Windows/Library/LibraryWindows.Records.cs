using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lino.Core;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;

internal static partial class LibraryWindows
{
    internal static void Show(MainWindow owner, BrowserStore store, Guid spaceId, string section, Action<string> openUrl)
    {
        const int pageSize=30;
        string history=L("History","历史记录"), bookmarks=L("Bookmarks","书签");
        var w = new ToolWindow(owner,L("Library","资料库"));
        var selected=section=="Bookmarks"?"Bookmarks":"History";int offset=0;
        var rows=new StackPanel();
        var scroll=Scroller(rows);
        var input=Entry(L("Search by title or URL","按标题或网址搜索"),"");
        var bar=new WrapPanel();
        var pageText=Label("",12,muted:true);
        Button prev=null!, next=null!; prev=Button(L("Previous","上一页"),()=>{offset=Math.Max(0,offset-pageSize);Load();scroll.ScrollToHome();});
        next=Button(L("Next","下一页"),()=>{offset+=pageSize;Load();scroll.ScrollToHome();});
        var debounce=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(150) };
        debounce.Tick+=(_,_)=>{debounce.Stop();Load();};
        input.TextChanged+=(_,_)=>{offset=0;debounce.Stop();debounce.Start();};
        w.Closed+=(_,_)=>debounce.Stop();
        void Row(string title,string subtitle,string info, Action open, Action remove)
        {
            var more=Button(L("Remove","移除"),remove);more.VerticalAlignment=VerticalAlignment.Center;
            var text=new StackPanel();
            var main=Label(string.IsNullOrEmpty(title)?subtitle:title,14,true); main.TextWrapping=TextWrapping.NoWrap;main.TextTrimming=TextTrimming.CharacterEllipsis;
            text.Children.Add(main);
            var sub=Label(subtitle,12,muted:true);sub.TextWrapping=TextWrapping.NoWrap;sub.TextTrimming=TextTrimming.CharacterEllipsis; sub.ToolTip=subtitle; text.Children.Add(sub);
            if(info.Length!=0)text.Children.Add(Label(info,11,muted:true));
            var b=Button(main.Text,open);b.Content=text;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(7);
            b.Background=System.Windows.Media.Brushes.Transparent; b.BorderThickness=new Thickness(0);
            rows.Children.Add(SettingsCard(b,more));
        }
        void Load()
        {
            rows.Children.Clear();
            var skip=offset;int count;
            if(selected=="History") {
                var entries=store.GetHistory(spaceId,input.Text,pageSize+1,skip); count=entries.Count;
                foreach(var e in entries.Take(pageSize)) Row(e.Title,e.Url,e.LastVisited.ToLocalTime().ToString("g")+"  ·  "+L($"{e.VisitCount} visits",$"{e.VisitCount} 次访问"),
                    ()=>{ w.Close();openUrl(e.Url); },()=>{store.RemoveHistory(spaceId,e.Url);Load();});
            } else {
                var entries=store.GetBookmarks(spaceId,input.Text,pageSize+1,skip);count=entries.Count;
                foreach(var e in entries.Take(pageSize)) Row(e.Title,e.Url,e.AddedAt.ToLocalTime().ToString("g"),
                    ()=>{w.Close();openUrl(e.Url);},()=>{store.RemoveBookmark(spaceId,e.Url);Load();});
            }
            if(count==0 && offset!=0) {offset-=pageSize;Load();return;}
            if(count==0) {
                var empty=Label(input.Text.Length!=0?L("No matching entries.","没有匹配项。"):
                    selected=="History"?L("Pages visited in this Space will appear here.","此空间访问过的页面将显示在这里。"):
                    L("Bookmark a page from the browser menu or import a bookmarks file.","从浏览器菜单收藏网页，或导入书签文件。"),14,muted:true);
                var emptyState=new StackPanel{Margin=new Thickness(12,28,12,30)};
                var glyph=MainWindow.Glyph(input.Text.Length!=0?"Search":selected=="History"?"History":"Bookmark",24,"LinoTextSecondary");
                glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.Margin=new Thickness(0,0,0,10);
                empty.TextAlignment=TextAlignment.Center;empty.HorizontalAlignment=HorizontalAlignment.Center;
                emptyState.Children.Add(glyph);emptyState.Children.Add(empty);rows.Children.Add(emptyState);
            }
            prev.IsEnabled=offset>0;next.IsEnabled=count>pageSize;
            pageText.Text=count==0?"":$"{offset+1}–{offset+Math.Min(count,pageSize)}";
        }
        void Draw(string key)
        {
            debounce.Stop();selected=key;offset=0;input.Text="";debounce.Stop();bar.Children.Clear();
            var name=key=="History"?history:bookmarks;
            w.Section(name,key=="History"?L("Recently visited pages in this Space.","此空间最近浏览的页面。"):
                L("Saved pages in this Space.","此空间保存的页面。"));
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);
            // Reparent the query field before switching Library sections.
            if(input.Parent is Panel parent)parent.Children.Remove(input);
            input.ToolTip=L("Search by title or URL","按标题或网址搜索");
            var inputLabel=Label((string)input.ToolTip,12,muted:true);inputLabel.Margin=new Thickness(0,0,0,6);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(input,inputLabel);
            header.Children.Add(inputLabel);header.Children.Add(input);
            if(bar.Parent is Panel old)old.Children.Remove(bar);bar.Margin=new Thickness(0,8,0,12);header.Children.Add(bar);
            if(key=="History")bar.Children.Add(Button(L("Clear history…","清除历史记录…"),()=>{
                if(MessageBox.Show(w,L("Clear all browsing history in this Space? This cannot be undone.","清除此空间全部浏览历史？此操作无法撤销。"),history,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){store.ClearHistory(spaceId);offset=0;Load();}
            }));
            if(key=="History") {
                var import=new Button { Content=L("Import history…","导入历史记录…"), Padding=new Thickness(10,5,10,5) };
                import.Click+=async (_,_)=>{
                    var path=BrowserImportDialogs.Pick(w,history:true,L("Choose a copy of Chromium History or Firefox places.sqlite","选择 Chromium History 或 Firefox places.sqlite 的副本"));
                    if(path==null)return;
                    import.IsEnabled=false;w.IsEnabled=false; w.Cursor=Cursors.Wait;
                    try {
                        var n=await Task.Run(()=>store.ImportHistory(spaceId,path));
                        if(!w.IsVisible)return;
                        input.Clear();offset=0;Load();
                        MessageBox.Show(w,L($"Imported or updated {n} history entries in this Space.",$"已向此空间导入或更新 {n} 条历史记录。"),history);
                    } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException) {
                        if(w.IsVisible)MessageBox.Show(w,ex.Message,history,MessageBoxButton.OK,MessageBoxImage.Warning);
                    } finally {w.IsEnabled=true;w.Cursor=null;import.IsEnabled=true;}
                }; bar.Children.Add(import);
            }
            if(key=="Bookmarks")
            {
                void ImportBookmarks(bool asPins)
                {
                    var caption=asPins?L("Import into sidebar","导入到侧栏"):L("Import browser bookmarks","导入浏览器书签");
                    var path=BrowserImportDialogs.Pick(w,history:false,caption);
                    if(path==null)return;
                    try {
                        if(asPins) {
                            if(BrowserImportDialogs.KeepSidebarFavorites(w) is not {} keep)return;
                            int count=owner.ImportSidebarTabs(spaceId,path,keep);
                            MessageBox.Show(w,L($"Imported {count} sidebar tabs into this Space. They will load when opened.",$"已向此空间导入 {count} 个侧栏标签，打开后才会加载。"),caption);
                        } else {
                            int count=store.ImportBookmarks(spaceId,path);
                            input.Clear();offset=0;Load();
                            MessageBox.Show(w,L($"Imported {count} new bookmarks into this Space.",$"已向此空间导入 {count} 个新书签。"),caption);
                        }
                    } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or BrowserStateConflictException) {
                        MessageBox.Show(w,ex.Message,caption,MessageBoxButton.OK,MessageBoxImage.Warning);
                    }
                }
                bar.Children.Add(Button(L("Import bookmarks…","导入书签…"),()=>ImportBookmarks(false)));
                bar.Children.Add(Button(L("Import into sidebar…","导入到侧栏…"),()=>ImportBookmarks(true)));
            }
            foreach(var button in bar.Children.OfType<Button>())
            {
                button.MinHeight=32;
                button.Margin=new Thickness(0,0,6,0);
            }
            w.Body.Children.Add(header);
            var foot=new DockPanel { Margin=new Thickness(0,8,0,0) };var nav=new StackPanel {Orientation=Orientation.Horizontal};
            foreach(var b in new[]{prev,next}) {if(b.Parent is Panel par)par.Children.Remove(b);b.Margin=new Thickness(6,0,0,0);nav.Children.Add(b);}
            DockPanel.SetDock(nav,Dock.Right);foot.Children.Add(nav);if(pageText.Parent is Panel prior)prior.Children.Remove(pageText);
            pageText.VerticalAlignment=VerticalAlignment.Center;foot.Children.Add(pageText);DockPanel.SetDock(foot,Dock.Bottom);w.Body.Children.Add(foot);
            w.Body.Children.Add(scroll);scroll.ScrollToHome();Load();
        }
        w.AddSection(history,"History",()=>Draw("History"));w.AddSection(bookmarks,"Bookmark",()=>Draw("Bookmarks"));
        Draw(selected);w.ShowDialog();
    }
}
