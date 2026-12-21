using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lino.Core;
namespace Lino.Windows;

public partial class MainWindow
{
    private sealed record LauncherView(Border Card,TextBox Editor,ScrollViewer ResultScroll,Action Reset);
    private Popup? launcher;
    private LauncherView? homeLauncher,modalLauncher;
    private Grid? modalLayer;
    private readonly Dictionary<Guid,double> scale=new();

    private void AttachHomeLauncher()
    {
        homeLauncher=CreateLauncher(embedded:true,editTarget:null,initial:"");
        HomeLauncherHost.Content=homeLauncher.Card;
        KeyboardNavigation.SetIsTabStop(Home,false);
        Viewport.SizeChanged+=(_,_)=>UpdatePopupPosition();
        PreviewMouseDown+=(_,_)=>{
            if(homeLauncher.Editor.IsKeyboardFocusWithin&&!homeLauncher.Card.IsMouseOver)
                CollapseHomeLauncher(moveFocus:true);
        };
        UpdatePopupPosition();
    }

    private void OpenLauncher()=>OpenLauncher(false);
    private void OpenLauncher(bool edit,string? addressDraft=null,Func<bool>? draftCurrent=null)
    {
        if(launcher?.IsOpen==true){modalLauncher?.Editor.Focus();return;}
        CloseFloatingAddress();CloseFloatingRail();
        EndAddressEdit();
        var tab=Active;
        if(tab is null && draftCurrent is null)
        {
            // Home owns a persistent editor, rather than a button that spawns
            // or replaces that editor in a modal. No overlay is needed.
            homeLauncher?.Editor.Focus();
            return;
        }

        var panel=CreateLauncher(false,edit && tab is not null ? (Space.Id,tab.Id) : null,
            addressDraft ?? (edit && tab is not null ? LocalDetails(tab).Url : ""),draftCurrent);
        var root=new Grid{Background=new SolidColorBrush(Color.FromArgb(77,0,0,0))};
        panel.Card.HorizontalAlignment=HorizontalAlignment.Center;
        panel.Card.VerticalAlignment=VerticalAlignment.Top;
        root.Children.Add(panel.Card);
        root.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource==root){CloseModalLauncher();e.Handled=true;}};
        var pop=new Popup{PlacementTarget=Viewport,Placement=PlacementMode.Relative,AllowsTransparency=true,
            StaysOpen=false,Child=root,PopupAnimation=PopupAnimation.None};
        DispatcherTimer? draftWatch=null;
        EventHandler? dismissDraft=null;
        if(draftCurrent is not null)
        {
            dismissDraft=(_,_)=>pop.IsOpen=false;
            Deactivated+=dismissDraft;
            draftWatch=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(250)};
            draftWatch.Tick+=(_,_)=>{if(!draftCurrent())pop.IsOpen=false;};
            panel.Editor.LostKeyboardFocus+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(!panel.Editor.IsKeyboardFocusWithin)pop.IsOpen=false;
            }));
        }
        pop.Closed+=(_,_)=>{
            if(draftWatch is not null)
            {
                draftWatch.Stop();
                Deactivated-=dismissDraft;
                panel.Reset();
            }
            if(launcher!=pop)return;
            launcher=null;modalLayer=null;modalLauncher=null;
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(ready&&IsActive&&launcher==null&&Active?.Id==tab?.Id&&!IsKeyboardFocusWithin)
                    Surface.FocusSelectedPage();
            }));
        };
        pop.Opened+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            if(launcher!=pop||!pop.IsOpen)return;
            panel.Editor.Focus();Keyboard.Focus(panel.Editor);
            if(edit)panel.Editor.SelectAll();
        }));
        launcher=pop;modalLayer=root;modalLauncher=panel;
        UpdatePopupPosition();
        pop.IsOpen=true;
        if(pop.IsOpen)draftWatch?.Start();
        AnimateLauncher(panel.Card);
    }

    private LauncherView CreateLauncher(bool embedded,(Guid Space,Guid Tab)? editTarget,string initial,Func<bool>? draftCurrent=null)
    {
        string placeholder=L("Search the web or enter a URL…","搜索网页或输入网址…");
        string? engine=null,matchedText=null;
        bool resetting=false;
        var suggestions=new List<(SuggestionRow Row,Action Select)>();
        int selection=0;
        // The TextBox owns the only visible input border (and keeps Fluent's
        // focus, selection and caret). Leading content is noninteractive ink
        // drawn inside that same field, never a separately boxed control.
        const double searchInset=36, engineInset=120;
        var input=new TextBox{Text=initial,FontSize=14,IsReadOnly=draftCurrent is not null,
            MinHeight=40,Padding=new Thickness(searchInset,5,12,5),VerticalContentAlignment=VerticalAlignment.Center};
        input.SetResourceReference(ForegroundProperty,"LinoTextPrimary");
        input.SetResourceReference(BackgroundProperty,"LinoSurfaceCard");
        var field=new Grid{MinHeight=40};
        field.Children.Add(input);
        var symbol=Glyph("Search",16,"LinoTextSecondary");
        symbol.HorizontalAlignment=HorizontalAlignment.Left;
        symbol.Margin=new Thickness(12,0,0,0);field.Children.Add(symbol);
        var engineLabel=Label("",12);engineLabel.FontWeight=FontWeights.SemiBold;
        var badge=Rounded(engineLabel,"LinoStateHover",4);
        badge.Padding=new Thickness(6,3,6,3);badge.Margin=new Thickness(10,0,0,0);
        badge.MaxWidth=100;badge.HorizontalAlignment=HorizontalAlignment.Left;
        badge.VerticalAlignment=VerticalAlignment.Center;badge.IsHitTestVisible=false;
        field.Children.Add(badge);
        var guide=Label(placeholder,14,"LinoTextSecondary");
        guide.IsHitTestVisible=false;field.Children.Add(guide);
        var resultList=new StackPanel();
        var scroll=new ScrollViewer{Content=resultList,Focusable=false,MaxHeight=320,
            Margin=new Thickness(0,8,0,0),Padding=new Thickness(4),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        scroll.SetResourceReference(BackgroundProperty,"LinoSurfaceRaised");
        scroll.SetResourceReference(BorderBrushProperty,"LinoCardStroke");
        scroll.BorderThickness=new Thickness(1);
        var stack=new StackPanel();stack.Children.Add(field);stack.Children.Add(scroll);
        if(draftCurrent is not null)
        {
            var note=Label(L("Agent address draft. Enter to open yourself, Esc to dismiss.",
                "Agent 网址草稿。亲自按 Enter 打开，按 Esc 取消。"),12,"LinoTextSecondary");
            note.Margin=new Thickness(searchInset,6,0,2);
            stack.Children.Add(note);
        }
        var card=Rounded(stack,"LinoSurfaceRaised",8);
        card.SetResourceReference(Border.CornerRadiusProperty,"LinoRadiusCard");
        if(embedded)
            card.Background=Brushes.Transparent;
        else
        {
            card.Padding=new Thickness(8);
            card.BorderThickness=new Thickness(1);
            card.SetResourceReference(Border.BorderBrushProperty,"LinoCardStroke");
            if(!SystemParameters.HighContrast)card.SetResourceReference(EffectProperty,"LinoOverlayShadow");
        }
        // Do not place an invisible scrim over Home shortcuts. A click in
        // the icon/padding of the actual embedded field can still focus it.
        card.MouseLeftButtonDown+=(_,e)=>{if(!input.IsKeyboardFocusWithin&&!scroll.IsMouseOver)input.Focus();};

        void PaintSelection(bool scrollIntoView=false)
        {
            for(int i=0;i<suggestions.Count;i++)
                PaintSuggestion(suggestions[i].Row,i==selection,scrollIntoView && i==selection);
        }
        void AddRow(string icon,string title,string subtitle,Action action)
        {
            var row=MakeSuggestionRow(icon,title,subtitle,action);
            int index=suggestions.Count;
            row.Button.MouseMove+=(_,_)=>{if(selection!=index){selection=index;PaintSelection();}};
            suggestions.Add((row,action));resultList.Children.Add(row.Button);
        }
        void UpdateField()
        {
            string hint=engine==null?placeholder:L("Type your query…","输入搜索词…");
            guide.Text=hint;guide.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            symbol.Visibility=engine==null?Visibility.Visible:Visibility.Collapsed;
            badge.Visibility=engine==null?Visibility.Collapsed:Visibility.Visible;
            engineLabel.Text=engine??"";
            double leading=engine==null?searchInset:engineInset;
            input.Padding=new Thickness(leading,5,12,5);
            guide.Margin=new Thickness(leading+1,0,12,0);
            AutomationProperties.SetName(input,draftCurrent is not null ? L("Agent address draft","Agent 网址草稿") : engine==null?placeholder:L("Search on ","搜索 ")+engine);
        }
        void Navigate(string url)
        {
            if(editTarget is {} target&&(Active?.Id!=target.Tab||Space.Id!=target.Space)){CloseModalLauncher();return;}
            if(embedded&&Active!=null){CollapseHomeLauncher(moveFocus:false);return;}
            if(embedded)CollapseHomeLauncher(moveFocus:false);else CloseModalLauncher();
            if(editTarget.HasValue)Surface.Navigate(url);else OpenUrl(url);
        }
        void Refresh()
        {
            UpdateField();
            if(resetting || draftCurrent is not null)return;
            bool wasVisible=scroll.Visibility==Visibility.Visible;
            suggestions.Clear();resultList.Children.Clear();selection=0;
            if((embedded&&!input.IsKeyboardFocusWithin)||!ready){scroll.Visibility=Visibility.Collapsed;return;}
            var query=input.Text.Trim();
            var uri=AddressBar.Resolve(input.Text,settings,Space,engine);
            if(query.Length>0&&uri!=null)
            {
                bool search=AddressBar.IsPlainSearchQuery(query);
                string title=search?L("Search on ","搜索 ")+(engine??AddressBar.DefaultSearch(settings,Space)):query;
                AddRow("Enter",title,search?query:uri.AbsoluteUri,()=>Navigate(uri.AbsoluteUri));
            }
            bool Matches(string text)=>text.Contains(query,StringComparison.CurrentCultureIgnoreCase);
            if(engine==null)
            {
                foreach(var tab in VisibleTabs(Space).Where(t=>t.Id!=Active?.Id&&(Matches(DisplayTitle(t))||Matches(t.Url))).Take(3))
                    AddRow("Tab",DisplayTitle(tab),L("Switch to tab  ·  ","切换标签页  ·  ")+HostTitle(tab.Url),()=>{
                        if(embedded)CollapseHomeLauncher(moveFocus:false);else CloseModalLauncher();SelectTab(tab);
                    });
                var urls=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var b in store.GetBookmarks(Space.Id,query,3))
                    if(urls.Add(b.Url))AddRow("Bookmark",b.Title,b.Url,()=>Navigate(b.Url));
                foreach(var h in RankedLauncherHistory(query))
                    if(urls.Add(h.Url))AddRow("History",h.Title,h.Url,()=>Navigate(h.Url));
                foreach(var (name,target) in AddressBar.AISuggestions(query,settings,Space))
                    if(target!=uri&&urls.Add(target.AbsoluteUri))
                        AddRow("Search",L("Ask ","问 ")+name,query,()=>Navigate(target.AbsoluteUri));
            }
            scroll.Visibility=suggestions.Count>0?Visibility.Visible:Visibility.Collapsed;
            if(!wasVisible&&scroll.Visibility==Visibility.Visible)
                LinoMotion.RevealOpacity(scroll,.35,LinoMotion.Control);
            PaintSelection();
        }
        void Reset()
        {
            resetting=true;
            engine=null;matchedText=null;input.Clear();
            resetting=false;
            suggestions.Clear();resultList.Children.Clear();selection=0;
            scroll.Visibility=Visibility.Collapsed;UpdateField();
        }
        input.GotKeyboardFocus+=(_,_)=>Refresh();
        if(embedded)input.LostKeyboardFocus+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            if(!input.IsKeyboardFocusWithin)Reset();
        }));
        input.TextChanged+=(_,_)=>Refresh();
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape)
            {
                if(embedded)CollapseHomeLauncher(moveFocus:true);else CloseModalLauncher();
                e.Handled=true;return;
            }
            if(draftCurrent is not null)
            {
                if(e.Key==Key.Enter)
                {
                    e.Handled=true;
                    if(!e.IsRepeat && Keyboard.Modifiers==ModifierKeys.None && draftCurrent())
                    {
                        CloseModalLauncher();
                        OpenUrl(initial);
                    }
                }
                return;
            }
            if(e.Key==Key.Tab&&Keyboard.Modifiers==ModifierKeys.None&&engine==null&&AddressBar.FindEngineAlias(settings,input.Text) is {} provider)
            {
                matchedText=input.Text;engine=provider;input.Clear();e.Handled=true;return;
            }
            if(e.Key==Key.Back&&input.Text.Length==0&&engine!=null)
            {
                string original=matchedText??engine;engine=null;matchedText=null;
                input.Text=original;input.CaretIndex=input.Text.Length;e.Handled=true;return;
            }
            if(e.Key is Key.Up or Key.Down&&suggestions.Count>0)
            {
                int step=e.Key==Key.Up?-1:1;
                selection=(selection+suggestions.Count+step)%suggestions.Count;
                PaintSelection(scrollIntoView:true);e.Handled=true;return;
            }
            if(e.Key==Key.Enter)
            {
                if(suggestions.Count>0)suggestions[selection].Select();
                e.Handled=true;
            }
        };
        scroll.Visibility=Visibility.Collapsed;UpdateField();
        if(!embedded)Refresh();
        return new LauncherView(card,input,scroll,Reset);
    }

    private void UpdatePopupPosition()
    {
        if(homeLauncher is {} homeSearch){
            var home=LauncherLayout.Measure(Viewport.ActualWidth,Viewport.ActualHeight,true);
            HomeLauncherHost.Margin=new Thickness(home.Inset,home.Top,home.Inset,0);
            HomeLauncherHost.Width=home.Width>0?home.Width:double.NaN;
            homeSearch.ResultScroll.MaxHeight=home.ResultsHeight;
            Hero.Margin=new Thickness(16,home.HeroTop,16,0);
            ShortcutTiles.Margin=new Thickness(16,home.ShortcutsTop,16,16);
        }
        if(modalLayer==null||modalLauncher==null)return;
        var layout=LauncherLayout.Measure(Viewport.ActualWidth,Viewport.ActualHeight,false);
        modalLayer.Width=Viewport.ActualWidth;modalLayer.Height=Viewport.ActualHeight;
        modalLauncher.Card.Width=layout.Width;
        modalLauncher.Card.Margin=new Thickness(0,layout.Top,0,0);
        modalLauncher.ResultScroll.MaxHeight=layout.ResultsHeight;
    }
    private static void AnimateLauncher(Border card)
    {
        if(!LinoMotion.Enabled)return;
        var scale=new ScaleTransform();var slide=new TranslateTransform();
        var transforms=new TransformGroup();transforms.Children.Add(scale);transforms.Children.Add(slide);
        card.RenderTransformOrigin=new Point(.5,0);card.RenderTransform=transforms;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,LinoMotion.Tween(.96,1,LinoMotion.Reveal));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,LinoMotion.Tween(.96,1,LinoMotion.Reveal));
        slide.BeginAnimation(TranslateTransform.YProperty,LinoMotion.Tween(-8,0,LinoMotion.Reveal));
        LinoMotion.RevealOpacity(card,0,LinoMotion.Control);
    }
    private void CollapseHomeLauncher(bool moveFocus)
    {
        if(homeLauncher==null)return;
        bool wasFocused=homeLauncher.Editor.IsKeyboardFocusWithin;
        homeLauncher.Reset();
        if(moveFocus&&wasFocused&&Home.IsVisible)Home.Focus();
    }
    private void CloseModalLauncher(){if(launcher!=null)launcher.IsOpen=false;}
    private void CloseLauncher(){CloseModalLauncher();CollapseHomeLauncher(moveFocus:true);}
    private void StepTab(int amount){var all=VisibleTabs(Space).OrderByDescending(t=>t.Kind).ToList();if(all.Count==0)return;int pos=all.FindIndex(t=>t.Id==Active?.Id);SelectTab(all[(pos+amount+all.Count)%all.Count]);}
    private void Zoom(double change,bool reset=false){if(Active==null)return;double current=scale.GetValueOrDefault(Active.Id,1);double next=reset?1:Math.Clamp(Math.Round(current+change,2),.25,5);scale[Active.Id]=next;Surface.SetZoom(next);}
    private bool HandleShortcut(Key k,ModifierKeys m)=>DispatchShortcut(k,m,false);
    private bool DispatchShortcut(Key k,ModifierKeys m,bool afterWebViewCallback,string? guestTabId=null){
        if(!ShortcutBindings.Route(settings.ShortcutOverrides,ref k,ref m))return true;
        // WebView2 accelerator callbacks must return before opening a modal WPF dialog
        // or creating another controller. Only consume keys bound to browser commands.
        Action? action=null;
        if(k==Key.Escape&&launcher?.IsOpen==true)action=CloseModalLauncher;
        else if(k==Key.Escape&&m==ModifierKeys.None&&homeLauncher?.Editor.IsKeyboardFocusWithin==true)action=()=>CollapseHomeLauncher(moveFocus:true);
        else if(k==Key.Escape&&m==ModifierKeys.None&&FloatingAddressOpen)action=()=>HandleFloatingAddressEscape();
        else if(k==Key.Escape&&m==ModifierKeys.None&&downloadsOpen)action=()=>DismissDownloadsRail();
        else if(k==Key.Escape&&m==ModifierKeys.None&&FloatingRailOpen)action=()=>CloseFloatingRail(restoreFocus:true);
        else if(m==ModifierKeys.Control){
            action=k switch{
                Key.T=>OpenLauncher,Key.N=>NewBrowserWindow,Key.L=>EditAddress,Key.W=>()=>{if(Active is {} t)CloseTab(t);},
                Key.S=>ToggleSidebar,Key.R=>Surface.Reload,Key.H=>()=>OpenLibrary("History"),Key.J=>()=>OpenLibrary("Downloads"),
                Key.F=>OpenFind,Key.OemComma=>OpenSettings,Key.Tab=>()=>StepTab(1),
                Key.D=>()=>{if(!privateMode&&Active is {} a)SetKind(a,a.Kind==TabKind.Pinned?TabKind.Normal:TabKind.Pinned);},
                Key.P=>Surface.Print,Key.OemPlus or Key.Add=>()=>Zoom(.1),Key.OemMinus or Key.Subtract=>()=>Zoom(-.1),
                Key.D0 or Key.NumPad0=>()=>Zoom(0,true),>=Key.D1 and <=Key.D9=>()=>{var tabs=VisibleTabs(Space).OrderByDescending(x=>x.Kind).ToList();int i=(int)k-(int)Key.D1;if(i<tabs.Count)SelectTab(tabs[i]);},
                _=>null};
        }else if(m==(ModifierKeys.Control|ModifierKeys.Shift)){
            action=k switch{Key.N=>NewPrivateWindow,Key.T=>Reopen,Key.C=>CopyActiveAddress,Key.D=>ToggleToolbar,Key.S=>ToggleFloatingRail,Key.O=>()=>OpenLibrary("Bookmarks"),Key.Tab=>()=>StepTab(-1),Key.OemPlus=>()=>Zoom(.1),_=>null};
        }else if(m==ModifierKeys.Alt){action=k switch{Key.Left=>Surface.Back,Key.Right=>Surface.Forward,_=>null};}
        else if(m==ModifierKeys.None){action=k switch{Key.F11=>ToggleFullScreen,Key.F5=>Surface.Reload,Key.F6=>EditAddress,Key.BrowserBack=>Surface.Back,Key.BrowserForward=>Surface.Forward,_=>null};}
        // Browser bindings and user overrides take priority. Do not call
        // into WebView2 while its accelerator callback is on the stack.
        if (action == null && !ExcludesPublicIntegrations &&
            Active is { } tab && IsWebUrl(tab.Url) && !AddressEdit.IsKeyboardFocusWithin &&
            launcher?.IsOpen != true && ShortcutBindings.Encode(k,m) is { } chord)
            action = ExtensionShortcutAction(chord);
        if(action==null)return false;
        if(afterWebViewCallback)
            Dispatcher.BeginInvoke(()=>{if(ready && Active?.Id.ToString()==guestTabId)action();});
        else action();
        return true;
    }
}
