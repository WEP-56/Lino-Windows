using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class SpacePrivacyDialog
{
    // Commit the draft only after validating all fields. Caller owns SaveSession.
    public static bool Edit(Window owner, SpaceState space,IReadOnlyList<SavedProxyProfile> profiles,
        IReadOnlyList<SpaceState> spaces,Func<IReadOnlyList<SavedProxyProfile>,bool> saveProfiles,Func<Guid,bool> requiresProxyRestart,bool focusProxy=false,
        Func<Guid,IReadOnlyDictionary<string,string>,IReadOnlyDictionary<string,string>,IReadOnlyList<SavedProxyProfile>,CancellationToken,Task<bool>>? applyFixedRoute=null,bool routeOnly=false,Guid? selectedRoute=null,bool? selectSystem=null)
    {
        var prefs = space.Preferences;
        var dialog = new Window { Title = L("Privacy & network","隐私与连接") + " · " + space.Name, Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = routeOnly?500:580, Height = routeOnly?450:660, MinWidth = 420, MinHeight = 360 };
        ToolWindowAppearance.Apply(dialog);
        var layout = new DockPanel();
        var sheet=ToolWindow.DialogContent(layout);
        var body = new StackPanel();
        var buttons = new DockPanel { LastChildFill=false, Margin = new Thickness(0,14,0,0) };
        DockPanel.SetDock(buttons,Dock.Bottom); layout.Children.Add(buttons);
        layout.Children.Add(ToolWindow.Scroller(body)); dialog.Content = sheet;
        dialog.Loaded+=(_,_)=>LinoMotion.RevealOpacity(sheet,.82);
        body.Children.Add(ToolWindow.Label(space.Name,19,true));
        body.Children.Add(ToolWindow.Label(L("Privacy and network settings apply only to this space.","以下设置仅对当前空间生效。"),12.5,muted:true));
        var sections=new List<(int Order,StackPanel Block)>();
        StackPanel current=new();
        void Section(string name,int order)
        {
            current=new StackPanel{Margin=new Thickness(0,12,0,3)};
            var divider=new Border{Height=1,Margin=new Thickness(0,0,0,10)};divider.SetResourceReference(Border.BackgroundProperty,"LinoSeparator");current.Children.Add(divider);
            var t=ToolWindow.Label(name,13,true);t.Margin=new Thickness(0,0,0,6);current.Children.Add(t);sections.Add((order,current));
        }
        var toggles = new Dictionary<string,CheckBox>();
        CheckBox Toggle(string key, string label, bool fallback) {
            var box = new CheckBox { Content = ToolWindow.Label(label), IsChecked = prefs.TryGetValue(key,out var s) && bool.TryParse(s,out var b) ? b : fallback,
                Margin = new Thickness(0) };
            ToolWindow.SwitchStyle(box);
            AutomationProperties.SetName(box,label);
            current.Children.Add(ToolWindow.SettingsCard(box)); toggles[key] = box; return box;
        }
        Section(L("Ad blocking","广告拦截"),6);
        var ads = Toggle(BrowserPrivacy.Ads,L("Block advertising requests","拦截广告请求"),true);
        Toggle(BrowserPrivacy.Trackers,L("Block tracking requests","拦截追踪请求"),true);
        Toggle(BrowserPrivacy.Regional,L("Include Chinese regional domains","启用中文地区规则"),true);
        Toggle(BrowserPrivacy.Annoyances,L("Include annoyance requests","拦截弹窗等干扰内容的请求"),false);
        void Refresh() { foreach (var (key,box) in toggles) if (key != BrowserPrivacy.Ads) box.IsEnabled = ads.IsChecked == true; }
        ads.Checked += (_,_) => Refresh(); ads.Unchecked += (_,_) => Refresh(); Refresh();
        Section(L("Privacy","隐私"),4);
        var strictTracking = new CheckBox {
            Content=ToolWindow.Label(L("Use strict tracking protection","使用严格追踪防护")),
            IsChecked=BrowserPrivacy.PrefersStrictTracking(prefs), Margin=new Thickness(0,3,0,3) };
        ToolWindow.SwitchStyle(strictTracking); current.Children.Add(ToolWindow.SettingsCard(strictTracking));
        current.Children.Add(ToolWindow.Label(L("Uses WebView2's strict level on the next navigation. Some sites may not work. Site exceptions below apply only to Lino’s filters.",
            "下次导航启用 WebView2 的严格防护，部分网站可能受影响。下方例外仅适用于 Lino 的过滤规则。"),12.5,muted:true));
        Section(L("Device privacy","设备隐私"),5);
        var localFontLabel=L("Block local font enumeration","阻止枚举系统字体");
        var denyLocalFonts=new CheckBox
        {
            Content=ToolWindow.Label(localFontLabel), IsChecked=LocalFontPolicy.IsEnabled(prefs),
            Margin=new Thickness(0,3,0,3)
        };
        ToolWindow.SwitchStyle(denyLocalFonts);AutomationProperties.SetName(denyLocalFonts,localFontLabel);
        current.Children.Add(ToolWindow.SettingsCard(denyLocalFonts));
        var localFontHint=ToolWindow.Label(L("Deny website requests for the installed font list on the next start. Previously allowed font grants are reset and not restored when turned off. Sites may still infer fonts through CSS or rendering.",
            "下次启动后拒绝网站读取系统字体列表的权限请求。以前允许的字体访问将被重置，关闭后不会恢复旧授权。网站仍可能通过 CSS 或渲染推测字体。"),12.5,muted:true);
        localFontHint.TextWrapping=TextWrapping.Wrap;current.Children.Add(localFontHint);
        bool allowsWebRtcRestriction=!ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs) &&
            (BrowserWebRtcPolicy.ProductEnabled || BrowserWebRtcPolicy.IsEnabled(prefs));
        var webRtcLabel=L("Restrict non-proxied WebRTC UDP","限制 WebRTC 非代理 UDP");
        var restrictWebRtc=new CheckBox
        {
            Content=ToolWindow.Label(webRtcLabel), IsChecked=BrowserWebRtcPolicy.IsEnabled(prefs),
            Margin=new Thickness(0,3,0,3)
        };
        ToolWindow.SwitchStyle(restrictWebRtc);AutomationProperties.SetName(restrictWebRtc,webRtcLabel);
        if(allowsWebRtcRestriction)
        {
            current.Children.Add(ToolWindow.SettingsCard(restrictWebRtc));
            var hint=ToolWindow.Label(L("Use WebView2's native per-profile WebRTC restriction after restart. Calls may stop working. Ordinary Spaces only; not a guarantee of anonymity or every network path.",
                "重启后在该空间使用 WebView2 原生 WebRTC 网络限制。通话可能受影响。仅普通空间支持，不保证匿名性或所有网络路径。"),12.5,muted:true);
            hint.TextWrapping=TextWrapping.Wrap;current.Children.Add(hint);
        }
        Section(L("Allowed websites","允许的网站"),7);
        current.Children.Add(ToolWindow.Label(L("Skip this network filter on these sites and their subdomains. Separate hostnames with commas.","这些网站及其子域名不使用上述过滤规则，多个域名用逗号分隔。"),12.5,muted:true));
        var allow = ToolWindow.Entry(L("Allowed websites","不拦截的网站"),prefs.GetValueOrDefault(BrowserPrivacy.AllowedSites) ?? "");
        allow.Margin=new Thickness(0,8,0,0);current.Children.Add(allow);
        Section(L("Isolated environment · language","独立隔离环境 · 语言"),1);
        current.Children.Add(ToolWindow.Label(L("Set the preferred language sent to websites in this Space. This does not change Lino's interface language.",
            "为此空间设置向网站发送的首选语言，不改变 Lino 的界面语言。"),12.5,muted:true));
        var languageOptions=new[]
        {
            (Tag:"",Label:L("Follow system","跟随系统")),
            (Tag:BrowserLanguage.MatchTimeDisplay,Label:L("Match selected website time zone","匹配所选网页时区"))
        }.Concat(BrowserLanguage.Choices).ToArray();
        current.Children.Add(ToolWindow.Label(L("Matching uses the manual or resolved proxy exit time zone. Singapore uses supported English (US); UTC or system time uses the default language.",
            "匹配手动选择或成功解析的固定代理出口时区。新加坡使用 WebView2 支持的美式英语，UTC 或系统时区使用默认语言。"),12.5,muted:true));
        var language = new ComboBox { ItemsSource=languageOptions.Select(option=>option.Label).ToArray(),
            SelectedIndex=Array.FindIndex(languageOptions,option=>option.Tag==(BrowserLanguage.Selection(prefs) ?? "")),
            MinHeight=30,Margin=new Thickness(0,6,0,0) };
        AutomationProperties.SetName(language,L("Website language","网站语言"));
        current.Children.Add(language);
        bool allowsTimeDisplay = !ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs);
        var timeOptions = new[] { (Tag: "", Label: L("Follow system","跟随系统")) }.Concat(BrowserTimeDisplay.Choices.Select(option=>(Tag:option.Tag,Label:L(option.Label,option.ChineseLabel)))).Append((Tag:BrowserTimeDisplay.FollowProxyExit,Label:L("Follow fixed proxy exit","跟随固定代理出口"))).ToArray();
        var savedTimeDisplay = prefs.GetValueOrDefault(BrowserTimeDisplay.Preference);
        var timeLabel = L("Website time display","网页时间显示");
        var timeDisplay = new ComboBox { ItemsSource=timeOptions.Select(option=>option.Label).ToArray(),
            SelectedIndex=Math.Max(0,Array.FindIndex(timeOptions,option=>option.Tag==savedTimeDisplay)),
            MinHeight=30,Margin=new Thickness(0,6,0,0) };
        AutomationProperties.SetName(timeDisplay,timeLabel);
        if (allowsTimeDisplay)
        {
            Section(timeLabel,2);
            var timeHint=ToolWindow.Label(L("Choose the time zone for top-level pages in this Space. This does not change Windows time. Unavailable in managed and private Spaces.",
                "设置此空间顶层网页显示的时区，不改变 Windows 系统时间。托管和私密空间不可用。"),12.5,muted:true);
            timeHint.TextWrapping=TextWrapping.Wrap;
            current.Children.Add(timeHint);
            current.Children.Add(timeDisplay);
            var lookupHint=ToolWindow.Label(L("Opt-in exit lookup: one HTTPS request via this fixed HTTP/SOCKS5 proxy to ipwho.is per Space/session/route. The provider sees its exit IP; Lino retains only the estimated supported time zone in memory. No direct fallback. Unsupported results hold the page until you change the setting or restart.", "自愿启用出口查询：每个空间、会话、固定路由通过无认证 HTTP/SOCKS5 代理向 ipwho.is 发出一次 HTTPS 请求。服务商可见出口 IP；Lino 仅在内存保留支持的估计时区。不会回退直连。无法解析时请更改设置或重启。"),12.5,muted:true);
            lookupHint.TextWrapping=TextWrapping.Wrap;current.Children.Add(lookupHint);
        }
        bool allowsWebsiteLayout=!ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs);
        var narrowLabel=L("Narrow responsive preview","窄屏响应式网页预览");
        var narrowWebsite=new CheckBox { Content=ToolWindow.Label(narrowLabel),IsChecked=BrowserWebsiteLayout.IsNarrow(prefs),Margin=new Thickness(0,3,0,3) };
        ToolWindow.SwitchStyle(narrowWebsite);
        AutomationProperties.SetName(narrowWebsite,narrowLabel);
        AutomationProperties.SetAutomationId(narrowWebsite,"NarrowWebsiteLayout");
        if(allowsWebsiteLayout)
        {
            Section(L("Website compatibility","网页兼容性"),3);
            current.Children.Add(ToolWindow.SettingsCard(narrowWebsite));
            var layoutHint=ToolWindow.Label(L("Use a real narrow webpage viewport (up to 420 Windows layout units) to preview responsive/mobile layouts. No user agent, screen or hardware identity is changed. Fullscreen content uses the normal viewport.",
                "使用最大 420 Windows 布局单位的真实窄屏网页预览响应式/移动端布局。不修改浏览器标识、屏幕或硬件身份。内容全屏时恢复正常视口。"),12.5,muted:true);
            layoutHint.TextWrapping=TextWrapping.Wrap;current.Children.Add(layoutHint);
        }
        Section(L("Network proxy","网络代理"),0);
        current.Children.Add(ToolWindow.Label(L("Select a saved endpoint, set one for this Space, or follow Windows settings. Credentials are not stored here.",
            "可选用已保存的代理、给此空间单独设置，或跟随 Windows。此处不存储代理账号密码。"),12.5,muted:true));
        var routes = new ProxyProfilePicker(dialog,current,prefs,profiles,spaces,quickRouteOnly:routeOnly);
        if(routeOnly)routes.SelectRoute(selectedRoute,selectSystem==true);
        string exceptionLabel=L("Direct exceptions for this fixed proxy","此固定代理的直连例外");
        var exceptionText=ToolWindow.Entry(exceptionLabel,FixedProxyExceptions.Display(prefs));
        exceptionText.MaxLength=FixedProxyExceptions.MaxText;
        exceptionText.AcceptsReturn=true;
        exceptionText.MinHeight=55;
        var exceptionHint=ToolWindow.Label(
            L("Listed domains connect directly, exposing your connection to those sites. Exact domain names only (up to 16), separated by commas or newlines. No subdomain matching, IPs, wildcard, ports or URLs. Not available in managed Spaces.",
              "列出的域名会直连，网站可见你的真实连接。仅支持精确域名（最多 16 个），用逗号或换行分隔。不含子域名，不支持 IP、通配符、端口或网址；托管空间不可用。"),12.5,muted:true);
        exceptionHint.TextWrapping=TextWrapping.Wrap;
        var exceptionTitle=ToolWindow.Label(exceptionLabel,13,true);
        current.Children.Add(exceptionTitle);
        current.Children.Add(exceptionHint);
        current.Children.Add(exceptionText);
        void RefreshExceptions()
        {
            bool show=false;
            if(!ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs))
            {
                try {show=SavedProxyProfiles.Resolve(routes.ApplyTo(prefs),routes.Profiles) is not null;}
                catch(FormatException) { }
            }
            exceptionTitle.Visibility=exceptionHint.Visibility=exceptionText.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        }
        foreach(var section in sections.Where(s=>!routeOnly||s.Order==0).OrderBy(s=>s.Order))body.Children.Add(section.Block);
        body.AddHandler(Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,_)=>RefreshExceptions()),true);
        body.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>RefreshExceptions()),true);
        RefreshExceptions();
        if (focusProxy) dialog.Loaded+=(_,_)=>routes.FocusRoute();
        bool quitOnSave = false;
        var error = ToolWindow.Label("",12.5); error.Margin = new Thickness(0,7,0,0); body.Children.Add(error);
        var cancel = ToolWindow.Button(L("Cancel","取消"),() => dialog.DialogResult = false); cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Left);buttons.Children.Add(cancel);
        var save = ToolWindow.Button(L("Save","保存"),() => {
            Dictionary<string,string> draft;
            try { draft=routes.ApplyTo(prefs); }
            catch (FormatException ex) {
                error.Text = L(ex.Message,"请选择有效的代理配置，或输入不含账号密码和路径的 HTTP、HTTPS 或 SOCKS5 地址。");
                return;
            }
            var oldRoute=SavedProxyProfiles.EffectiveRoute(prefs,profiles);
            var newRoute=SavedProxyProfiles.EffectiveRoute(draft,routes.Profiles);
            draft.Remove(FixedProxyExceptions.Preference);
            if(newRoute.Endpoint is not null && !ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs))
            {
                try
                {
                    var binding=FixedProxyExceptions.Bind(newRoute.Endpoint,exceptionText.Text);
                    if(binding is not null)
                    {
                        if(prefs.ContainsKey(FixedProxyExceptions.Preference) && oldRoute.Endpoint!=newRoute.Endpoint)
                        {
                            error.Text=L("Clear these direct exceptions before switching fixed proxies. You can add them again after saving the new proxy.",
                                "切换固定代理前请先清空直连例外。保存新代理后可重新添加。");
                            exceptionText.Focus(); return;
                        }
                        draft[FixedProxyExceptions.Preference]=binding;
                    }
                }
                catch(FormatException)
                {
                    error.Text=L("Enter up to 16 exact domain names separated by commas or newlines. No IPs or wildcard patterns.",
                        "请输入最多 16 个精确域名，以逗号或换行分隔。不支持 IP 或通配符。");
                    exceptionText.Focus(); return;
                }
            }
            var sites = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in allow.Text.Split([',','，','；',';', ' ', '\r','\n','\t'],StringSplitOptions.RemoveEmptyEntries)) {
                if (BrowserPrivacy.NormalizeSite(token) is not { } host) {
                    error.Text = L("Enter hostnames such as example.com, not addresses or URL paths.","请填入如 example.com 的域名，不要填写完整网址或路径。"); allow.Focus(); return;
                }
                sites.Add(host);
            }

            string? chosenLanguage = language.SelectedIndex > 0 ? languageOptions[language.SelectedIndex].Tag : null;
            if (chosenLanguage is null) draft.Remove(BrowserLanguage.Preference);
            else draft[BrowserLanguage.Preference] = chosenLanguage;
            if (allowsTimeDisplay)
            {
                if (timeDisplay.SelectedIndex > 0) draft[BrowserTimeDisplay.Preference]=timeOptions[timeDisplay.SelectedIndex].Tag;
                else draft.Remove(BrowserTimeDisplay.Preference);
            }
            if(BrowserTimeDisplay.IsFollowingProxy(draft))
            {
                if(!BrowserTimeDisplay.CanFollowProxy(draft,routes.Profiles))
                {
                    error.Text=L("Choose an unauthenticated fixed HTTP or SOCKS5 proxy without direct exceptions first.", "请先选择无认证的固定 HTTP 或 SOCKS5 代理，并清除直连例外。");return;
                }
                if(!BrowserTimeDisplay.IsFollowingProxy(prefs) && MessageBox.Show(dialog,
                    L("Enable the disclosed ipwho.is HTTPS lookup through this Space’s fixed proxy? The provider sees the exit IP. No direct fallback.", "启用此空间通过固定代理向 ipwho.is 发起的 HTTPS 查询？服务商可见出口 IP，不会回退直连。"),
                    L("Enable proxy exit lookup","启用代理出口查询"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            }
            bool webRtcChanged=allowsWebRtcRestriction && BrowserWebRtcPolicy.IsEnabled(prefs)!=(restrictWebRtc.IsChecked==true);
            if(allowsWebRtcRestriction)
            {
                if(restrictWebRtc.IsChecked==true) draft[BrowserWebRtcPolicy.Preference]="true";
                else draft.Remove(BrowserWebRtcPolicy.Preference);
            }
            if(webRtcChanged && BrowserWebRtcPolicy.IsEnabled(draft))
            {
                Window? browserOwner=owner;
                while(browserOwner!=null && browserOwner is not MainWindow)browserOwner=browserOwner.Owner;
                if(browserOwner is MainWindow browser && browser.ExtensionStore is { } extensionStore)
                {
                    try
                    {
                        string folder=System.IO.Path.Combine(browser.Surface.ProfileRoot,space.Id.ToString("N"));
                        if(!extensionStore.CanProtectWebRtc(folder,BrowserControlledExtensions.EnabledPackageIds(draft)))
                        {
                            error.Text=L("Disable and explicitly remove extensions that can alter browser privacy/proxy policy before enabling WebRTC protection.",
                                "请先禁用并显式移除能够修改浏览器隐私或代理策略的扩展，再启用 WebRTC 保护。");
                            return;
                        }
                    }
                    catch(Exception ex) when(ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
                        System.Text.Json.JsonException or ArgumentException or System.Security.SecurityException)
                    {
                        error.Text=L("Extension registration could not be checked. WebRTC protection was not changed.","无法检查扩展注册状态，未更改 WebRTC 保护。");
                        return;
                    }
                }
                else if(BrowserControlledExtensions.IsEnabled(draft))
                {
                    error.Text=L("Extension registration could not be checked. WebRTC protection was not changed.","无法检查扩展注册状态，未更改 WebRTC 保护。");
                    return;
                }
            }
            bool websiteLayoutChanged=allowsWebsiteLayout && BrowserWebsiteLayout.IsNarrow(prefs)!=(narrowWebsite.IsChecked==true);
            if(allowsWebsiteLayout)
            {
                if(narrowWebsite.IsChecked==true)draft[BrowserWebsiteLayout.Preference]=BrowserWebsiteLayout.Narrow;
                else draft.Remove(BrowserWebsiteLayout.Preference);
            }
            bool localFontChanged=LocalFontPolicy.IsEnabled(prefs)!=(denyLocalFonts.IsChecked==true);
            if (denyLocalFonts.IsChecked==true) draft[LocalFontPolicy.Preference]="true";
            else draft.Remove(LocalFontPolicy.Preference);
            bool timeDisplayChanged=allowsTimeDisplay &&
                (prefs.ContainsKey(BrowserTimeDisplay.Preference)!=draft.ContainsKey(BrowserTimeDisplay.Preference) ||
                 !string.Equals(savedTimeDisplay,draft.GetValueOrDefault(BrowserTimeDisplay.Preference),StringComparison.Ordinal));
            if(routeOnly)
            {
                var proxyDraft=routes.ApplyTo(prefs);
                proxyDraft.Remove(FixedProxyExceptions.Preference);
                if(draft.TryGetValue(FixedProxyExceptions.Preference,out var exceptions))proxyDraft[FixedProxyExceptions.Preference]=exceptions;
                draft=proxyDraft;
                webRtcChanged=websiteLayoutChanged=localFontChanged=timeDisplayChanged=false;
            }
            bool proxyChanged = oldRoute!=newRoute ||
                prefs.GetValueOrDefault(FixedProxyExceptions.Preference)!=draft.GetValueOrDefault(FixedProxyExceptions.Preference) || spaces.Any(s=>s.Id!=space.Id &&
                SavedProxyProfiles.EffectiveRoute(s.Preferences,profiles)!=SavedProxyProfiles.EffectiveRoute(s.Preferences,routes.Profiles));
            bool catalogChanged = !profiles.SequenceEqual(routes.Profiles);
            // Only a single binding edit can safely begin with new options on
            // its first use. Keep the existing policies for shared catalog
            // changes, language changes and all attempted environments.
            quitOnSave = (proxyChanged && (catalogChanged || requiresProxyRestart(space.Id))) ||
                !string.Equals(BrowserLanguage.Selection(prefs),chosenLanguage,StringComparison.Ordinal) || timeDisplayChanged || localFontChanged || webRtcChanged || websiteLayoutChanged;
            if (quitOnSave && MessageBox.Show(dialog,
                L("Apply the new Space settings on the next start? Lino will save and quit now to close the old browser environment. Active downloads can be interrupted.",
                  "要在下次启动时应用新的空间设置吗？Lino 将保存并退出，关闭旧的浏览环境。正在进行的下载可能中断。"),
                L("Save and quit","保存并退出"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (catalogChanged && !saveProfiles(routes.Profiles)) {
                error.Text = L("The saved proxy list could not be updated.","代理配置未能保存。");return;
            }
            if(!routeOnly){
                foreach (var (key,box) in toggles) draft[key] = box.IsChecked == true ? "true" : "false";
                draft[BrowserPrivacy.AllowedSites] = string.Join(", ",sites);
                draft[BrowserPrivacy.StrictTracking] = strictTracking.IsChecked == true ? "true" : "false";
            }
            space.Preferences = draft;
            dialog.DialogResult = true;
        });
        save.IsDefault=true;ToolWindow.Accent(save);DockPanel.SetDock(save,Dock.Right);buttons.Children.Add(save);
        if (focusProxy && applyFixedRoute!=null && !prefs.ContainsKey(FixedProxyExceptions.Preference) &&
            SavedProxyProfiles.EffectiveRoute(prefs,profiles) is { Endpoint:not null, Broken:false })
        {
            var old=new Dictionary<string,string>(prefs,prefs.Comparer);
            var catalog=profiles.ToArray();
            var originalToggles=toggles.ToDictionary(pair=>pair.Key,pair=>pair.Value.IsChecked);
            var originalStrict=strictTracking.IsChecked;
            var originalWebsiteLayout=narrowWebsite.IsChecked;
            var originalLocalFont=denyLocalFonts.IsChecked;
            var originalWebRtc=restrictWebRtc.IsChecked;
            int originalLanguage=language.SelectedIndex,originalTimeDisplay=timeDisplay.SelectedIndex;
            string originalSites=allow.Text;
            bool applying=false;

            Dictionary<string,string>? Candidate()
            {
                if (applying || !string.IsNullOrWhiteSpace(exceptionText.Text) ||
                    !catalog.SequenceEqual(routes.Profiles) || originalSites!=allow.Text ||
                    originalLanguage!=language.SelectedIndex || originalTimeDisplay!=timeDisplay.SelectedIndex || originalStrict!=strictTracking.IsChecked || originalLocalFont!=denyLocalFonts.IsChecked || originalWebsiteLayout!=narrowWebsite.IsChecked || originalWebRtc!=restrictWebRtc.IsChecked ||
                    toggles.Any(pair=>originalToggles[pair.Key]!=pair.Value.IsChecked)) return null;
                try
                {
                    var draft=routes.ApplyTo(old);
                    if(BrowserTimeDisplay.IsFollowingProxy(draft)&&!BrowserTimeDisplay.CanFollowProxy(draft,routes.Profiles))return null;
                    return SavedProxyProfiles.IsFixedBindingChange(old,draft,catalog) ? draft : null;
                }
                catch (FormatException) { return null; }
            }

            var apply=ToolWindow.Button(L("Apply now","立即应用"),async () =>
            {
                if (Candidate() is not { } draft || MessageBox.Show(dialog,
                    L("Apply the new fixed proxy to this Space? Its open pages will lose back and forward history, and unsaved page input may be lost. The selected tab reopens now; other tabs reopen when selected.",
                      "要为此空间应用新的固定代理吗？此空间已打开网页的前进和后退记录会重置，未保存的网页输入也可能丢失。当前标签页会立即重新打开，其余标签页在选中时重新打开。"),
                    L("Apply fixed proxy now","立即应用固定代理"),MessageBoxButton.YesNo,MessageBoxImage.Question,
                    MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                applying=true;sheet.IsEnabled=false;
                error.Text=L("Waiting for the old browser to close…","正在等待旧浏览器关闭…");
                bool success;
                try { success=await applyFixedRoute(space.Id,old,draft,catalog,CancellationToken.None); }
                finally { applying=false;sheet.IsEnabled=true; }
                if (success) { quitOnSave=false; dialog.DialogResult=true; }
                else error.Text=L("The route was not changed. Reopen affected tabs if needed, or use Save and quit.",
                    "代理未更改。如果有标签页需要恢复，请手动重新打开，或使用“保存并退出”。");
            });
            void RefreshApply()=>apply.IsEnabled=Candidate()!=null;
            dialog.Closing+=(_,args)=> { if (applying) args.Cancel=true; };
            System.ComponentModel.CancelEventHandler keepOwnerOpen=(_,args)=> { if (applying) args.Cancel=true; };
            owner.Closing+=keepOwnerOpen;
            dialog.Closed+=(_,_)=>owner.Closing-=keepOwnerOpen;
            body.AddHandler(Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,_)=>RefreshApply()),true);
            body.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>RefreshApply()),true);
            body.AddHandler(ToggleButton.CheckedEvent,new RoutedEventHandler((_,_)=>RefreshApply()),true);
            body.AddHandler(ToggleButton.UncheckedEvent,new RoutedEventHandler((_,_)=>RefreshApply()),true);
            DockPanel.SetDock(apply,Dock.Right);buttons.Children.Add(apply);RefreshApply();
        }
        if (dialog.ShowDialog() != true) return false;
        if (quitOnSave) owner.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => Application.Current.Shutdown()));
        return true;
    }
}
