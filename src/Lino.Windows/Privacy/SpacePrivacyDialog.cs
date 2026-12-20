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
        Func<Guid,IReadOnlyDictionary<string,string>,IReadOnlyDictionary<string,string>,IReadOnlyList<SavedProxyProfile>,CancellationToken,Task<bool>>? applyFixedRoute=null)
    {
        var prefs = space.Preferences;
        var dialog = new Window { Title = L("Privacy & network","隐私与连接") + " · " + space.Name, Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 520, Height = 590, MinWidth = 390, MinHeight = 340 };
        ToolWindowAppearance.Apply(dialog);
        var layout = new DockPanel();
        var sheet=ToolWindow.DialogContent(layout);
        var body = new StackPanel();
        var buttons = new DockPanel { LastChildFill=false, Margin = new Thickness(0,14,0,0) };
        DockPanel.SetDock(buttons,Dock.Bottom); layout.Children.Add(buttons);
        layout.Children.Add(ToolWindow.Scroller(body)); dialog.Content = sheet;
        dialog.Loaded+=(_,_)=>LinoMotion.RevealOpacity(sheet,.82);
        body.Children.Add(ToolWindow.Label(space.Name,24,true));
        body.Children.Add(ToolWindow.Label(L("Privacy and network settings apply only to this space.","以下设置仅对当前空间生效。"),12.5,muted:true));
        void Section(string name) { var t = ToolWindow.Label(name,16,true); t.Margin = new Thickness(0,20,0,8); body.Children.Add(t); }
        var toggles = new Dictionary<string,CheckBox>();
        CheckBox Toggle(string key, string label, bool fallback) {
            var box = new CheckBox { Content = ToolWindow.Label(label), IsChecked = prefs.TryGetValue(key,out var s) && bool.TryParse(s,out var b) ? b : fallback,
                Margin = new Thickness(0) };
            ToolWindow.SwitchStyle(box);
            AutomationProperties.SetName(box,label);
            body.Children.Add(ToolWindow.SettingsCard(box)); toggles[key] = box; return box;
        }
        Section(L("Content blocking","内容拦截"));
        var ads = Toggle(BrowserPrivacy.Ads,L("Block advertising requests","拦截广告请求"),true);
        Toggle(BrowserPrivacy.Trackers,L("Block tracking requests","拦截追踪请求"),true);
        Toggle(BrowserPrivacy.Regional,L("Include Chinese regional domains","启用中文地区规则"),true);
        Toggle(BrowserPrivacy.Annoyances,L("Include annoyance requests","拦截弹窗等干扰内容的请求"),false);
        void Refresh() { foreach (var (key,box) in toggles) if (key != BrowserPrivacy.Ads) box.IsEnabled = ads.IsChecked == true; }
        ads.Checked += (_,_) => Refresh(); ads.Unchecked += (_,_) => Refresh(); Refresh();
        Section(L("Browser tracking protection","浏览器追踪防护"));
        var strictTracking = new CheckBox {
            Content=ToolWindow.Label(L("Use strict tracking protection","使用严格追踪防护")),
            IsChecked=BrowserPrivacy.PrefersStrictTracking(prefs), Margin=new Thickness(0,3,0,3) };
        ToolWindow.SwitchStyle(strictTracking); body.Children.Add(ToolWindow.SettingsCard(strictTracking));
        body.Children.Add(ToolWindow.Label(L("Uses WebView2's strict level on the next navigation. Some sites may not work. Site exceptions below apply only to Lino’s filters.",
            "下次导航启用 WebView2 的严格防护，部分网站可能受影响。下方例外仅适用于 Lino 的过滤规则。"),12.5,muted:true));
        Section(L("Allowed websites","不拦截的网站"));
        body.Children.Add(ToolWindow.Label(L("Skip this network filter on these sites and their subdomains. Separate hostnames with commas.","这些网站及其子域名不使用上述过滤规则，多个域名用逗号分隔。"),12.5,muted:true));
        var allow = ToolWindow.Entry(L("Allowed websites","不拦截的网站"),prefs.GetValueOrDefault(BrowserPrivacy.AllowedSites) ?? "");
        allow.Margin=new Thickness(0,8,0,0);body.Children.Add(allow);
        Section(L("Website language","网站语言"));
        body.Children.Add(ToolWindow.Label(L("Set the preferred language sent to websites in this Space. This does not change Lino's interface language.",
            "为此空间设置向网站发送的首选语言，不改变 Lino 的界面语言。"),12.5,muted:true));
        var languageOptions=new[] { (Tag: "", Label: L("Follow system","跟随系统")) }.Concat(BrowserLanguage.Choices).ToArray();
        var language = new ComboBox { ItemsSource=languageOptions.Select(option=>option.Label).ToArray(),
            SelectedIndex=Array.FindIndex(languageOptions,option=>option.Tag==(BrowserLanguage.Resolve(prefs) ?? "")),
            MinHeight=30,Margin=new Thickness(0,6,0,0) };
        AutomationProperties.SetName(language,L("Website language","网站语言"));
        body.Children.Add(language);
        Section(L("Browser proxy","浏览器代理"));
        body.Children.Add(ToolWindow.Label(L("Select a saved endpoint, set one for this Space, or follow Windows settings. Credentials are not stored here.",
            "可选用已保存的代理、给此空间单独设置，或跟随 Windows。此处不存储代理账号密码。"),12.5,muted:true));
        var routes = new ProxyProfilePicker(dialog,body,prefs,profiles,spaces);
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
            bool proxyChanged = SavedProxyProfiles.EffectiveRoute(prefs,profiles)!=SavedProxyProfiles.EffectiveRoute(draft,routes.Profiles) || spaces.Any(s=>s.Id!=space.Id &&
                SavedProxyProfiles.EffectiveRoute(s.Preferences,profiles)!=SavedProxyProfiles.EffectiveRoute(s.Preferences,routes.Profiles));
            bool catalogChanged = !profiles.SequenceEqual(routes.Profiles);
            // Only a single binding edit can safely begin with new options on
            // its first use. Keep the existing policies for shared catalog
            // changes, language changes and all attempted environments.
            quitOnSave = (proxyChanged && (catalogChanged || requiresProxyRestart(space.Id))) ||
                !string.Equals(BrowserLanguage.Resolve(prefs),chosenLanguage,StringComparison.Ordinal);
            if (quitOnSave && MessageBox.Show(dialog,
                L("Apply the new Space settings on the next start? Lino will save and quit now to close the old browser environment. Active downloads can be interrupted.",
                  "要在下次启动时应用新的空间设置吗？Lino 将保存并退出，关闭旧的浏览环境。正在进行的下载可能中断。"),
                L("Save and quit","保存并退出"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (catalogChanged && !saveProfiles(routes.Profiles)) {
                error.Text = L("The saved proxy list could not be updated.","代理配置未能保存。");return;
            }
            foreach (var (key,box) in toggles) draft[key] = box.IsChecked == true ? "true" : "false";
            draft[BrowserPrivacy.AllowedSites] = string.Join(", ",sites);
            draft[BrowserPrivacy.StrictTracking] = strictTracking.IsChecked == true ? "true" : "false";
            space.Preferences = draft;
            dialog.DialogResult = true;
        });
        save.IsDefault=true;ToolWindow.Accent(save);DockPanel.SetDock(save,Dock.Right);buttons.Children.Add(save);
        if (focusProxy && applyFixedRoute!=null &&
            SavedProxyProfiles.EffectiveRoute(prefs,profiles) is { Endpoint:not null, Broken:false })
        {
            var old=new Dictionary<string,string>(prefs,prefs.Comparer);
            var catalog=profiles.ToArray();
            var originalToggles=toggles.ToDictionary(pair=>pair.Key,pair=>pair.Value.IsChecked);
            var originalStrict=strictTracking.IsChecked;
            int originalLanguage=language.SelectedIndex;
            string originalSites=allow.Text;
            bool applying=false;

            Dictionary<string,string>? Candidate()
            {
                if (applying || !catalog.SequenceEqual(routes.Profiles) || originalSites!=allow.Text ||
                    originalLanguage!=language.SelectedIndex || originalStrict!=strictTracking.IsChecked ||
                    toggles.Any(pair=>originalToggles[pair.Key]!=pair.Value.IsChecked)) return null;
                try
                {
                    var draft=routes.ApplyTo(old);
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
