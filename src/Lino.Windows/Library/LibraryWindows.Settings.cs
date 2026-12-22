using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Agent;
using Microsoft.Web.WebView2.Core;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;

internal static partial class LibraryWindows
{
    private sealed record AgentWorkspaceChoice(Guid? Id,string Label,bool Available=true);
    private static string L(string en,string zh) => MainWindow.L(en,zh);
    internal static void Settings(MainWindow owner, BrowserStore store, BrowserSettings settings, SpaceState space, Action onSaved)
    {
        var w = new ToolWindow(owner,L("Settings","设置"));
        string general=L("General","通用"), spaces=L("Spaces","空间"), shortcuts=L("Shortcuts","快捷键"), search=L("Search","搜索");
        var tabs=new Dictionary<string,Action>();
        var selectedSpace=space;
        Func<bool>? proxyDraftDirty=null;
        bool DiscardProxyDraft()
        {
            if(proxyDraftDirty?.Invoke()==true &&
                MessageBox.Show(w,L("Discard unsaved proxy edits?","放弃未保存的代理修改？"),
                    L("Unsaved changes","未保存的修改"),MessageBoxButton.YesNo,MessageBoxImage.Question,
                    MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
            proxyDraftDirty=null;return true;
        }
        w.Closing+=(_,e)=>{if(!DiscardProxyDraft())e.Cancel=true;};
        void Save() => owner.SaveLibraryPreferences(broadcast:true);
        void SaveSpace() { onSaved(); }
        void Section(string key,string name,string icon,Action render)
        {
            void Select()
            {
                if(!DiscardProxyDraft())return;
                if(settings.SettingsSection!=key){settings.SettingsSection=key;owner.SaveLibraryPreferences(broadcast:false);}
                render();
            }
            tabs[key]=Select;w.AddSection(name,icon,Select);
        }
        bool Pref(SpaceState target,string key,bool fallback) => target.Preferences.TryGetValue(key,out var val) && bool.TryParse(val,out var on) ? on : fallback;
        StackPanel Open(string name, string subtitle)
        {
            w.Section(name,subtitle);
            var list = new StackPanel();
            w.Body.Children.Add(Scroller(list));
            return list;
        }
        void Heading(StackPanel list,string name)
        {
            var t=Label(name,13,true); t.Margin=new Thickness(0,list.Children.Count==0 ? 0 : 20,0,6);
            AutomationProperties.SetHeadingLevel(t,AutomationHeadingLevel.Level2); if(list.Children.Count>0){var divider=new Border{Height=1,Margin=new Thickness(0,7,0,0)};divider.SetResourceReference(Border.BackgroundProperty,"LinoSeparator");list.Children.Add(divider);} list.Children.Add(t);
        }
        void Hint(StackPanel list,string description)
        {
            var t=Label(description,12,muted:true); t.Margin=new Thickness(0,5,0,8); list.Children.Add(t);
        }
        void Switch(StackPanel list,string name,bool initial,Action<bool> update,string? glyph=null)
        {
            var c=new CheckBox { Content=Label(name,14), IsChecked=initial, VerticalContentAlignment=VerticalAlignment.Center };
            SwitchStyle(c);
            AutomationProperties.SetName(c,name); c.Click+=(_,_)=>update(c.IsChecked==true); list.Children.Add(SettingsCard(c,glyph:glyph));
        }
        void Choice(StackPanel list, string label, string current, IEnumerable<(string Key,string Name)> values,
            Action<string> change,string glyph,string? description=null)
        {
            var options=values.Select(v=>KeyValuePair.Create(v.Key,v.Name)).ToArray();
            var choice=new ComboBox { ItemsSource=options, DisplayMemberPath="Value", SelectedValuePath="Key",
                MinWidth=110,MaxWidth=152,MinHeight=32,HorizontalAlignment=HorizontalAlignment.Right };
            choice.SelectedValue=options.FirstOrDefault(v=>v.Key.Equals(current,StringComparison.OrdinalIgnoreCase)).Key ?? options[0].Key;
            AutomationProperties.SetName(choice,label);
            choice.SelectionChanged+=(_,_)=>{if(choice.SelectedValue is string key)change(key);};
            var text=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            text.Children.Add(Label(label,14));
            if(description!=null)text.Children.Add(Label(description,12,muted:true));
            list.Children.Add(SettingsCard(text,choice,glyph));
        }
        void General()
        {
            var p=Open(general,L("Appearance and everyday browsing.","外观与日常浏览。")); Heading(p,L("Appearance","外观"));
            Choice(p,L("Theme","颜色模式"),settings.Theme,[("System",L("Follow Windows","跟随 Windows")),("Light",L("Light","浅色")),("Dark",L("Dark","深色"))],
                v=>{settings.Theme=v;Save();},"Appearance");
            Choice(p,L("Interface language","界面语言"),settings.Language,[("System",L("Follow Windows","跟随 Windows")),("en","English"),("zh-Hans","简体中文")],
                v=>{settings.Language=v;Save();},"Globe",L("Applies on restart.","重启后生效。"));
            Heading(p,L("Browser window","浏览器窗口"));
            Switch(p,L("Place sidebar on the right","将侧栏放在右侧"),settings.SidebarRight,v=>{settings.SidebarRight=v;Save();},"Sidebar");
            Switch(p,L("Restore the previous session on startup","启动时恢复上次会话"),settings.RestoreSession,v=>{settings.RestoreSession=v;Save();},"History");
            Switch(p,L("Show sidebar","显示侧栏"),settings.ShowSidebar,v=>{ settings.ShowSidebar=v;Save();},"Sidebar");
            Switch(p,L("Show address toolbar","显示地址工具栏"),settings.ShowToolbar,v=>{settings.ShowToolbar=v;Save();},"Tab");
            var defaults=Button(L("Open settings","打开设置"),owner.ConfigureDefaultBrowser);
            AutomationProperties.SetName(defaults,L("Default browser in Windows","Windows 默认浏览器"));
            p.Children.Add(SettingsCard(Label(L("Default browser in Windows","Windows 默认浏览器"),13,true),defaults,"Globe"));
            var welcome=Button(L("Open welcome","打开引导"),()=>{w.Close();owner.ShowWelcome();});
            p.Children.Add(SettingsCard(Label(L("First-run guide","初次使用引导"),13,true),welcome,"Enter"));
            Heading(p,L("Performance","性能"));
            var sleepValues=new[]{0,1,5,10,15,30,60}.Select(minutes=>
                (minutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                 minutes==0?L("Never","从不"):L($"{minutes} min",$"{minutes} 分钟")));
            Choice(p,L("Sleep background tabs","后台标签页休眠"),
                settings.BackgroundTabSleepMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),sleepValues,
                value=>{settings.BackgroundTabSleepMinutes=int.Parse(value,System.Globalization.CultureInfo.InvariantCulture);Save();},
                "History",L("Pauses eligible background pages until selected again.","暂停符合条件的后台网页，返回标签页时恢复。"));
            Hint(p,L("Playing media, embedded pages, downloads, private/managed Spaces and Agent approvals are excluded.",
                "播放媒体、嵌入网页、下载、私密／托管空间及 Agent 审批期间不休眠。"));
            Switch(p,L("Show tab hover previews","显示标签页悬停预览"),settings.TabHoverPreviewEnabled,
                value=>{settings.TabHoverPreviewEnabled=value;Save();},"Tab");
            Hint(p,L("Previews stay temporarily in memory. Memory figures are measured for associated renderer and Space processes, which may be shared.",
                "预览仅暂存在内存中。内存数据为标签页关联渲染进程及空间进程的实际工作集，可能与其他标签页共用。"));
            Heading(p,L("Media","媒体"));
            Switch(p,L("Show media card and video preview","显示媒体卡片和视频预览"),settings.AutoPictureInPicture,v=>{settings.AutoPictureInPicture=v;Save();},"Video");
            Hint(p,L("Turning this off hides the sidebar card and closes the floating player without pausing playback.",
                "关闭后隐藏侧栏媒体卡片，并关闭浮动播放器，不会暂停网页播放。"));
        }
        void Agent()
        {
            var p=Open(L("Agent","Agent"),L("Choose what local tools can request.","选择本机工具可以访问或请求的功能。"));
            Heading(p,L("Local access","本机访问"));
            var explanation=new StackPanel();
            explanation.Children.Add(Label(L("Allow local Agent connections","允许本机 Agent 连接"),13,true));
            explanation.Children.Add(Label(L("Approved connections may list Space names, tab titles and site origins. Optional requests below require separate confirmation.",
                "获得批准的连接可以读取空间名称、标签标题和网站来源。下方可选请求均需单独确认。"),12,muted:true));
            var toggle=new CheckBox { IsChecked=settings.AgentEnabled };
            AutomationProperties.SetName(toggle,L("Allow local Agent connections","允许本机 Agent 连接"));
            SwitchStyle(toggle);
            var focusExplanation=new StackPanel();
            focusExplanation.Children.Add(Label(L("Allow tab switch requests","允许请求切换标签页"),13,true));
            focusExplanation.Children.Add(Label(L("Always ask before switching to an already open tab in the current Space.",
                "只限当前空间中已打开的标签页，每次切换都需要你确认。"),12,muted:true));
            var focus=new CheckBox { IsChecked=settings.AgentTabFocusEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(focus,L("Allow tab switch requests","允许请求切换标签页"));
            SwitchStyle(focus);
            var findExplanation=new StackPanel();
            findExplanation.Children.Add(Label(L("Allow find-in-page requests","允许请求页内查找"),13,true));
            findExplanation.Children.Add(Label(L("Always ask before finding text in the current tab. No matches or page text are returned.",
                "只限当前标签页，每次都需确认；不返回匹配结果或网页正文。"),12,muted:true));
            var find=new CheckBox { IsChecked=settings.AgentFindEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(find,L("Allow find-in-page requests","允许请求页内查找"));
            SwitchStyle(find);
            var closeExplanation=new StackPanel();
            closeExplanation.Children.Add(Label(L("Allow tab close requests","允许请求关闭标签页"),13,true));
            closeExplanation.Children.Add(Label(L("Only the active ordinary tab can be closed, and only after you confirm.",
                "仅限当前普通标签页，每次关闭前都要由你确认。"),12,muted:true));
            var close=new CheckBox { IsChecked=settings.AgentTabCloseEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(close,L("Allow tab close requests","允许请求关闭标签页"));
            SwitchStyle(close);
            var blankExplanation=new StackPanel();
            blankExplanation.Children.Add(Label(L("Allow blank tab requests","允许请求打开空白标签页"),13,true));
            blankExplanation.Children.Add(Label(L("Each request needs your confirmation and cannot open a website.",
                "每次都要由你确认，且不能打开网站。"),12,muted:true));
            var blank=new CheckBox { IsChecked=settings.AgentBlankTabEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(blank,L("Allow blank tab requests","允许请求打开空白标签页"));
            SwitchStyle(blank);
            var draftExplanation=new StackPanel();
            draftExplanation.Children.Add(Label(L("Allow address suggestions from Agent","允许 Agent 提议网址"),13,true));
            draftExplanation.Children.Add(Label(L("Approval only displays an HTTPS address. You press Enter yourself to open it.",
                "同意后只会显示 HTTPS 网址，须由你亲自按 Enter 才会打开。"),12,muted:true));
            var draft=new CheckBox { IsChecked=settings.AgentAddressDraftEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(draft,L("Allow address suggestions from Agent","允许 Agent 提议网址"));
            SwitchStyle(draft);
            var pageExplanation=new StackPanel();
            pageExplanation.Children.Add(Label(L("Allow page action requests","允许网页操作请求"),13,true));
            pageExplanation.Children.Add(Label(L("Always ask to read visible page text, click a visible control, fill an ordinary text field, or scroll the page. Private Spaces, password fields, direct form submission and arbitrary scripts are excluded.",
                "读取可见网页文本、点击控件、填写普通文本框或滚动网页前均需确认。不支持隐私空间、密码、主动提交表单和任意脚本。"),12,muted:true));
            var pageActions=new CheckBox { IsChecked=settings.AgentPageActionsEnabled, IsEnabled=settings.AgentEnabled };
            AutomationProperties.SetName(pageActions,L("Allow page action requests","允许网页操作请求"));
            SwitchStyle(pageActions);
            var bridgeStatus=Label("",12,muted:true);
            var connections=new StackPanel();
            void RefreshConnections()
            {
                connections.Children.Clear();
                foreach(var grant in owner.AgentConnections)
                {
                    var workspaceName=owner.SpaceSettingsTargets.FirstOrDefault(item=>item.Id==grant.SpaceId)?.Name
                        ?? L("Unavailable Space","空间不可用");
                    var label=Label(L($"Connection {grant.Id} · {workspaceName}",$"连接 {grant.Id} · {workspaceName}"),13);
                    var revoke=Button(L("Revoke","撤销"),()=>{
                        owner.RevokeAgentConnection(grant.Id);
                        RefreshConnections();
                    });
                    connections.Children.Add(SettingsCard(label,revoke,"Lock"));
                }
                if(connections.Children.Count==0)
                    connections.Children.Add(Label(L("No approved connections","没有已批准的连接"),12,muted:true));
            }
            bridgeStatus.TextWrapping=TextWrapping.Wrap;
            AutomationProperties.SetLiveSetting(bridgeStatus,AutomationLiveSetting.Polite);
            void RefreshBridgeStatus()
            {
                bridgeStatus.Text=!settings.AgentEnabled
                    ? L("Listener off. Local tools cannot connect.","监听已关闭。本机工具无法连接。")
                    : owner.IsLocalAgentListening
                        ? L("Listening for local requests from your Windows account.","正在监听同一 Windows 账户下的本机请求。")
                        : L("The local listener is unavailable. Turn access off and back on to retry.",
                            "本机监听不可用。请关闭本机访问后再打开以重试。");
                System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(bridgeStatus)
                    ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
            }
            toggle.Click+=(_,_)=>{
                settings.AgentEnabled=toggle.IsChecked==true;
                focus.IsEnabled=find.IsEnabled=close.IsEnabled=blank.IsEnabled=draft.IsEnabled=pageActions.IsEnabled=settings.AgentEnabled;
                Save();
                RefreshBridgeStatus();
                RefreshConnections();
            };
            pageActions.Click+=(_,_)=>{settings.AgentPageActionsEnabled=pageActions.IsChecked==true;Save();};
            draft.Click+=(_,_)=>{settings.AgentAddressDraftEnabled=draft.IsChecked==true;Save();};
            blank.Click+=(_,_)=>{settings.AgentBlankTabEnabled=blank.IsChecked==true;Save();};
            close.Click+=(_,_)=>{settings.AgentTabCloseEnabled=close.IsChecked==true;Save();};
            find.Click+=(_,_)=>{settings.AgentFindEnabled=find.IsChecked==true;Save();};
            focus.Click+=(_,_)=>{settings.AgentTabFocusEnabled=focus.IsChecked==true;Save();};
            RefreshBridgeStatus();
            bridgeStatus.Margin=new Thickness(0,4,0,0);
            explanation.Children.Add(bridgeStatus);
            p.Children.Add(SettingsCard(explanation,toggle,"Lock"));
            Hint(p,L("Turning off local access stops the listener. Any settings you pasted into your MCP client stay there.",
                "关闭本机访问会停止监听。已粘贴到 MCP 客户端的配置不会被移除。"));
            var permissions=new StackPanel();
            permissions.Children.Add(SettingsCard(focusExplanation,focus,"Sidebar"));
            permissions.Children.Add(SettingsCard(findExplanation,find,"Search"));
            permissions.Children.Add(SettingsCard(closeExplanation,close,"Close"));
            permissions.Children.Add(SettingsCard(blankExplanation,blank,"Add"));
            permissions.Children.Add(SettingsCard(draftExplanation,draft,"Link"));
            permissions.Children.Add(SettingsCard(pageExplanation,pageActions,"Search"));
            p.Children.Add(new Expander{Header=L("Available actions","可请求的操作"),Content=permissions,Margin=new Thickness(0,6,0,5)});
            Heading(p,L("Agent workspace","Agent 工作空间"));
            var currentChoice=new AgentWorkspaceChoice(null,L("Current normal Space","当前普通空间"));
            var workspaceChoices=new List<AgentWorkspaceChoice>{currentChoice};
            foreach(var item in owner.SpaceSettingsTargets)
            {
                bool duplicate=owner.SpaceSettingsTargets.Any(other=>other.Id!=item.Id &&
                    string.Equals(other.Name,item.Name,StringComparison.OrdinalIgnoreCase));
                workspaceChoices.Add(new(item.Id,duplicate?$"{item.Name} · {item.Id.ToString()[..8]}":item.Name));
            }
            var pickedWorkspace=workspaceChoices.FirstOrDefault(item=>item.Id==settings.AgentWorkspaceId);
            if (pickedWorkspace is null)
            {
                pickedWorkspace=new(settings.AgentWorkspaceId,L("Selected Space unavailable","所选空间不可用"),false);
                workspaceChoices.Add(pickedWorkspace);
            }
            var workspace=new ComboBox { MinHeight=30, Width=160, ItemsSource=workspaceChoices,
                DisplayMemberPath=nameof(AgentWorkspaceChoice.Label), SelectedItem=pickedWorkspace };
            var workspaceItemStyle=new Style(typeof(ComboBoxItem),workspace.TryFindResource(typeof(ComboBoxItem)) as Style);
            workspaceItemStyle.Setters.Add(new Setter(UIElement.IsEnabledProperty,
                new System.Windows.Data.Binding(nameof(AgentWorkspaceChoice.Available))));
            workspace.ItemContainerStyle=workspaceItemStyle;
            AutomationProperties.SetName(workspace,L("Agent workspace","Agent 工作空间"));
            workspace.SelectionChanged+=(_,_)=>{
                if(workspace.SelectedItem is not AgentWorkspaceChoice { Available:true } item ||
                    item.Id is Guid id && !owner.SpaceSettingsTargets.Any(space=>space.Id==id)) return;
                settings.AgentWorkspaceId=item.Id;
                Save();
            };
            p.Children.Add(SettingsCard(Label(L("Readable Space","允许读取的空间"),13,true),workspace,"Lock"));
            Hint(p,L("Only one normal Space is visible to local clients. An unavailable fixed Space grants no access. Requests still require the target to be on screen and your approval.",
                "本机客户端只能读取一个普通空间。固定空间不可用时不授予任何访问权限。操作请求仍需要目标空间在前台并经你确认。"));
            Heading(p,L("Connect a local MCP client","连接本机 MCP 客户端"));
            var copyFeedback=Label("",12,muted:true);
            copyFeedback.TextWrapping=TextWrapping.Wrap;
            AutomationProperties.SetLiveSetting(copyFeedback,AutomationLiveSetting.Polite);
            var copy=Button(L("Copy MCP JSON","复制 MCP 配置"),()=>{
                string? config=LocalAgentSetup.ReadPackagedMcpConfig(AppContext.BaseDirectory);
                if (config is null)
                {
                    copyFeedback.Text=L("The packaged lino-agent.exe is missing next to Lino Browser.",
                        "Lino Browser 同目录缺少便携包附带的 lino-agent.exe。");
                    return;
                }
                try
                {
                    Clipboard.SetText(config);
                    copyFeedback.Text=L("Copied. Paste into your local MCP client's configuration when ready.",
                        "已复制，按需粘贴到本机 MCP 客户端的配置中。");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    copyFeedback.Text=L("Clipboard is busy. Try copying again.","剪贴板正忙，请再试一次。");
                }
            });
            var setup=Label(L("Use the packaged helper with stdio. Copying does not start or enable local access.",
                "使用便携包附带的程序通过 stdio 连接。复制不会启动或开启本机访问。"),12,muted:true);
            setup.TextWrapping=TextWrapping.Wrap;
            p.Children.Add(SettingsCard(setup,copy));
            p.Children.Add(copyFeedback);
            Hint(p,L("From your MCP client, call lino_connect and explicitly approve in the foreground browser. Local listener access alone is not approval. Connections expire after one hour or when Lino closes.",
                "在 MCP 客户端调用 lino_connect，然后在前台浏览器明确批准。仅开启本机监听不等于授权。连接在一小时后或退出 Lino 时失效。"));
            Heading(p,L("Approved connections","已批准的连接"));
            p.Children.Add(SettingsCard(Label(L("Refresh to see disconnected or expired connections. Revoking stops future reads and pending confirmations.",
                "刷新可查看已断开或过期后的列表。撤销会阻止后续读取和待确认操作。"),12,muted:true),
                Button(L("Refresh","刷新"),RefreshConnections)));
            p.Children.Add(connections);
            RefreshConnections();
        }
        void Spaces()
        {
            w.Section(spaces,L("Choose a Space to manage its defaults, privacy, and browsing data.","选择空间以管理默认配置、隐私与浏览数据。"));
            var layout=new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(140)});
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(0)});
            var rail=new StackPanel { Margin=new Thickness(0,0,12,0) };
            var spaceList=Scroller(rail);
            layout.Children.Add(spaceList);
            var detail=new StackPanel { Margin=new Thickness(12,0,0,0) };
            var view=Scroller(detail);
            Grid.SetColumn(view,1);layout.Children.Add(view);w.Body.Children.Add(layout);
            layout.SizeChanged+=(_,e)=>{
                bool narrow=e.NewSize.Width<425;
                layout.ColumnDefinitions[0].Width=narrow?new GridLength(0):new GridLength(140);
                layout.RowDefinitions[0].Height=narrow?new GridLength(96):new GridLength(1,GridUnitType.Star);
                layout.RowDefinitions[1].Height=narrow?new GridLength(1,GridUnitType.Star):new GridLength(0);
                Grid.SetColumn(spaceList,narrow?1:0);Grid.SetRow(view,narrow?1:0);
                detail.Margin=narrow?new Thickness(0,8,0,0):new Thickness(12,0,0,0);
            };
            var rows=new Dictionary<Guid,Button>();
            void RenderDetail(SpaceState target)
            {
                selectedSpace=target;detail.Children.Clear();
                foreach(var (id,row) in rows)
                {
                    bool active=id==target.Id;
                    if(active) row.SetResourceReference(Control.BackgroundProperty,"LinoStateSelected");
                    else row.Background=System.Windows.Media.Brushes.Transparent;
                    row.SetResourceReference(Control.ForegroundProperty,active?"ActiveTabInk":"LinoTextPrimary");
                    AutomationProperties.SetItemStatus(row,active?L("Selected","已选"):"");
                }
                Heading(detail,target.Name);
                Heading(detail,L("Defaults","默认设置"));
                void PickSpaceEngine(bool ai)
                {
                    var inherit=L("Use the browser default","使用浏览器默认设置");
                    var key=ai?AddressBar.SpaceAIEnginePreference:AddressBar.SpaceSearchEnginePreference;
                    string label=ai?L("AI chat","AI 对话"):L("Search engine","搜索引擎");
                    var current=target.Preferences.GetValueOrDefault(key,"");
                    var engines=EngineChoices(settings,ai,current);
                    var pick=new ComboBox { MinHeight=30, ItemsSource=new[]{inherit}.Concat(engines).ToArray(),
                        SelectedItem=engines.FirstOrDefault(e=>e.Equals(current,StringComparison.OrdinalIgnoreCase))??inherit };
                    AutomationProperties.SetName(pick,label);
                    pick.SelectionChanged+=(_,_)=>{
                        if(pick.SelectedItem is not string value)return;
                        if(value==inherit)target.Preferences.Remove(key);else target.Preferences[key]=value;
                        SaveSpace();
                    };
                    pick.MaxWidth=180;detail.Children.Add(SettingsCard(Label(label,13),pick));
                }
                PickSpaceEngine(false);PickSpaceEngine(true);
                Heading(detail,L("Network proxy and isolation","网络代理与独立隔离环境"));
                Hint(detail,Pref(target,BrowserPrivacy.Ads,true)?L("Ad request blocking is on.","广告请求拦截已启用。"):L("Ad request blocking is off.","广告请求拦截未启用。"));
                var edit=Button(L("Privacy and connection settings…","隐私与连接设置…"),()=>{
                    if(Lino.Windows.Privacy.SpacePrivacyDialog.Edit(w,target,settings.SavedProxies,owner.SpaceSettingsTargets,owner.SaveNamedProxies,owner.RequiresSpaceProxyRestart)){SaveSpace();RenderDetail(target);}
                });
                edit.Content="›";edit.Width=34;edit.MinHeight=28;detail.Children.Add(SettingsCard(Label(L("Privacy and connection settings","隐私与连接设置"),13),edit));
                Heading(detail,L("Clear data","清除数据"));
                Hint(detail,L("These actions only affect the selected Space.","这些操作只影响选中的空间。"));
                var history=Button(L("Clear history…","清除历史记录…"),()=>{
                    if(MessageBox.Show(w,L($"Clear browsing history in {target.Name}? Bookmarks and files are kept.",$"清除 {target.Name} 的浏览历史？书签与文件会保留。"),
                        L("Clear history","清除历史记录"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    store.ClearHistory(target.Id);
                    MessageBox.Show(w,L("Browsing history cleared.","浏览历史已清除。"),L("History","历史记录"));
                });
                history.HorizontalAlignment=HorizontalAlignment.Left;history.Content="›";history.Width=34;detail.Children.Add(SettingsCard(Label(L("Clear history","清除历史记录"),13),history));
                AddClearProfileButton(detail,w,owner,target,L("Clear cookies…","清除 Cookie…"),CoreWebView2BrowsingDataKinds.Cookies,
                    L($"Clear cookies in {target.Name}? Sites may sign you out.",$"清除 {target.Name} 的 Cookie？该空间的网站可能会退出登录。"));
                AddClearProfileButton(detail,w,owner,target,L("Clear cache…","清除缓存…"),CoreWebView2BrowsingDataKinds.DiskCache,
                    L($"Clear the network cache in {target.Name}?", $"清除 {target.Name} 的网络缓存？"));
                AddClearProfileButton(detail,w,owner,target,L("Clear website storage…","清除网站存储…"),CoreWebView2BrowsingDataKinds.AllDomStorage,
                    L($"Clear websites' local data in {target.Name}, including offline data? Cookies and the network cache are kept, but some sites may still sign you out.",
                      $"清除 {target.Name} 中网站在本机保存的数据（包括离线数据）？Cookie 和网络缓存会保留，但部分网站仍可能退出登录。"));
                var advancedData=new StackPanel();
                AddClearHostCookies(advancedData,w,owner,target);
                AddResetMediaPermissionButton(advancedData,w,owner,target);
                detail.Children.Add(new Expander{Header=L("Website-specific data and permissions","网站数据与权限"),Content=advancedData,Margin=new Thickness(0,8,0,4)});
                view.ScrollToHome();
            }
            foreach(var candidate in owner.SpaceSettingsTargets)
            {
                var row=Button(candidate.Icon+"  "+candidate.Name,()=>RenderDetail(candidate));row.HorizontalContentAlignment=HorizontalAlignment.Left;
                var content=new DockPanel();
                var icon=SpaceEmoji.Create(candidate.Icon,16);
                icon.Margin=new Thickness(0,0,8,0); DockPanel.SetDock(icon,Dock.Left);content.Children.Add(icon);
                content.Children.Add(new TextBlock { Text=candidate.Name, TextTrimming=TextTrimming.CharacterEllipsis, VerticalAlignment=VerticalAlignment.Center });
                row.Content=content; row.Background=System.Windows.Media.Brushes.Transparent; row.BorderThickness=new Thickness(0);
                row.Margin=new Thickness(0,0,0,3);rows[candidate.Id]=row;rail.Children.Add(row);
            }
            RenderDetail(selectedSpace);
        }
        void Search()
        {
            var p=Open(search,L("Choose the default search provider for addresses that are not URLs.","为非网址的地址栏输入选择默认搜索引擎。"));
            SearchPage(w,p,settings,owner.SpaceSettingsTargets,Save,Search);
        }
        void Shortcuts()
        {
            var p=Open(shortcuts,L("Keyboard shortcuts in the Windows browser.","Windows 浏览器键盘快捷键。"));
            foreach(var group in ShortcutTable.Commands.GroupBy(c=>ShortcutTable.Category(c.Id)))
            {
                Heading(p,L(group.Key.English,group.Key.Chinese));
                foreach(var binding in group) AddBinding(binding);
            }
            void AddBinding(ShortcutCommand binding)
            {
                string name=L(binding.English,binding.Chinese);
                var actions=new StackPanel{Orientation=Orientation.Horizontal};
                var key=Button(ShortcutTable.Display(ShortcutTable.Current(settings.ShortcutOverrides,binding)),()=>{
                    if(CaptureShortcut(w,settings.ShortcutOverrides,binding) is not {} choice)return;
                    if(choice==binding.Default)settings.ShortcutOverrides.Remove(binding.Id);else settings.ShortcutOverrides[binding.Id]=choice;
                    Save();Shortcuts();
                });
                AutomationProperties.SetName(key,L("Change shortcut: ","修改快捷键：")+name);actions.Children.Add(key);
                if(settings.ShortcutOverrides.ContainsKey(binding.Id))actions.Children.Add(Button(L("Reset","还原"),()=>{settings.ShortcutOverrides.Remove(binding.Id);Save();Shortcuts();}));
                var text=Label(name);text.VerticalAlignment=VerticalAlignment.Center;
                p.Children.Add(SettingsCard(text,actions));
            }
        }
        Section("general",general,"Settings",General); Section("spaces",spaces,"Sidebar",Spaces);
        var proxies=L("Proxies","代理");
        string proxyPane="nodes";
        void Proxies()
        {
            var p=Open(proxies,L("Manage proxy nodes. Enable them for each Space in Space settings or the browser menu.",
                "管理代理节点，在空间设置或右上角菜单中按空间启用。"));
            var segment=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,10)};
            foreach(var choice in new[]{(Key:"nodes",Title:L("Nodes","节点")),(Key:"chains",Title:L("Chains","链式")),(Key:"bypass",Title:L("Bypass","绕过"))})
            {
                var key=choice.Key;
                var command=Button(choice.Title,()=>{if(proxyPane==key||!DiscardProxyDraft())return;proxyPane=key;Proxies();});
                command.Padding=new Thickness(14,3,14,3);command.MinHeight=28;
                command.Margin=new Thickness(0,0,4,0);
                if(proxyPane==key)command.SetResourceReference(Control.BackgroundProperty,"LinoStateSelected");
                else command.Background=System.Windows.Media.Brushes.Transparent;
                AutomationProperties.SetAutomationId(command,key switch{"nodes"=>"ProxyPaneNodes","chains"=>"ProxyPaneChains",_=>"ProxyPaneBypass"});
                AutomationProperties.SetItemStatus(command,proxyPane==key?L("Selected","已选"):"");
                segment.Children.Add(command);
            }
            p.Children.Add(segment);
            if(proxyPane=="nodes")
            {
                Heading(p,L("Manual nodes","手动节点"));
                Hint(p,L("Select a row to edit or remove it. Changes are a draft until saved. Switching panes or leaving settings asks before discarding the draft.",
                    "选中节点即可编辑或删除；点击保存后才会应用修改。切换分组或离开设置前会确认是否放弃草稿。"));
                Lino.Windows.Privacy.ProxyProfilePicker.RenderCatalog(w,p,()=>settings.SavedProxies,
                    ()=>owner.SpaceSettingsTargets,()=>settings.SavedHttpChains??[],owner.SaveNamedProxyCatalog,()=>{proxyDraftDirty=null;Proxies();},dirty=>proxyDraftDirty=dirty);
                Heading(p,L("Subscriptions","订阅"));
                p.Children.Add(NavigationRow(L("Subscription sources","订阅源"),L("Add, refresh or remove saved sources.","添加、刷新或删除已保存的订阅。"),()=>{if(!DiscardProxyDraft())return;owner.OpenSavedProxySubscriptions(w);Proxies();},"Globe"));
                Heading(p,L("Advanced protocols","高级协议"));
                p.Children.Add(NavigationRow(L("Protected proxy nodes","受保护的代理节点"),L("VLESS, VMess, Shadowsocks, Trojan and Hysteria2.","VLESS、VMess、Shadowsocks、Trojan 与 Hysteria2。"),()=>{if(!DiscardProxyDraft())return;owner.OpenSavedManagedProxyNodes(w);Proxies();},"Lock"));
            }
            else if(proxyPane=="chains")
            {
                Heading(p,L("HTTP pairs","HTTP 链式代理"));
                var pairs=settings.SavedHttpChains??[];
                if(pairs.Count==0)Hint(p,L("No saved HTTP pairs.","未保存 HTTP 链式代理。"));
                foreach(var pair in pairs)p.Children.Add(SettingsCard(Label(pair.Name,13,true)));
                p.Children.Add(NavigationRow(L("Manage HTTP pairs","管理 HTTP 链式代理"),L("Choose an entry and an exit proxy.","选择入口与出口节点。"),()=>{
                    Lino.Windows.Privacy.SavedHttpProxyChainDialog.Edit(w,()=>settings.SavedProxies,
                        ()=>settings.SavedHttpChains??[],owner.SaveNamedHttpPairs);Proxies();
                },"Globe"));
                if(owner.OffersMixedChains)p.Children.Add(NavigationRow(L("HTTP/VLESS pairs","HTTP/VLESS 链式代理"),L("Advanced protected route.","受保护的高级路由。"),()=>{owner.OpenSavedMixedChains(w);Proxies();},"Lock"));
            }
            else
            {
                Heading(p,L("Direct exceptions","直连例外"));
                Hint(p,L("Direct exceptions belong to a fixed-route Space, not the shared proxy catalog. A listed domain connects directly and may expose your network address.",
                    "直连例外只属于使用固定路由的空间。列出的域名将直连，可能暴露网络地址。"));
                p.Children.Add(NavigationRow(L("Space privacy and connection settings","空间的隐私与连接设置"),selectedSpace.Name,()=>{
                    tabs["spaces"]();
                },"Sidebar"));
            }
        }
        Section("proxies",proxies,"Globe",Proxies);
        var passwords=L("Passwords","密码");
        Section("passwords",passwords,"Lock",()=>{
            var p=Open(passwords,L("Manage the current Space’s native browser password and form settings.","管理当前空间的浏览器密码和表单设置。"));
            Heading(p,space.Name);
            Switch(p,L("Offer to save passwords","询问是否保存密码"),Pref(space,"privacy.passwordAutosave",false),v=>{
                space.Preferences["privacy.passwordAutosave"]=v.ToString(); SaveSpace();
            });
            Switch(p,L("Save and autofill form data","保存并自动填充表单数据"),Pref(space,"privacy.generalAutofill",true),v=>{
                space.Preferences["privacy.generalAutofill"]=v.ToString(); SaveSpace();
            });
            Hint(p,L("Changes apply on the next navigation. Turning off password saving does not remove saved passwords or stop their suggestions.","更改在下次导航时生效。关闭密码保存不会删除已保存的密码，也不会停止推荐这些密码。"));
            Hint(p,L("Import and manually reveal entries in the separate local vault. It is not the browser password manager.",
                "可以在独立的本地保管库中导入并手动显示密码；它与浏览器密码管理独立。"));
            p.Children.Add(NavigationRow(L("Local password vault","本地密码保管库"),L("Separate from the native browser password store.","与浏览器原生密码存储独立。"),()=>owner.OpenLocalPasswordVault(w,space),"Lock"));
            Heading(p,L("Clear browser data","清除浏览器数据"));
            AddClearProfileButton(p,w,owner,space,L("Clear browser-saved passwords…","清除浏览器已保存的密码…"),CoreWebView2BrowsingDataKinds.PasswordAutosave,
                L($"Permanently delete browser-saved passwords in {space.Name}? This does not delete local vault entries, passkeys or your website accounts.", $"永久删除 {space.Name} 中由浏览器保存的密码？这不会删除本地保管库记录、通行密钥或网站账户。"));
            AddClearProfileButton(p,w,owner,space,L("Clear saved form data…","清除已保存的表单数据…"),CoreWebView2BrowsingDataKinds.GeneralAutofill,
                L($"Permanently delete saved form data in {space.Name}, including addresses and payment details? Passwords and other Spaces are unaffected.", $"永久删除 {space.Name} 中已保存的表单数据（包括地址和付款信息）？不会影响密码或其他空间。"));
        });
        Section("shortcuts",shortcuts,"\uE765",Shortcuts);Section("search",search,"Search",Search);
        Section("extensions",L("Extensions","扩展"),"Globe",()=>RenderControlledExtensions(w,Open(L("Extensions","扩展"),L("Install local extensions and manage Space access.","安装本地扩展并管理空间访问权限。")),owner));
        Section("agent",L("Agent","Agent"),"\uE7F4",Agent);
        tabs.GetValueOrDefault(settings.SettingsSection??"general",tabs["general"])();w.ShowDialog();
    }
}
