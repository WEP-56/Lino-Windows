using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lino.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    // Never trust a serialized Guid or a tab URL supplied by another process
    // as a move. Only the active in-process gesture may transfer a live row.
    private const string DragFormat="LinoBrowser.Tab.Private";
    private sealed record TabDrag(MainWindow Source,Guid Space,TabState Tab,string Token)
    {
        public bool Moved { get; set; }
    }
    private static TabDrag? activeTabDrag;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,object> dropTargets=new();

    private IEnumerable<TabState> VisibleTabs(SpaceState space) => profile.Windows.VisibleTabs(cursor,space);

    private bool CanDragTab(TabState tab) => ready && !videoFullscreen &&
        CanWriteWindowSpace(Space.Id) && Space.Tabs.Any(t=>ReferenceEquals(t,tab)) &&
        profile.Windows.CanAccess(cursor,Space.Id,tab.Id);

    private void BindTabDrag(Button row,TabState tab)
    {
        Point? start=null;
        row.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(row);
        row.PreviewMouseLeftButtonUp+=(_,_)=>start=null;
        row.PreviewMouseMove+=(_,e)=>
        {
            if(e.LeftButton!=MouseButtonState.Pressed){start=null;return;}
            if(start is not { } origin||activeTabDrag!=null||!CanDragTab(tab))return;
            var here=e.GetPosition(row);
            if(Math.Abs(here.X-origin.X)<SystemParameters.MinimumHorizontalDragDistance&&
               Math.Abs(here.Y-origin.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            start=null;e.Handled=true;
            var drag=new TabDrag(this,Space.Id,tab,Guid.NewGuid().ToString("N"));
            activeTabDrag=drag;
            bool released=false,escape=false;
            QueryContinueDragEventHandler observe=(_,args)=>
            {
                escape|=args.EscapePressed;
                if(!args.KeyStates.HasFlag(DragDropKeyStates.LeftMouseButton))released=true;
            };
            row.QueryContinueDrag+=observe;
            DragDropEffects result=DragDropEffects.None;
            bool completed=false;
            try
            {
                result=DragDrop.DoDragDrop(row,new DataObject(DragFormat,drag.Token),DragDropEffects.Move|DragDropEffects.Copy);
                completed=true;
            }
            catch(ExternalException) { /* OLE interrupted the gesture; do not detach. */ }
            finally
            {
                row.QueryContinueDrag-=observe;
                activeTabDrag=null;
            }
            if(!completed||escape)return;
            if(drag.Moved)
            {
                CloseEmptyDetachedWindow();
                return;
            }
            // None is also returned for Escape, a rejected Lino target, or
            // a foreign target. Detach only after a real mouse release
            // beyond all visible Lino windows, never on a rejected sidebar.
            if(released&&result==DragDropEffects.None&&OutsideBrowserWindows())
                DetachDraggedTab(drag);
        };
    }

    private static bool OutsideBrowserWindows()
    {
        if(!PeekCursor(out var screen)||Application.Current is not {} app)return false;
        foreach(var window in app.Windows.OfType<MainWindow>())
        {
            if(!window.IsVisible||window.WindowState==WindowState.Minimized)continue;
            var relative=window.PointFromScreen(screen);
            if(relative.X>=0&&relative.Y>=0&&relative.X<=window.ActualWidth&&relative.Y<=window.ActualHeight)
                return false;
        }
        return true;
    }

    private bool TransferAllowed(TabDrag drag,MainWindow target)
    {
        if(target==this||!ready||!target.ready||privateMode||target.privateMode||
            HasManagedPersistentLatch||target.HasManagedPersistentLatch||
            !ReferenceEquals(profile,target.profile)||Space.Id!=drag.Space||target.Space.Id!=drag.Space||
            drag.Tab.Kind!=TabKind.Normal||!CanDragTab(drag.Tab)||!target.CanWriteWindowSpace(drag.Space)||
            fullscreen||target.fullscreen||profile.IsSpaceRendererBlocked(drag.Space))return false;
        // Recreating a native controller must not interrupt an active or
        // paused download in an owning surface. No transfer is attempted.
        return !Application.Current.Windows.OfType<MainWindow>()
            .Any(w=>ReferenceEquals(w.profile,profile)&&w.rendererSpaces.ContainsKey(drag.Tab.Id)&&(w.Surface.HasLiveDownload||w.Surface.HasPendingNativeWork(drag.Space.ToString())));
    }

    private bool TryTransferTab(TabDrag drag,MainWindow target,Guid? before=null)
    {
        if(!TransferAllowed(drag,target)||before is {} id&&
            !target.VisibleTabs(target.Space).Any(t=>t.Id==id&&t.Kind==TabKind.Normal))return false;

        var tab=drag.Tab;
        var (url,title)=LocalDetails(tab);
        // Transfer changes only ownership and selection; the durable row is
        // neither removed nor copied to another profile. Acceptance precedes
        // retirement of source controllers, so rejected drops do nothing.
        if(!profile.Windows.TryTransfer(cursor,target.cursor,drag.Space,tab.Id))return false;
        tab.Url=url;tab.Title=title;
        if(before is {} row && row!=tab.Id)
        {
            var tabs=Space.Tabs;
            tabs.Remove(tab);tabs.Insert(Math.Max(0,tabs.FindIndex(t=>t.Id==row)),tab);
        }
        foreach(var window in Application.Current.Windows.OfType<MainWindow>().ToArray())
            if(ReferenceEquals(window.profile,profile)&&window.rendererSpaces.ContainsKey(tab.Id))
                window.ReleaseRenderer(tab.Id);
        // Destination recreates a controller in the exact same Space profile;
        // WebView2 HWNDs cannot be reparented across surfaces. Preserve URL,
        // title and session row ID, not a claim of retaining live DOM/POST.
        drag.Moved=true;
        ProfileChanged();_=ShowActive();
        if(target.WindowState==WindowState.Minimized)target.WindowState=WindowState.Normal;
        target.Activate();
        // OnProfileChanged normally starts the selected tab. If this window
        // was previously showing the same row, its old renderer was retired.
        if(!target.rendererSpaces.ContainsKey(tab.Id))_=target.ShowActive();
        return true;
    }

    private void DetachDraggedTab(TabDrag drag)
    {
        if(!CanDragTab(drag.Tab)||privateMode||HasManagedPersistentLatch||drag.Space!=Space.Id||
            drag.Tab.Kind!=TabKind.Normal||fullscreen||profile.IsSpaceRendererBlocked(Space.Id))return;
        // Show an empty, isolated live view first. If creation itself fails,
        // no row or renderer in the source has been changed.
        var target=new MainWindow(profile){ShowActivated=false};
        if(!profile.Windows.PrepareDetached(target.cursor,drag.Space))
        {
            target.Close();
            return;
        }
        try{target.Show();}
        catch(InvalidOperationException){target.Close();return;}
        if(!TryTransferTab(drag,target)){target.Close();return;}
        CloseEmptyDetachedWindow();
    }

    private void CloseEmptyDetachedWindow()
    {
        if(cursor.DetachedOnly&&!profile.Windows.HasAssignedTabs(cursor)&&ready&&
            !Surface.HasLiveDownload)Close();
    }

    private bool CanDropOnSidebar(TabKind kind,Guid? before) =>
        ready && CanWriteWindowSpace(Space.Id) && (!privateMode||kind==TabKind.Normal) &&
        (before is not { } target||VisibleTabs(Space).Any(tab=>tab.Id==target));

    private static bool TryTabDrag(IDataObject data,out TabDrag? drag)
    {
        drag=null;
        if(!data.GetDataPresent(DragFormat,false))return false;
        if(activeTabDrag is {} active &&
            data.GetData(DragFormat,false) is string token && token==active.Token&&!active.Moved)drag=active;
        return true;
    }

    // Real browser/desktop drag payloads use URLW/URL or plain Unicode text;
    // never resolve dragged text as a search, open a file, infer a shortcut
    // from FileDrop, or parse arbitrary rich HTML from another process.
    internal static string? DroppedHttpAddress(IDataObject data)
    {
        string[] formats=["UniformResourceLocatorW","UniformResourceLocator","text/uri-list","text/x-moz-url",DataFormats.UnicodeText,DataFormats.Text];
        try { if(data.GetDataPresent(DragFormat,false))return null; }
        catch(Exception e) when(e is ExternalException or InvalidOperationException or ArgumentException or IOException or NotSupportedException) { return null; }

        foreach(var format in formats)
        {
            try
            {
                if(!data.GetDataPresent(format,false))continue;
                var raw=data.GetData(format,false);
                string? text=raw as string;
                if(text==null && format is ("UniformResourceLocatorW" or "UniformResourceLocator" or "text/uri-list" or "text/x-moz-url"))
                {
                    byte[]? bytes=raw switch
                    {
                        MemoryStream stream when stream.Length<=16386=>stream.ToArray(),
                        byte[] buffer when buffer.Length<=16386=>buffer,
                        _=>null
                    };
                    if(bytes!=null)
                        text=format is "UniformResourceLocatorW" or "text/x-moz-url"?
                            new UnicodeEncoding(false,false,true).GetString(bytes):
                            new UTF8Encoding(false,true).GetString(bytes);
                }
                if(text==null||text.Length>16384)continue;
                if(format.StartsWith("UniformResourceLocator",StringComparison.Ordinal))text=text.TrimEnd('\0');
                else if(format=="text/uri-list")
                {
                    // Standard URI-list may carry CRLF and comments. A single
                    // link is the only supported operation, never a batch.
                    var links=text.TrimEnd('\0').Split('\n').Select(line=>line.TrimEnd('\r'))
                        .Where(line=>line.Length!=0&&!line.StartsWith('#')).ToArray();
                    if(links.Length!=1)return null;
                    text=links[0];
                }
                else if(format=="text/x-moz-url")
                {
                    // Firefox explicitly supplies one URL and a separate title.
                    // Neither HTML nor title text will be treated as a URL.
                    var parts=text.TrimEnd('\0').Split('\n');
                    if(parts.Length is <1 or >2)return null;
                    text=parts[0].TrimEnd('\r');
                }
                if(LaunchActivation.HttpAddress(text) is { } url)return url;
            }
            catch(Exception e) when(e is ExternalException or InvalidOperationException or ArgumentException or IOException or NotSupportedException)
            {
                // An unsupported representation does not prevent an explicit
                // safe URL in another advertised native format.
            }
        }
        return null;
    }

    private static DragDropEffects LinkEffect(DragDropEffects allowed) =>
        allowed.HasFlag(DragDropEffects.Copy)?DragDropEffects.Copy:
        allowed.HasFlag(DragDropEffects.Link)?DragDropEffects.Link:DragDropEffects.None;

    private DragDropEffects DropEffect(IDataObject data,TabKind kind,Guid? before,DragDropEffects allowed)
    {
        if(!CanDropOnSidebar(kind,before))return DragDropEffects.None;
        try
        {
            if(TryTabDrag(data,out var drag))
            {
                if(drag==null||drag.Space!=Space.Id||!allowed.HasFlag(DragDropEffects.Move))return DragDropEffects.None;
                if(drag.Source==this)return CanDragTab(drag.Tab)?DragDropEffects.Move:DragDropEffects.None;
                return kind==TabKind.Normal&&drag.Source.TransferAllowed(drag,this)?DragDropEffects.Move:DragDropEffects.None;
            }
            return DroppedHttpAddress(data)!=null?LinkEffect(allowed):DragDropEffects.None;
        }
        catch(Exception e) when(e is ExternalException or InvalidOperationException or ArgumentException) { return DragDropEffects.None; }
    }

    private void WireDrop(FrameworkElement element,TabKind kind,Guid? before=null)
    {
        if(dropTargets.TryGetValue(element,out _))return;
        dropTargets.Add(element,new object());
        element.AllowDrop=true;
        if(element is Panel panel&&panel.Background==null)panel.Background=Brushes.Transparent;
        if(element is ScrollViewer scroll&&scroll.Background==null)scroll.Background=Brushes.Transparent;
        void Dragging(object sender,DragEventArgs e)
        {
            e.Effects=DropEffect(e.Data,kind,before,e.AllowedEffects);
            e.Handled=true;
        }
        element.DragEnter+=Dragging;element.DragOver+=Dragging;
        element.Drop+=(_,e)=>
        {
            e.Handled=true;
            e.Effects=DropEffect(e.Data,kind,before,e.AllowedEffects);
            if(e.Effects==DragDropEffects.None)return;
            try
            {
                if(TryTabDrag(e.Data,out var drag))
                {
                    if(drag==null){e.Effects=DragDropEffects.None;return;}
                    if(drag.Source!=this)
                    {
                        if(!drag.Source.TryTransferTab(drag,this,before))e.Effects=DragDropEffects.None;
                        return;
                    }
                    var t=drag.Tab;
                    if(before==t.Id)return;
                    t.Kind=kind;t.SavedUrl=kind==TabKind.Normal?null:t.SavedUrl??t.Url;
                    Space.Tabs.Remove(t);int index=before.HasValue?Space.Tabs.FindIndex(x=>x.Id==before.Value):0;
                    Space.Tabs.Insert(Math.Max(0,index),t);ProfileChanged();
                    return;
                }
                if(DroppedHttpAddress(e.Data) is not {} url){e.Effects=DragDropEffects.None;return;}
                OpenDroppedLink(url,kind,before);
            }
            catch(Exception error) when(error is ExternalException or InvalidOperationException or ArgumentException)
            {e.Effects=DragDropEffects.None;}
        };
    }

    private void OpenDroppedLink(string url,TabKind kind,Guid? before)
    {
        if(!CanDropOnSidebar(kind,before)||LaunchActivation.HttpAddress(url) is not {} canonical)return;
        var tab=new TabState{Url=canonical,Title=HostTitle(canonical),Kind=kind,
            SavedUrl=kind==TabKind.Normal?null:canonical};
        int index=before.HasValue?Space.Tabs.FindIndex(t=>t.Id==before.Value):0;
        Space.Tabs.Insert(Math.Max(0,index),tab);
        profile.Windows.OwnNewTab(cursor,Space.Id,tab.Id);
        profile.Windows.Select(cursor,Space.Id,tab.Id);
        ProfileChanged();_=ShowActive();
    }

    private void BindLinkDrop(FrameworkElement element)
    {
        element.AllowDrop=true;
        void Dragging(object sender,DragEventArgs e)
        {
            e.Effects=ready&&CanWriteWindowSpace(Space.Id)&&DroppedHttpAddress(e.Data)!=null?
                LinkEffect(e.AllowedEffects):DragDropEffects.None;
            e.Handled=true;
        }
        // Preview is deliberate: WPF TextBox otherwise processes arbitrary
        // plaintext/file data before the address well can enforce URL rules.
        element.PreviewDragEnter+=Dragging;element.PreviewDragOver+=Dragging;
        element.PreviewDrop+=(_,e)=>
        {
            e.Handled=true;
            var url=ready&&CanWriteWindowSpace(Space.Id)?DroppedHttpAddress(e.Data):null;
            e.Effects=url==null?DragDropEffects.None:LinkEffect(e.AllowedEffects);
            if(e.Effects==DragDropEffects.None||url==null)return;
            OpenDroppedAddress(url);
        };
    }

    private void OpenDroppedAddress(string url)
    {
        if(!ready||!CanWriteWindowSpace(Space.Id)||LaunchActivation.HttpAddress(url) is not {} canonical)return;
        CloseLauncher();EndAddressEdit();
        if(Active==null)OpenDroppedLink(canonical,TabKind.Normal,null);
        else Surface.Navigate(canonical);
    }
}
