using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows;

public partial class MainWindow : Window
{
    private readonly BrowserStore store;
    private readonly bool privateMode, temporarySpaceWindow, managedTemporaryWindow;
    private readonly string? temporaryWebProfile;
    private readonly BrowserSession session;
    private readonly BrowserSettings settings;
    private readonly Stack<(Guid Owner, TabState Tab)> closedTabs = new();
    private readonly Dictionary<string, TabPageState> pages = new();
    private readonly BrowserProfile profile;
    private readonly WindowSessions.View cursor;
    private readonly Dictionary<Guid,Guid> rendererSpaces=new();
    private Guid? shownTab;
    private bool ready, fullscreen, renderQueued;
    private WindowState priorState;
    private Button back = null!, forward = null!, reload = null!, sidebarToggle = null!;
    private SpaceState Space => session.Spaces.First(s=>s.Id==cursor.SpaceId);
    private TabState? Active => VisibleTabs(Space).FirstOrDefault(t=>t.Id==cursor.SelectedTab(Space.Id));
    private static bool Chinese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    internal static string L(string en, string zh) => Chinese ? zh : en;

    public MainWindow() : this(((App)Application.Current).Profile) { }
    internal MainWindow(BrowserProfile sharedProfile) : this(null,null,sharedProfile) { }
    private MainWindow(BrowserSettings privateDefaults,IReadOnlyDictionary<string,string>? privateSpacePreferences=null) :
        this(privateDefaults,privateSpacePreferences,null) { }
    private MainWindow(BrowserSettings? privateDefaults,IReadOnlyDictionary<string,string>? privateSpacePreferences,BrowserProfile? sharedProfile,
        bool temporarySpace=false,bool managedTemporary=false)
    {
        privateMode=privateDefaults!=null;
        temporarySpaceWindow=privateMode&&temporarySpace;
        managedTemporaryWindow=managedTemporary;
        if (managedTemporaryWindow && (!temporarySpaceWindow || privateSpacePreferences!=null))
            throw new ArgumentException("A managed window requires a fresh private Temporary Space.");
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        if(privateMode){
            var isolated=System.Text.Json.JsonSerializer.Deserialize<BrowserSettings>(System.Text.Json.JsonSerializer.Serialize(privateDefaults))!;
            isolated.AgentEnabled=false;isolated.OnboardingComplete=true;isolated.HomeShortcuts.Clear();
            profile=new BrowserProfile(":memory:",isolated);
            if (managedTemporaryWindow) Surface.RequireManagedTemporarySession();
            else
            {
                temporaryWebProfile=Path.Combine(Path.GetTempPath(),"LinoBrowser-Private-"+Guid.NewGuid().ToString("N"));
                Surface.ConfigureProfileRoot(temporaryWebProfile);
            }
        }else profile=sharedProfile??throw new ArgumentNullException(nameof(sharedProfile));
        store=profile.Store;
        settings=profile.Settings;
        session=profile.Session;
        BindControlledExtensionSettings();
        cursor=profile.Windows.Open();
        ApplyLanguage();
        if(privateMode){
            var first=session.Spaces[0];
            first.Name=temporarySpaceWindow?L("Temporary Space","临时空间"):L("Private Browsing","隐私浏览");
            first.Icon="◉";
            if(privateSpacePreferences!=null)
            {
                first.Preferences=new Dictionary<string,string>(privateSpacePreferences);
                first.Preferences.Remove(ManagedSpaceIntent.Preference);
                first.Preferences.Remove(FixedProxyExceptions.Preference);
                first.Preferences.Remove(BrowserTimeDisplay.Preference);
                first.Preferences.Remove(BrowserWebRtcPolicy.Preference);
                first.Preferences.Remove(BrowserWebsiteLayout.Preference);
            }
        }
        Mark.Data = Geometry.Parse(LinoMark.Data);
        HomeTitle.Text = L("New tab", "新建标签页");
        MakeControls();
        BindLinkDrop(AddressWell);
        BindFrame();
        BindMedia();
        BindPerformance();
        AttachDownloadsRail();
        AttachFloatingRail();
        Surface.PageChanged += OnPage;
        Surface.IsEphemeralSpace=_=>privateMode;
        Surface.FaviconChanged+=ReceiveIcon;
        Surface.AudioChanged+=(key,playing,muted)=>{if(!ready||!Guid.TryParse(key,out var id))return;var state=(playing,muted);if(audio.GetValueOrDefault(id)==state)return;if(playing||muted)audio[id]=state;else audio.Remove(id);if(Space.Tabs.Any(t=>t.Id==id))QueueRender();};
        Surface.NewTabRequested += (spaceId,url) => { if (Guid.TryParse(spaceId, out var id) && session.Spaces.FirstOrDefault(s=>s.Id==id) is { } src) OpenUrl(url, src); };
        Surface.HandleShortcut = (tabId,k,m)=>!HasManagedPersistentLatch&&DispatchShortcut(k,m,true,tabId);
        Surface.CreatePopupTabAsync = CreatePopupTarget;
        Surface.PopupCloseRequested += raw => { if (Space.Tabs.FirstOrDefault(t=>t.Id.ToString()==raw) is {} tab) CloseTab(tab); };
        // Move/resize the native frame outside the WebView callback; only the active
        // tab may enter video fullscreen, and a user-started F11 session stays theirs.
        Surface.FullScreenChanged += (id,_) => Dispatcher.BeginInvoke(()=>RefreshContentFullscreen(id));
        Surface.PasswordAutosaveForSpace = raw => Guid.TryParse(raw,out var spaceGuid)&&session.Spaces.FirstOrDefault(s=>s.Id==spaceGuid)?.Preferences.GetValueOrDefault("privacy.passwordAutosave")?.Equals("true",StringComparison.OrdinalIgnoreCase)==true;
        Surface.GeneralAutofillForSpace = raw => Guid.TryParse(raw,out var id) && session.Spaces.FirstOrDefault(s=>s.Id==id) is { } target &&
            (!bool.TryParse(target.Preferences.GetValueOrDefault("privacy.generalAutofill"),out var enabled) || enabled);
        Surface.ProxyForSpace = ResolveSpaceProxy;
        Surface.FixedProxyExceptionsForSpace=ResolveFixedProxyExceptions;
        if (!privateMode)
        {
            Surface.NativeSpaceWorkStarted = (raw,task) =>
            {
                if (Guid.TryParse(raw,out var id)) profile.TrackNativeSpaceWork(id,task);
            };
            Surface.IsSpaceRendererBlocked = raw =>
                HasManagedPersistentLatch
                    ? !Guid.TryParse(raw,out var managedId) || !CanUseManagedPersistentSpace(managedId)
                    : Guid.TryParse(raw,out var id) && profile.IsSpaceRendererBlocked(id);
        }
        Surface.LanguageForSpace = raw => Guid.TryParse(raw,out var id) && session.Spaces.FirstOrDefault(s=>s.Id==id) is { } space
            ? BrowserLanguage.Resolve(space.Preferences) : null;
        Surface.ResolveProxyTimezoneAsync=(raw,route)=>Guid.TryParse(raw,out var id)&&!privateMode&&!HasManagedPersistentLatch
            ? profile.ResolveFixedProxyTimeZoneAsync(id,route)
            : Task.FromException<string>(new InvalidOperationException("Follow proxy exit is available only in opted-in ordinary Spaces."));
        Surface.LanguageForResolvedProxyZone=(raw,zone)=>Guid.TryParse(raw,out var id) &&
            session.Spaces.FirstOrDefault(s=>s.Id==id) is { } space
                ? BrowserLanguage.Resolve(space.Preferences,zone) : null;
        Surface.TimeDisplayZoneForSpace = raw => !privateMode && Guid.TryParse(raw,out var id) &&
            session.Spaces.FirstOrDefault(s=>s.Id==id) is { } space &&
            space.Preferences.TryGetValue(BrowserTimeDisplay.Preference,out var zone)
                ? zone ?? throw new FormatException("Invalid page time-zone setting.") : null;
        Surface.RestrictNonProxiedWebRtcForSpace = raw => !privateMode && Guid.TryParse(raw,out var id) &&
            session.Spaces.FirstOrDefault(s=>s.Id==id) is { } target && BrowserWebRtcPolicy.IsEnabled(target.Preferences);
        Surface.NarrowWebsiteLayoutForSpace=raw=>!privateMode && Guid.TryParse(raw,out var layoutId) &&
            session.Spaces.FirstOrDefault(s=>s.Id==layoutId) is { } layoutSpace && BrowserWebsiteLayout.IsNarrow(layoutSpace.Preferences);
        Surface.DenyLocalFontAccessForSpace = raw => Guid.TryParse(raw,out var id) &&
            session.Spaces.FirstOrDefault(s=>s.Id==id) is { } target && LocalFontPolicy.IsEnabled(target.Preferences);
        Surface.TrackingLevel = raw => Guid.TryParse(raw,out var id) && session.Spaces.FirstOrDefault(s=>s.Id==id) is { } target
            ? (BrowserPrivacy.PrefersStrictTracking(target.Preferences) ? CoreWebView2TrackingPreventionLevel.Strict
                : CoreWebView2TrackingPreventionLevel.Balanced)
            : null;
        Surface.PrivacyForSpace = id=>spacePrivacy.GetValueOrDefault(id)??BrowserPrivacy.Default;
        Surface.DownloadChanged += d => { if (Guid.TryParse(d.SpaceId,out var spaceId) && session.Spaces.Any(s=>s.Id==spaceId) && Guid.TryParse(d.Id,out var id)) store.SaveDownload(id,spaceId,d.Path,d.Url,d.State,d.BytesReceived,d.TotalBytes<0?null:d.TotalBytes); };
        PreviewKeyDown += (_,e) => {
            if(!HasManagedPersistentLatch && !e.Handled && !Surface.IsGuestShortcutSource(e.OriginalSource ?? e.Source) &&
                HandleShortcut(e.Key==Key.System?e.SystemKey:e.Key, Keyboard.Modifiers)) e.Handled=true;
        };
        SourceInitialized += (_,_)=>InitNativeFrame();
        Loaded += (_,_) => { if (!managedTemporaryWindow) CompleteWindowStartup(); };
        Activated+=(_,_)=>{if(ready)FocusProfile();};
        profile.Changed+=OnProfileChanged;
        profile.BookmarksChanged+=OnBookmarksChanged;
        SizeChanged += (_,_)=>{ if(ready) { ClampRail(); UpdatePopupPosition(); } };
        LocationChanged += (_,_)=> { if(ready){CloseModalLauncher();CloseFloatingRail();CloseFloatingAddress();} };
        Splitter.DragCompleted += (_,_)=> { if(!HasManagedPersistentLatch){settings.SidebarWidth=RailColumn.Width.Value; SaveSettings();} };
        SystemEvents.UserPreferenceChanged += SystemPreferencesChanged;
        Closed+=(_,_)=>{
            ready=false;
            try
            {
                if (managedTemporaryWindow || HasManagedPersistentLatch)
                {
                    managedWindowClosed=true;
                    try { Surface.StopManagedAdmission(); }
                    finally { managedLifetime?.Cancel(); }
                }
                profile.Changed-=OnProfileChanged;
                profile.BookmarksChanged-=OnBookmarksChanged;
                if(profile.LastFocused==this)profile.LastFocused=null;
                bool hadTransferredTabs=profile.Windows.HasAssignedTabs(cursor);
                profile.Windows.Close(cursor);
                SystemEvents.UserPreferenceChanged-=SystemPreferencesChanged;
                CloseLauncher();
                Surface.Dispose();
                if(privateMode)profile.Dispose();else{
                    if(hadTransferredTabs)profile.Notify(this,true);
                    profile.Flush();
                }
                if(temporaryWebProfile!=null)CleanPrivateFiles(temporaryWebProfile);
            }
            finally
            {
                if (managedTemporaryWindow || HasManagedPersistentLatch) ManagedTemporaryRetirement=RetireManagedTemporaryWindowAsync();
            }
        };
    }

    private void CompleteWindowStartup()
    {
        ready=true;
        if(IsActive||profile.Windows.Foreground==null)FocusProfile();
        ApplyPreferences();Render();_=ShowActive();
        if(!settings.OnboardingComplete)Dispatcher.BeginInvoke(ShowWelcome,DispatcherPriority.ContextIdle);
    }

    private static void CleanPrivateFiles(string path){
        // Dedicated one-time WebView directory, never another Space's profile or downloaded files.
        _=Task.Run(async ()=>{
            for(int i=0;i<20;i++){
                try{ if(Directory.Exists(path))Directory.Delete(path,true);return; }
                catch(IOException){} catch(UnauthorizedAccessException){}
                await Task.Delay(250);
            }
        });
    }
    internal bool IsPrivateWindow=>privateMode;
    internal void OpenExternalAddress(string url){
        if (managedTemporaryWindow || HasManagedPersistentLatch) return;
        if(!ready){RoutedEventHandler? cb=null;cb=(_,_)=>{Loaded-=cb;OpenExternalAddress(url);};Loaded+=cb;return;}
        OpenUrl(url);
    }
    public void ConfigureDefaultBrowser(){
        if(ExcludesPublicIntegrations)return;
        if(MessageBox.Show(welcome??this,L("Register this copy of Lino for HTTP and HTTPS links and open Windows Default apps? You choose the default in Windows. Register again if you move the portable folder.","将此份 Lino 注册为 HTTP / HTTPS 链接的可选应用，并打开 Windows 默认应用设置？仍需你在 Windows 中选择。移动便携文件夹后请重新注册。"),"Lino",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        try{LaunchActivation.RegisterForCurrentUser();LaunchActivation.OpenDefaultAppsSettings();}
        catch(Exception e) when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException){LinoContentDialog.Notice(welcome??this,L("Could not register this copy of Lino","无法注册此份 Lino"),e.Message);}
    }
    private void NewPrivateWindow()=>OpenSpacePrivately(Space);
    private void OpenSpacePrivately(SpaceState template){
        if(HasManagedPersistentLatch||!session.Spaces.Contains(template))return;
        var other=new MainWindow(settings,template.Preferences);
        other.Show();
    }
    private void NewBrowserWindow(){if(!HasManagedPersistentLatch)((App)Application.Current).NewBrowserWindow();}
    private void Persist()=>profile.Persist();
    private void FocusProfile(){
        if(!HasManagedPersistentLatch)profile.LastFocused=this;
        profile.Windows.Focus(cursor);
        if(Active is {} tab && pages.TryGetValue(tab.Id.ToString(),out var current))
            RememberPage(current,tab);
        Persist();
    }
    private void SaveSettings(){if(!HasManagedPersistentLatch&&profile.SaveSettings())ProfileChanged();}
    private void ProfileChanged(){profile.Notify(this,true);ApplyPreferences();Render();}
    private void OnProfileChanged(MainWindow source,bool structure){
        if(!ready||source==this)return;
        if(!structure){QueueRender();return;}
        var catalog=session.Spaces.SelectMany(s=>s.Tabs.Select(t=>(t.Id,Space:s.Id))).ToDictionary(p=>p.Id,p=>p.Space);
        foreach(var (tab,owner) in rendererSpaces.ToArray())
            if(catalog.GetValueOrDefault(tab)!=owner||!profile.Windows.CanAccess(cursor,owner,tab))ReleaseRenderer(tab);
        ApplyPreferences();
        Render();
        if(shownTab!=Active?.Id)_=ShowActive();
    }
    private void ReleaseRenderer(Guid tab){
        Surface.CloseTab(tab.ToString());rendererSpaces.Remove(tab);pages.Remove(tab.ToString());icons.Remove(tab);iconBytes.Remove(tab);scale.Remove(tab);audio.Remove(tab);
    }
    private (string Url,string Title) LocalDetails(TabState tab){
        var state=pages.GetValueOrDefault(tab.Id.ToString());
        var url=state!=null&&IsWebUrl(state.Url)?state.Url:tab.Url;
        var title=!string.IsNullOrWhiteSpace(state?.Title)?state.Title:tab.Title;
        return (url,string.IsNullOrWhiteSpace(title)?HostTitle(url):title);
    }
    private void MakeControls()
    {
        void nav(string icon, string name, Action action, out Button button) { button=IconButton(icon,name,action); NavButtons.Children.Add(button); }
        sidebarToggle=IconButton("Sidebar",L("Toggle sidebar  ·  Ctrl+S","切换侧栏  ·  Ctrl+S"),ToggleSidebar);
        NavButtons.Children.Add(sidebarToggle);
        nav("Back",L("Go back  ·  Alt+Left","后退  ·  Alt+←"),Surface.Back,out back);
        nav("Forward",L("Go forward  ·  Alt+Right","前进  ·  Alt+→"),Surface.Forward,out forward);
        nav("Reload",L("Reload or stop","刷新或停止"),()=>{if(Active is {} a && pages.GetValueOrDefault(a.Id.ToString())?.IsLoading==true) Surface.Stop(); else Surface.Reload();},out reload);
        BindExtensionAction();
        ToolbarActions.Children.Add(MenuButton());
        AddressDisplay.Click += (_,_)=>EditAddress();
        BindAddressActions();
        AddressEdit.TextChanged+=(_,_)=> {if(AddressEdit.IsKeyboardFocusWithin)RefreshAddressSuggestions();};
        AddressEdit.PreviewKeyDown+=(_,e)=>{if(HandleAddressSuggestions(e.Key))e.Handled=true;};
        AddressEdit.KeyDown += (_,e)=> {
            if(e.Key==Key.Enter){e.Handled=true;SubmitInlineAddress(AddressEdit.Text);}
            else if(e.Key==Key.Escape){e.Handled=true;EndAddressEdit();}
        };
        AddressEdit.LostKeyboardFocus+=(_,_)=>EndAddressEdit();
        BindFindBar();
        DownloadsSlot.Children.Add(IconButton("Downloads",L("Downloads","下载"),()=>OpenLibrary("Downloads")));
        var createSpace=IconButton("Add",L("New Space","新建空间"),()=>SpaceEditor(null));
        var spaceOptions=new ContextMenu();
        AddMenu(spaceOptions,L("New Space","新建空间"),()=>SpaceEditor(null));
        AddMenu(spaceOptions,L("New Temporary Space in a window","在新窗口创建临时空间"),NewTemporarySpace);
        createSpace.ContextMenu=spaceOptions;
        AddSpaceSlot.Children.Add(createSpace);
        AttachHomeLauncher();
        ErrorTitle.Text=L("This page couldn’t be opened","无法打开此网页");
        RetryButton.Content=L("Try again","重试"); RetryButton.Click+=(_,_)=> { ErrorBox.Visibility=Visibility.Collapsed; _=ShowActive(retry:true); };
        BindManagedSpaceRecovery();
        BindHeldManagedStart();
    }

    private Button MenuButton()
    {
        Button? button=null;
        button=IconButton("More",L("Browser menu","浏览器菜单"),() =>
        {
            var menu=new ContextMenu{
                PlacementTarget=button,Placement=PlacementMode.Custom,
                CustomPopupPlacementCallback=LinoPopupChrome.Trail
            };
            MenuItem Item(string icon,string title,Action? action,string shortcut="",MenuItem? parent=null)
            {
                var item=new MenuItem{Header=title};
                if(shortcut.Length>0) item.InputGestureText=ShortcutBindings.Hint(settings.ShortcutOverrides,shortcut);
                var glyph=Glyph(icon,15);
                glyph.SetBinding(Control.ForegroundProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=item});
                item.Icon=glyph;
                if(action is not null) item.Click+=(_,_)=>action();
                if(parent is null) menu.Items.Add(item);
                else parent.Items.Add(item);
                return item;
            }
            if(HasManagedPersistentLatch)
            {
                Item("Add",L("New Tab","新建标签页"),OpenLauncher,"Ctrl+T");
                menu.IsOpen=true;
                return;
            }
            if(Active is { } currentTab)
            {
                var zoom=Item("Search",L("Zoom","缩放"),null);
                zoom.StaysOpenOnClick=true;
                var controls=new StackPanel{Orientation=Orientation.Horizontal};
                var label=new TextBlock{MinWidth=76,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center};
                void UpdateZoom()=>label.Text=$"{Math.Round(scale.GetValueOrDefault(currentTab.Id,1)*100)}%";
                void ChangeZoom(double delta,bool reset=false)
                {
                    if(Active?.Id!=currentTab.Id)return;
                    Zoom(delta,reset);UpdateZoom();
                }
                var minus=ToolWindow.CompactAction("−",L("Zoom out","缩小"),()=>ChangeZoom(-.1));
                var reset=ToolWindow.CompactAction("↺",L("Reset zoom","恢复默认缩放"),()=>ChangeZoom(0,true));
                var plus=ToolWindow.CompactAction("+",L("Zoom in","放大"),()=>ChangeZoom(.1));
                controls.Children.Add(minus);controls.Children.Add(label);controls.Children.Add(plus);controls.Children.Add(reset);
                zoom.Header=controls;UpdateZoom();
            }
            if(!privateMode)
            {
                var proxy=Item("Globe",L("Proxy for this Space…","此空间的代理…"),null);
                var routeSpace=Space;
                var prefs=routeSpace.Preferences;
                var currentRoute=SavedProxyProfiles.EffectiveRoute(prefs,settings.SavedProxies);
                var haveSaved=Guid.TryParse(prefs.GetValueOrDefault(SavedProxyProfiles.Preference),out var selectedId);
                var systemSelected=!haveSaved&&!prefs.ContainsKey(ProxyEndpoint.Preference)&&!currentRoute.Broken;
                proxy.InputGestureText=currentRoute.Broken?L("Unavailable","不可用"):systemSelected?L("System","系统"):
                    haveSaved?settings.SavedProxies.FirstOrDefault(p=>p.Id==selectedId)?.Name??L("Unavailable","不可用"):L("Manual","手动");
                void RouteItem(string label,Guid? id,bool useSystem,bool active)
                {
                    var choice=Item("Globe",label,()=>OpenSpaceProxySelection(routeSpace,id,useSystem),parent:proxy);
                    choice.IsCheckable=true;choice.IsChecked=active;
                }
                RouteItem(L("Use system proxy settings","跟随系统代理"),null,true,systemSelected);
                foreach(var node in settings.SavedProxies.OrderBy(n=>n.Name,StringComparer.CurrentCultureIgnoreCase))
                    RouteItem(node.Name,node.Id,false,haveSaved&&selectedId==node.Id&&!currentRoute.Broken);
                RouteItem(L("Manual endpoint…","手动代理地址…"),null,false,!haveSaved&&!systemSelected&&!currentRoute.Broken);
                proxy.Items.Add(new Separator());
                Item("Settings",L("Manage proxy nodes…","管理代理节点…"),()=>{
                    settings.SettingsSection="proxies";SaveLibraryPreferences(broadcast:false);OpenSettings();
                },parent:proxy);
                Item("Settings",L("Privacy and connection settings…","隐私与连接设置…"),OpenSpaceProxy,parent:proxy);
                if(!ExcludesPublicIntegrations)
                    Item("Lock",L("Passwords","密码"),()=>{
                        settings.SettingsSection="passwords";SaveLibraryPreferences(broadcast:false);OpenSettings();
                    });
            }
            if(Active!=null)Item("Link",L("Copy URL","复制链接"),CopyActiveAddress,"Ctrl+Shift+C");
            menu.Items.Add(new Separator());
            var browser=Item("Tab",L("Browser","浏览器"),null);
            Item("Add",L("New Tab","新建标签页"),OpenLauncher,"Ctrl+T",browser);
            Item("Tab",L("New Window","新建窗口"),NewBrowserWindow,"Ctrl+N",browser);
            Item("Lock",L("New Private Window","新建隐私窗口"),NewPrivateWindow,"Ctrl+Shift+N",browser);
            if(!privateMode)Item("Tab",L("New Temporary Space in a window","在新窗口创建临时空间"),NewTemporarySpace,parent:browser);
            Item("Reload",L("Reopen closed tab","恢复关闭的标签页"),Reopen,"Ctrl+Shift+T",browser);
            if(!privateMode)
            {
                browser.Items.Add(new Separator());
                Item("History",L("History","历史记录"),()=>OpenLibrary("History"),"Ctrl+H",browser);
                Item("Bookmark",L("Bookmarks","书签"),()=>OpenLibrary("Bookmarks"),"Ctrl+Shift+O",browser);
                Item("Downloads",L("Downloads","下载"),()=>OpenLibrary("Downloads"),"Ctrl+J",browser);
            }
            if(Active is {} tab)
            {
                var page=Item("Tab",L("Page","页面"),null);
                var (address,pageTitle)=LocalDetails(tab);
                if(!privateMode&&IsWebUrl(address))
                    Item("Star",L("Add page to favorites","将此页加入收藏"),()=>AddTabToFavorites(tab,null),parent:page);
                Item("Search",L("Find in page","在页面中查找"),OpenFind,"Ctrl+F",page);
            }
            var view=Item("Sidebar",L("View","显示"),null);
            Item("Sidebar",L("Toggle sidebar","显示或隐藏侧栏"),ToggleSidebar,"Ctrl+S",view);
            if(!settings.ShowSidebar)
                Item("Sidebar",L("Preview sidebar","临时打开侧栏"),ToggleFloatingRail,"Ctrl+Shift+S",view);
            Item("Tab",L("Toggle toolbar","显示或隐藏工具栏"),ToggleToolbar,"Ctrl+Shift+D",view);
            Item("Globe",settings.ShowFullAddress?L("Hide Full URL","隐藏完整网址"):L("Show Full URL","显示完整网址"),ToggleFullAddress,parent:view);
            Item("FullScreen",L("Full screen","全屏"),ToggleFullScreen,"F11",view);
            if(!ExcludesPublicIntegrations)Item("Globe",L("Extensions","扩展"),OpenExtensionSettings);
            if(!privateMode)
            {
                var managed=Item("Globe",L("Advanced managed routing","高级托管代理"),null);
                if(CanOfferManagedTemporarySpace)
                    Item("Tab",L("Managed Temporary Space (experimental)","托管临时空间（实验性）"),NewManagedTemporarySpace,parent:managed);
                if(CanReserveManagedSpace(Space) && CurrentReservableManagedRoute(Space) is { } route)
                {
                    Item("Globe",L("Reserve managed proxy and quit (experimental)…","预留托管代理并退出（实验性）…"),ReserveCurrentManagedSpace,parent:managed);
                    var choices=ReservableManagedChains(route);
                    if(choices.Count!=0)
                    {
                        var chains=Item("Globe",L("Reserve a saved two-hop proxy (experimental)","预留已保存的双跳代理（实验性）"),null,parent:managed);
                        foreach(var choice in choices)
                            Item("Globe",choice.Chain.Name,()=>ReserveCurrentManagedSpaceChain(choice),parent:chains);
                    }
                }
                if(ManagedPersistentAdvancedEnabled && CanReserveManagedSpace(Space) && ManagedRecoveryRoutes().Length==0)
                    Item("Globe",L("Add a saved ordinary recovery proxy before reserving an advanced route…","预留高级代理前，请先添加普通恢复代理…"),OpenSettings,parent:managed);
                var advanced=ReservableAdvancedNodes(ManagedPersistentAdvancedEnabled);
                if(advanced.Count!=0)
                {
                    var nodes=Item("Globe",L("Reserve a saved advanced proxy","预留已保存高级代理"),null,parent:managed);
                    foreach(var choice in advanced)
                        Item("Globe",AdvancedNodeDisplay(choice.Node),()=>ReserveCurrentManagedAdvanced(choice,ManagedPersistentAdvancedEnabled),parent:nodes);
                }
                var mixed=ReservableMixedChains(ManagedPersistentMixedEnabled);
                if(mixed.Count!=0)
                {
                    var pairs=Item("Globe",L("Reserve a saved HTTP/VLESS pair","预留已保存 HTTP/VLESS 双跳链"),null,parent:managed);
                    foreach(var choice in mixed)
                        Item("Globe",choice.Chain.Name,()=>ReserveCurrentManagedMixed(choice,ManagedPersistentMixedEnabled),parent:pairs);
                }
                if(managed.Items.Count==0)menu.Items.Remove(managed);
                menu.Items.Add(new Separator());
                Item("Settings",L("Settings","设置"),OpenSettings,"Ctrl+Comma");
            }
            menu.IsOpen=true;
        });
        return button;
    }
    private static bool IsWebUrl(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var u)&&u.Scheme is "https" or "http";
    private static string DisplayTitle(TabState t)=>string.IsNullOrWhiteSpace(t.Title)?HostTitle(t.Url):t.Title;
    private static string HostTitle(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var u)&&u.Host.Length>0?u.Host:url;
    private readonly Dictionary<string,BrowserPrivacy> spacePrivacy=new();
    private void ApplyPreferences(){ ApplyTheme(); PlaceRail(); ClampRail();spacePrivacy.Clear();foreach(var s in session.Spaces)spacePrivacy[s.Id.ToString()]=BrowserPrivacy.FromPreferences(s.Preferences);Surface.RefreshScriptletPolicies();RefreshAgentHost();RefreshMedia(); }
    private void ActivateMediaTab(Guid id){
        var owner=session.Spaces.FirstOrDefault(s=>s.Tabs.Any(t=>t.Id==id));
        if(owner==null||!profile.Windows.CanAccess(cursor,owner.Id,id)||HasManagedPersistentLatch&&managedPersistentSpaceId!=owner.Id)return;
        profile.Windows.Select(cursor,owner.Id,id);Persist();Render();_=ShowActive();
    }
    internal int ImportPinnedTabs(Guid spaceId,string file){
        if(ExcludesPublicIntegrations)throw new InvalidOperationException("This window does not import into the browser profile.");
        int imported=store.ImportPinnedTabs(session,spaceId,file);
        if(imported>0)ProfileChanged();
        return imported;
    }
    private async Task<string?> CreatePopupTarget(string key){
        if(!ready||!Guid.TryParse(key,out var id)||session.Spaces.FirstOrDefault(s=>s.Id==id) is not {} owner||
            (HasManagedPersistentLatch ? !CanUseManagedPersistentSpace(id) : !privateMode&&profile.IsSpaceRendererBlocked(id)))return null;
        EndAddressEdit();CloseFloatingAddress();
        var t=new TabState{Url="about:blank",Title=L("New Tab","新建标签页")};
        owner.Tabs.Insert(0,t);profile.Windows.OwnNewTab(cursor,owner.Id,t.Id);profile.Windows.Select(cursor,owner.Id,t.Id);ProfileChanged();
        CloseLauncher();CloseFind();ErrorBox.Visibility=Visibility.Collapsed;
        shownTab=t.Id;rendererSpaces[t.Id]=owner.Id;
        return await Surface.ShowAsync(key,t.Id.ToString(),null) ? t.Id.ToString() : null;
    }
    private void PlaceRail(){
        var definitions=ShellGrid.ColumnDefinitions;
        bool right=definitions.IndexOf(RailColumn)==2;
        if(right!=settings.SidebarRight){
            var page=definitions[right?0:2];definitions.Clear();
            definitions.Add(settings.SidebarRight?page:RailColumn);definitions.Add(GutterColumn);definitions.Add(settings.SidebarRight?RailColumn:page);
            CloseFloatingRail();
            Grid.SetColumn(RailPane,settings.SidebarRight?2:0);Grid.SetColumn(Card,settings.SidebarRight?0:2);
            Grid.SetColumn(ToolbarDock,settings.SidebarRight?0:2);
            SetPageInsets();
        }
    }
    private void ApplyLanguage(){
        if(settings.Language is "en" or "zh-Hans") CultureInfo.CurrentUICulture=CultureInfo.GetCultureInfo(settings.Language);
    }
    private void ClampRail(){
        RailColumn.MaxWidth=Math.Max(260, Math.Min(480,ActualWidth*.35));
        bool visible=EffectiveSidebar&&!fullscreen;
        RailColumn.MinWidth=visible?260:0;
        RailColumn.Width=new GridLength(visible?Math.Clamp(settings.SidebarWidth,260,RailColumn.MaxWidth):0);
        GutterColumn.Width=new GridLength(visible?3:0);
        Splitter.Visibility=visible&&!HasManagedPersistentLatch?Visibility.Visible:Visibility.Collapsed;
        UpdateRailMonitoring();
        RailPane.Visibility=visible||FloatingRailOpen?Visibility.Visible:Visibility.Collapsed;
        SetPageInsets();
    }
    private void ToggleSidebar(){ if(HasManagedPersistentLatch)return; settings.ShowSidebar=!settings.ShowSidebar; if(!settings.ShowSidebar)DismissDownloadsRail(); SaveSettings(); }
    private void ToggleToolbar(){ if(HasManagedPersistentLatch)return; settings.ShowToolbar=!settings.ShowToolbar; SaveSettings(); }
    private void SystemPreferencesChanged(object sender,UserPreferenceChangedEventArgs e){
        if(ready)Dispatcher.BeginInvoke(()=>{ if(ready)ApplyTheme(); });
    }

    private void QueueRender(){
        if(renderQueued||!ready)return;
        renderQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            renderQueued=false;
            Render();
        }));
    }

    private void Render()
    {
        if(!ready)return;
        var active=Active;
        bool showToolbar=DockedAddressVisible;
        sidebarToggle.Visibility=HasManagedPersistentLatch?Visibility.Collapsed:Visibility.Visible;
        UpdateAddressHost();
        SetPageInsets();
        UpdateRailMonitoring();
        CaptionSidebarPreview.Visibility=!HasManagedPersistentLatch&&!fullscreen&&!EffectiveSidebar&&!showToolbar?Visibility.Visible:Visibility.Collapsed;
        if(CaptionSidebarPreview.IsVisible)
            CaptionSidebarPreview.ToolTip=L("Preview sidebar  ·  ","临时打开侧栏  ·  ")+ShortcutBindings.Hint(settings.ShortcutOverrides,"Ctrl+Shift+S");
        RailHeaderLeft.Children.Clear();RailHeaderRight.Children.Clear();CompactAddressSlot.Children.Clear();compactAddressField=null;compactAddressCopy=null;
        // A docked toolbar keeps the same toggle at the fixed left caption;
        // only the Space identity appears/disappears with the sidebar.
        bool toggleInCaption=showToolbar&&!fullscreen&&!HasManagedPersistentLatch;
        var toggleSlot=toggleInCaption?CaptionSidebarToggleSlot:NavButtons;
        if(!ReferenceEquals(sidebarToggle.Parent,toggleSlot))
        {
            if(sidebarToggle.Parent is Panel oldToggleParent)oldToggleParent.Children.Remove(sidebarToggle);
            toggleSlot.Children.Insert(0,sidebarToggle);
        }
        RailHeaderLeft.Margin=new Thickness(toggleInCaption&&EffectiveSidebar&&!settings.SidebarRight?34:0,0,0,0);
        UpdateAddressCapsuleInsets();
        var railName=new DockPanel { Margin=new Thickness(4,0,6,0),MaxWidth=settings.SidebarRight&&showToolbar?66:128 };
        if (Space.Icon!="•"){
            var icon=SpaceEmoji.Create(Space.Icon,16);icon.Margin=new Thickness(0,0,5,0);
            DockPanel.SetDock(icon,Dock.Left);railName.Children.Add(icon);
        }
        var railText=Label(Space.Name,12,"Secondary");railText.FontWeight=FontWeights.SemiBold;railName.Children.Add(railText);
        if(showToolbar){
            if(privateMode||session.Spaces.Count>1||Space.Icon!="•"||Space.Name!="Default")RailHeaderLeft.Children.Add(railName);
        }
        if(!showToolbar){
            if(!HasManagedPersistentLatch)
                RailHeaderLeft.Children.Add(IconButton("Sidebar",L("Toggle sidebar","切换侧栏"),ToggleSidebar));
            if(active!=null) {RailHeaderLeft.Children.Add(IconButton("Back",L("Go back","后退"),Surface.Back));RailHeaderLeft.Children.Add(IconButton("Forward",L("Go forward","前进"),Surface.Forward));}
            else if(settings.ShowSidebar&&!privateMode&&(!settings.SidebarRight||!CaptionIdentity.IsVisible))
            {
                var identity=Label("Lino",12,"LinoTextPrimary");
                identity.Margin=new Thickness(4,0,0,0);identity.IsHitTestVisible=false;
                RailHeaderLeft.Children.Add(identity);
            }
            RailHeaderRight.Children.Add(MenuButton());
            if(!EffectiveToolbar)BuildCompactAddress();
        }
        animateTabIndicator=active!=null && active.Id!=lastActiveIndicator;
        lastActiveIndicator=active?.Id;
        Pinned.Children.Clear();TabList.Children.Clear();
        if (privateMode || renderedFavorites != (Space.Id, Active?.Id, settings.Language)) RenderFavorites();
        Pinned.Visibility=privateMode?Visibility.Collapsed:Visibility.Visible;
        SpaceDock.Visibility=privateMode||HasManagedPersistentLatch?Visibility.Collapsed:Visibility.Visible;
        var pins=VisibleTabs(Space).Where(t=>t.Kind==TabKind.Pinned).ToList();
        if(pins.Count==0)Pinned.Children.Add(DropHint(TabKind.Pinned));else foreach(var t in pins)Pinned.Children.Add(TabRow(t));
        var newTab=new Button{Content=Inline("Add",L("New Tab","新建标签页"),13,"LinoTextPrimary"),HorizontalContentAlignment=HorizontalAlignment.Left,Height=36};newTab.SetResourceReference(StyleProperty,"ChromeButton");newTab.Click+=(_,_)=>OpenLauncher();TabList.Children.Add(newTab);
        foreach(var t in VisibleTabs(Space).Where(t=>t.Kind==TabKind.Normal)) TabList.Children.Add(TabRow(t));
        if(!privateMode)WireDrop(Pinned,TabKind.Pinned);WireDrop(TabList,TabKind.Normal);WireDrop(RailScroll,TabKind.Normal);
        SpaceButtons.Children.Clear();
        foreach(var s in session.Spaces.Where(_=>!HasManagedPersistentLatch)){
            var emoji=SpaceEmoji.Create(s.Icon,20);
            var dockItem=new Grid {Height=32,Width=32};
            dockItem.Children.Add(emoji);
            var b=new Button{Content=dockItem,Padding=new Thickness(0),Width=32,Height=32,Margin=new Thickness(2,0,2,0),ToolTip=s.Name};
            b.SetResourceReference(StyleProperty,"ChromeButton");
            if(s.Id==Space.Id)
            {
                var underline=new Border{Height=2,Width=12,CornerRadius=new CornerRadius(1),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,2)};
                underline.SetResourceReference(Border.BackgroundProperty,"LinoAccent");dockItem.Children.Add(underline);
                b.SetResourceReference(BackgroundProperty,"LinoStateHover");
            }
            AutomationProperties.SetName(b,s.Name);
            b.Click+=(_,_)=>{ if(s.Id!=Space.Id)SwitchSpace(s); };
            var m=new ContextMenu();AddMenu(m,L("Edit Space","编辑空间"),()=>SpaceEditor(s));
            if(!privateMode){
                AddMenu(m,L("Duplicate Space","复制空间"),()=>DuplicateSpace(s));
                AddMenu(m,L("Open this Space privately","在隐私窗口打开此空间"),()=>OpenSpacePrivately(s));
                AddMenu(m,L("New Temporary Space","新建临时空间"),NewTemporarySpace);
            }
            m.Items.Add(new Separator());
            AddMenu(m,L("Delete Space","删除空间"),()=>RemoveSpace(s),session.Spaces.Count>1); b.ContextMenu=m;
            SpaceButtons.Children.Add(b);
        }
        Home.Visibility=IsHomePage(active)?Visibility.Visible:Visibility.Collapsed;
        Surface.Visibility=!IsHomePage(active)&&ErrorBox.Visibility!=Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
        DrawShortcuts();UpdateNav();
    }
    private async Task ShowActive(bool retry=false)
    {
        if (managedTemporaryWindow&&!ready) return;
        var t=Active;
        if(!privateMode&&profile.IsManagedSpaceReserved(Space.Id)&&!CanUseManagedPersistentSpace(Space.Id))
        {
            if(videoFullscreen)SetFrameFullscreen(false,contentOwned:true);
            EndAddressEdit();
            CloseFloatingAddress();
            shownTab=null;
            Surface.ClearSelection();
            Surface.Visibility=Visibility.Collapsed;
            ErrorText.Text=L("This Space is reserved for a managed proxy. Ordinary browsing is blocked.",
                "该空间已为托管代理保留，不能使用普通浏览。");
            ErrorBox.Visibility=Visibility.Visible;
            if(ManagedNormalSpaceMenuEnabled) ShowManagedSpaceRecovery();
            return;
        }
        if(ManagedSpaceRecovery.Visibility==Visibility.Visible)
        {
            ManagedSpaceRecovery.Visibility=Visibility.Collapsed;
            ClearHeldManagedArchive();
            RetryButton.Visibility=Visibility.Visible;
            ErrorTitle.Text=L("This page couldn’t be opened","无法打开此网页");
        }
        if(t!=null&&!privateMode&&profile.IsSpaceRendererBlocked(Space.Id)&&!CanUseManagedPersistentSpace(Space.Id))return;
        if(videoFullscreen&&shownTab!=t?.Id)SetFrameFullscreen(false,contentOwned:true);
        if(shownTab!=t?.Id){EndAddressEdit();CloseFloatingAddress();}
        shownTab=t?.Id;CloseFind();CloseLauncher();ErrorBox.Visibility=Visibility.Collapsed;
        if(IsHomePage(t)){ Surface.ClearSelection(); Surface.Visibility=Visibility.Collapsed; UpdateHomeClock(); return; }
        Surface.Visibility=Visibility.Visible;
        rendererSpaces[t!.Id]=Space.Id;
        try{
            if(!await Surface.ShowAsync(Space.Id.ToString(),t.Id.ToString(),t.Url))return;
            if(ready&&Active==t){if(retry)Surface.Reload();else RefreshContentFullscreen(t.Id.ToString());}
        }
        catch(Exception e){ if(ready&&Active==t){ErrorText.Text=e.Message;ErrorBox.Visibility=Visibility.Visible;} }
    }
    private void UpdateNav(){
        UpdateExtensionAction();
        var t=Active;
        var state=t==null?null:pages.GetValueOrDefault(t.Id.ToString());
        back.IsEnabled=state?.CanGoBack==true; forward.IsEnabled=state?.CanGoForward==true; reload.IsEnabled=t!=null&&!IsNewTab(t);
        reload.Content=Glyph(state?.IsLoading==true?"Close":"Reload");
        var info=t==null?default:LocalDetails(t);
        RefreshAddressChrome(t);
        Title=(t==null?"Lino":info.Title+" · Lino")+(temporarySpaceWindow?L("  ·  Temporary Space","  ·  临时空间"):privateMode?L("  ·  Private","  ·  隐私浏览"):"");
    }
    private void OnPage(TabPageState state)
    {
        if(!ready || !Guid.TryParse(state.TabId,out var id) || !Guid.TryParse(state.SpaceId,out var spaceId))return;
        var owner=session.Spaces.FirstOrDefault(x=>x.Id==spaceId);
        var tab=owner?.Tabs.FirstOrDefault(x=>x.Id==id);
        if(owner==null||tab==null||rendererSpaces.GetValueOrDefault(id)!=spaceId||!CanWriteWindowSpace(spaceId)||!profile.Windows.CanAccess(cursor,spaceId,id))return;
        pages.TryGetValue(state.TabId,out var old);
        pages[state.TabId]=state;
        var titleChanged=RememberPage(state,tab);
        if(!privateMode&&(!HasManagedPersistentLatch||profile.Windows.CanWrite(cursor,id))&&
            IsWebUrl(state.Url)&&!state.IsLoading&&string.IsNullOrEmpty(state.Error)&&(old?.IsLoading==true||old?.Url!=state.Url))
            store.RecordVisit(owner.Id,state.Url,LocalDetails(tab).Title);
        if(titleChanged||old?.Title!=state.Title||old?.Url!=state.Url)
            if(owner.Id==Space.Id)QueueRender();
        if(Active==tab){
            UpdateNav();
            SyncFindNavigation(state,old);
            if(!string.IsNullOrEmpty(state.Error)){
                if(videoFullscreen)Dispatcher.BeginInvoke(()=>{
                    if(ready&&Active==tab&&videoFullscreen&&pages.GetValueOrDefault(state.TabId)?.Error==state.Error)
                        SetFrameFullscreen(false,contentOwned:true);
                });
                Surface.Visibility=Visibility.Collapsed;ErrorText.Text=NavigationFailureText.Format(state.Error,Chinese);ErrorBox.Visibility=Visibility.Visible;
            }
            else {ErrorBox.Visibility=Visibility.Collapsed;Surface.Visibility=Visibility.Visible;}
        }
    }
    private bool RememberPage(TabPageState state,TabState tab){
        if(!profile.Windows.CanWrite(cursor,tab.Id)||!IsWebUrl(state.Url))return false;
        bool changed=false;
        if(tab.Url!=state.Url){tab.Url=state.Url;changed=true;}
        if(!string.IsNullOrWhiteSpace(state.Title)&&state.Title!=tab.Title){tab.Title=state.Title;changed=true;}
        if(changed)profile.Notify(this,false);
        return changed;
    }
    private void SelectTab(TabState t){
        if(Active==t||!profile.Windows.CanAccess(cursor,Space.Id,t.Id)||HasManagedPersistentLatch&&(!Space.Tabs.Contains(t)||!CanUseManagedPersistentSpace(Space.Id)))return;
        profile.Windows.Select(cursor,Space.Id,t.Id);EndAddressEdit();Persist();Render();_=ShowActive();
    }
    private void OpenUrl(string url,SpaceState? owner=null){
        if(!CanWriteWindowSpace((owner??Space).Id) ||
            HasManagedPersistentLatch && owner!=null && !ReferenceEquals(owner,Space))return;
        if (managedTemporaryWindow&&!ready) return;
        if(AddressBar.Resolve(url,settings,Space) is not { } uri)return;
        OpenTab(owner??Space, new TabState{Url=uri.AbsoluteUri,Title=HostTitle(uri.AbsoluteUri)});
    }
    private void OpenTab(SpaceState owner, TabState t){
        owner.Tabs.Insert(0,t);profile.Windows.OwnNewTab(cursor,owner.Id,t.Id);profile.Windows.Select(cursor,owner.Id,t.Id);ProfileChanged();_=ShowActive();
    }
    private void SwitchSpace(SpaceState s){
        if(HasManagedPersistentLatch||!session.Spaces.Contains(s))return;
        profile.Windows.Select(cursor,s.Id,cursor.SelectedTab(s.Id));Persist();Render();_=ShowActive();
    }
    private void CloseTab(TabState t){
        if(!CanWriteWindowSpace(Space.Id)||!profile.Windows.CanAccess(cursor,Space.Id,t.Id))return;
        int idx=Space.Tabs.IndexOf(t);if(idx<0)return;
        var selected=Active==t;
        var (url,title)=LocalDetails(t);t.Url=url;t.Title=title;
        closedTabs.Push((Space.Id,t));Space.Tabs.RemoveAt(idx);ReleaseRenderer(t.Id);
        if(selected)profile.Windows.Select(cursor,Space.Id,VisibleTabs(Space).SkipWhile(tab=>Space.Tabs.IndexOf(tab)<idx).FirstOrDefault()?.Id??VisibleTabs(Space).LastOrDefault()?.Id);
        ProfileChanged();if(selected)_=ShowActive();
    }
    private void Reopen(){
        while(closedTabs.TryPop(out var last)){
            if(session.Spaces.FirstOrDefault(s=>s.Id==last.Owner) is not {} owner)continue;
            if(!CanWriteWindowSpace(owner.Id))continue;
            if(session.Spaces.Any(s=>s.Tabs.Any(t=>t.Id==last.Tab.Id)))continue;
            owner.Tabs.Insert(0,last.Tab);profile.Windows.OwnNewTab(cursor,owner.Id,last.Tab.Id);profile.Windows.Select(cursor,owner.Id,last.Tab.Id);ProfileChanged();_=ShowActive();return;
        }
    }
    private void MoveTab(TabState t,SpaceState dest){
        var source=Space;
        if(HasManagedPersistentLatch||!CanWriteWindowSpace(source.Id)||!CanWriteWindowSpace(dest.Id)||
            source.Id==dest.Id||!session.Spaces.Contains(dest)||!profile.Windows.CanAccess(cursor,source.Id,t.Id)||!source.Tabs.Remove(t))return;
        ReleaseRenderer(t.Id);
        if(cursor.SelectedTab(source.Id)==t.Id)profile.Windows.Select(cursor,source.Id,VisibleTabs(source).FirstOrDefault()?.Id);
        dest.Tabs.Insert(0,t);
        ProfileChanged();_=ShowActive();
    }
    private void SetKind(TabState t,TabKind kind){if(IsNewTab(t)||!CanWriteWindowSpace(Space.Id)||!profile.Windows.CanAccess(cursor,Space.Id,t.Id))return;t.Kind=kind;t.SavedUrl=kind==TabKind.Normal?null:t.SavedUrl??LocalDetails(t).Url;ProfileChanged();}
    private void RemoveSpace(SpaceState s){
        if(HasManagedPersistentLatch||!CanWriteWindowSpace(s.Id))return;
        if(!CanDeleteSpaceWithExtensions(s.Id))
        {
            MessageBox.Show(this,L("Finish native extension changes, disable extensions and explicitly remove their Space copies before deleting this Space.",
                "\u8bf7\u5148\u5b8c\u6210\u6269\u5c55\u64cd\u4f5c\uff0c\u7981\u7528\u6269\u5c55\u5e76\u663e\u5f0f\u6e05\u7406\u6b64\u7a7a\u95f4\u7684\u6269\u5c55\u526f\u672c\uff0c\u7136\u540e\u5220\u9664\u7a7a\u95f4\u3002"),"Lino",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        if(session.Spaces.Count<=1||MessageBox.Show(this,L($"Delete “{s.Name}”, its tabs, history, bookmarks, download records and local vault entries? Downloaded files are not removed.",$"删除“{s.Name}”及其标签、历史、书签、下载记录和本地保管库记录？已下载的文件不会被删除。"),"Lino",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        foreach(var t in s.Tabs)ReleaseRenderer(t.Id);
        session.Spaces.Remove(s);ProfileChanged();_=ShowActive();
    }
    private void EditAddress(){
        if(IsHomePage(Active)){FocusHomeSearch();return;}
        CloseLauncher();
        if(FloatingAddressOpen||DockedAddressVisible){BeginInlineAddressEdit();return;}
        if(!OpenFloatingAddress(edit:true))OpenLauncher(edit:true);
    }
    private void EndAddressEdit(){addressEditingTarget=null;CloseAddressSuggestions();AddressEdit.Visibility=Visibility.Collapsed;AddressDisplay.Visibility=Visibility.Visible;AddressCopy.Visibility=Active==null?Visibility.Collapsed:Visibility.Visible;}
    private void OpenLibrary(string section){if(ExcludesPublicIntegrations)return;if(section=="Downloads"){OpenDownloadsRail();return;}LibraryWindows.Show(this,store,Space.Id,section,url=>OpenUrl(url),()=>NotifySpaceBookmarksChanged(Space.Id));DrawShortcuts();}
    private void OpenSettings(){if(ExcludesPublicIntegrations)return;LibraryWindows.Settings(this,store,settings,Space,ProfileChanged);}
}
