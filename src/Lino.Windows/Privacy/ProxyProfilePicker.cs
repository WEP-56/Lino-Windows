using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Lino.Core;
using Lino.Core.Privacy;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

/// <summary>Edits a draft of the user's named HTTP(S)/SOCKS endpoints; no credential fields.</summary>
internal sealed class ProxyProfilePicker
{
    private sealed record Option(string Label,Guid? Id,bool System = false,string Endpoint = "");
    private readonly Window owner;
    private readonly bool catalogOnly;
    private readonly Selector options;
    private readonly TextBox endpoint;
    private readonly TextBlock routeSummary;
    private readonly Guid? initialProfile;
    private readonly bool initialSystem;
    private readonly Button edit,remove,testReachability;
    private readonly TextBlock reachabilityStatus;
    private CancellationTokenSource? reachabilityCheck;
    private readonly List<SavedProxyProfile> draft;
    private readonly List<SavedHttpProxyChain> pairDraft;
    private readonly IReadOnlyList<SpaceState> spaces;
    private readonly Option system = new(L("Use system proxy settings","跟随系统代理"),null,true);
    private readonly Option manual = new(L("Manual endpoint for this Space","仅此空间手动设置"),null);
    private readonly Option missing = new(L("Missing saved proxy","已保存的代理不存在"),Guid.Empty);

    public IReadOnlyList<SavedProxyProfile> Profiles => draft;

    public ProxyProfilePicker(Window owner,Panel panel,IReadOnlyDictionary<string,string> prefs,IReadOnlyList<SavedProxyProfile> existing,IReadOnlyList<SpaceState> spaces,bool catalogOnly=false,
        IReadOnlyList<SavedHttpProxyChain>? existingPairs=null,bool quickRouteOnly=false)
    {
        this.owner = owner; this.spaces = spaces; this.catalogOnly=catalogOnly; draft = [..existing];
        pairDraft=[..(existingPairs ?? [])];
        options = catalogOnly
            ? ToolWindow.CompactList(300)
            : new ComboBox { DisplayMemberPath=nameof(Option.Label),MinHeight=30,Margin=new Thickness(0,6,0,4) };
        if(catalogOnly && options is ListBox list)
        {
            AutomationProperties.SetAutomationId(list,"ProxyCatalogList");
            list.Margin=new Thickness(0,4,0,6);
            var item=new FrameworkElementFactory(typeof(StackPanel));
            item.SetValue(FrameworkElement.MarginProperty,new Thickness(0));
            var title=new FrameworkElementFactory(typeof(TextBlock));
            title.SetValue(TextBlock.FontSizeProperty,13.0);
            title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
            title.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(Option.Label)));
            item.AppendChild(title);
            var address=new FrameworkElementFactory(typeof(TextBlock));
            address.SetValue(TextBlock.FontSizeProperty,11.0);
            address.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            address.SetValue(UIElement.OpacityProperty,.72);
            address.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(Option.Endpoint)));
            item.AppendChild(address);
            list.ItemTemplate=new DataTemplate(typeof(Option)){VisualTree=item};
            list.MouseDoubleClick+=(_,_)=>{if(Selected is { } current)Edit(current);};
        }
        AutomationProperties.SetName(options,catalogOnly?L("Saved proxy catalog","已保存的代理"):L("Proxy route","代理路由"));
        panel.Children.Add(options);
        endpoint = ToolWindow.Entry(L("Browser proxy endpoint","浏览器代理地址"),prefs.GetValueOrDefault(ProxyEndpoint.Preference) ?? "");
        panel.Children.Add(endpoint);
        routeSummary=ToolWindow.Label("",12,muted:true);panel.Children.Add(routeSummary);
        var row = new WrapPanel { Margin=new Thickness(0,3,0,5) };
        var add = ToolWindow.Button(L("+ New node","+ 新建节点"),()=>Edit(null));
        var import=ToolWindow.Button(L("Bulk import…","批量导入…"),Import);
        AutomationProperties.SetAutomationId(import,"ProxyCatalogImport");
        if(catalogOnly)
        {
            var menu=new ContextMenu { Placement=PlacementMode.Bottom };
            MenuItem Command(string caption,Action action,string? automationId=null)
            {
                var item=new MenuItem{Header=caption};
                if(automationId!=null)AutomationProperties.SetAutomationId(item,automationId);
                item.Click+=(_,_)=>action();
                menu.Items.Add(item);
                return item;
            }
            Command(L("New node","新建节点"),()=>Edit(null));
            Command(L("Bulk import…","批量导入…"),Import,"ProxyCatalogImport");
            Command(L("Fetch subscription…","获取订阅…"),()=>
            {
                var added=RemoteProxySubscriptionDialog.Choose(owner,draft);
                if(added is null) return;
                var previous=Current;
                draft.AddRange(added);
                Populate(previous?.Id,previous==system);
            },"ProxyRemoteSubscription");
            var addMenu=ToolWindow.Button(L("+ Add ▾","+ 添加 ▾"),()=>{
                menu.IsOpen=true;
            });
            AutomationProperties.SetAutomationId(addMenu,"ProxyCatalogAdd");
            addMenu.ContextMenu=menu;menu.PlacementTarget=addMenu;
            row.Children.Add(addMenu);
        }
        else { row.Children.Add(add); row.Children.Add(import); }
        edit=ToolWindow.CompactAction("✎",L("Edit node…","编辑节点…"),()=>{if(Selected is { } current)Edit(current);});
        remove=ToolWindow.CompactAction("−",L("Remove node","移除节点"),Remove);
        row.Children.Add(edit); row.Children.Add(remove);
        if(quickRouteOnly){add.Visibility=import.Visibility=edit.Visibility=remove.Visibility=Visibility.Collapsed;}
        if(catalogOnly)
        {
            var menu=new ContextMenu();
            var editItem=new MenuItem{Header=L("Edit node…","编辑节点…")};
            editItem.Click+=(_,_)=>{if(Selected is { } current)Edit(current);};
            var removeItem=new MenuItem{Header=L("Remove node","移除节点")};
            removeItem.Click+=(_,_)=>Remove();
            menu.Items.Add(editItem); menu.Items.Add(new Separator()); menu.Items.Add(removeItem);
            menu.Opened+=(_,_)=>editItem.IsEnabled=removeItem.IsEnabled=Selected!=null;
            options.ContextMenu=menu;
            options.PreviewMouseRightButtonDown+=(_,e)=>{
                for(DependencyObject? child=e.OriginalSource as DependencyObject;child!=null;)
                {
                    if(child is ListBoxItem selected){selected.IsSelected=true;break;}
                    child=child is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                        ? System.Windows.Media.VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);
                }
            };
        }
        testReachability=ToolWindow.CompactAction("↗",L("Check TCP reachability","测试 TCP 连通性"),async()=>await CheckReachabilityAsync());
        testReachability.ToolTip=L("Connects only to this proxy address. Does not send traffic through it.",
            "只连接当前代理地址，不通过代理访问任何网站。");
        if(!catalogOnly)row.Children.Add(testReachability);
        foreach(var action in row.Children.OfType<Button>()){action.Margin=new Thickness(0,0,5,3);action.MinHeight=28;action.Padding=new Thickness(8,3,8,3);}
        panel.Children.Add(row);
        reachabilityStatus=ToolWindow.Label("",12,muted:true); panel.Children.Add(reachabilityStatus);
        AutomationProperties.SetLiveSetting(reachabilityStatus,AutomationLiveSetting.Polite);
        reachabilityStatus.Visibility=Visibility.Collapsed;
        options.Unloaded+=(_,_)=>reachabilityCheck?.Cancel();
        endpoint.TextChanged+=(_,_)=>InvalidateReachability();
        options.SelectionChanged += (_,_)=>Refresh();
        if (prefs.TryGetValue(SavedProxyProfiles.Preference,out var refText)) {
            Guid.TryParse(refText,out var id); initialProfile=id;
        } else initialSystem=!prefs.ContainsKey(ProxyEndpoint.Preference);
        Populate(initialProfile,initialSystem);
    }

    internal static void EditCatalog(Window owner,Func<IReadOnlyList<SavedProxyProfile>> readCatalog,
        Func<IReadOnlyList<SpaceState>> readSpaces,Func<IReadOnlyList<SavedHttpProxyChain>> readPairs,
        Func<IReadOnlyList<SavedProxyProfile>,IReadOnlyList<SavedHttpProxyChain>,bool> saveCatalog) =>
        EditCatalogWithPreview(owner,readCatalog,readSpaces,readPairs,saveCatalog,[]);

    internal static void EditCatalogWithPreview(Window owner,Func<IReadOnlyList<SavedProxyProfile>> readCatalog,
        Func<IReadOnlyList<SpaceState>> readSpaces,Func<IReadOnlyList<SavedHttpProxyChain>> readPairs,
        Func<IReadOnlyList<SavedProxyProfile>,IReadOnlyList<SavedHttpProxyChain>,bool> saveCatalog,
        IReadOnlyList<SavedProxyProfile> preview)
    {
        string caption=L("Manage saved proxies","管理已保存的代理");
        var dialog=new Window { Title=caption, Owner=owner, ShowInTaskbar=false, Width=590, Height=510,
            MinHeight=360, MinWidth=440, WindowStartupLocation=WindowStartupLocation.CenterOwner };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(ToolWindow.Scroller(body));
        body.Children.Add(ToolWindow.Label(caption,19,true));
        var hint=ToolWindow.Label(L("Manage saved endpoints here. Choose which one a Space uses in that Space’s settings.",
            "在这里管理已保存的代理地址；要选择某个空间使用的代理，请在该空间的设置中选择。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(hint);
        bool quit=false;
        if(!BuildCatalogEditor(dialog,body,readCatalog,readSpaces,readPairs,saveCatalog,preview,
            (saved,restart)=>{quit=restart;dialog.DialogResult=saved;}))
            return;
        if(dialog.ShowDialog()==true && quit)
            owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,new Action(()=>Application.Current.Shutdown()));
    }

    // Settings uses this same editor and draft transaction directly. Switching
    // panes or cancelling discards the draft; no proxies activate automatically.
    internal static void RenderCatalog(Window owner,Panel panel,Func<IReadOnlyList<SavedProxyProfile>> readCatalog,
        Func<IReadOnlyList<SpaceState>> readSpaces,Func<IReadOnlyList<SavedHttpProxyChain>> readPairs,
        Func<IReadOnlyList<SavedProxyProfile>,IReadOnlyList<SavedHttpProxyChain>,bool> saveCatalog,Action rerender,Action<Func<bool>> registerDirty)
    {
        BuildCatalogEditor(owner,panel,readCatalog,readSpaces,readPairs,saveCatalog,[],
            (saved,restart)=>{
                registerDirty(()=>false);
                if(saved && restart)
                    owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,new Action(()=>Application.Current.Shutdown()));
                else rerender();
            },registerDirty);
    }

    private static bool BuildCatalogEditor(Window dialog,Panel body,Func<IReadOnlyList<SavedProxyProfile>> readCatalog,
        Func<IReadOnlyList<SpaceState>> readSpaces,Func<IReadOnlyList<SavedHttpProxyChain>> readPairs,
        Func<IReadOnlyList<SavedProxyProfile>,IReadOnlyList<SavedHttpProxyChain>,bool> saveCatalog,
        IReadOnlyList<SavedProxyProfile> preview,Action<bool,bool> finish,Action<Func<bool>>? registerDirty=null)
    {
        var before=readCatalog().ToArray();
        var beforePairs=readPairs().ToArray();
        var initial=before.ToList();
        try
        {
            foreach(var candidate in preview)
            {
                if(initial.Any(node=>node.Id==candidate.Id || DisplayableEndpoint(node)==candidate.Endpoint) ||
                    SavedProxyProfiles.Create(candidate.Name,candidate.Endpoint,initial,candidate.Id)!=candidate)
                    throw new FormatException();
                initial.Add(candidate);
            }
        }
        catch(Exception validationError) when(validationError is FormatException or ArgumentException)
        {
            MessageBox.Show(dialog,L("The proxy catalog changed. Refresh again before adding these nodes.",
                "代理目录已变化，请重新刷新后添加条目。"),L("Proxy catalog","代理目录"),MessageBoxButton.OK,MessageBoxImage.Warning);
            return false;
        }
        var picker=new ProxyProfilePicker(dialog,body,new Dictionary<string,string>(),initial,readSpaces(),catalogOnly:true,existingPairs:beforePairs);
        registerDirty?.Invoke(()=>!before.SequenceEqual(picker.Profiles)||!beforePairs.SequenceEqual(picker.pairDraft));
        if(preview.Count>0)
            body.Children.Add(ToolWindow.Label(L($"{preview.Count} refreshed endpoints are only in this draft. Save to keep them; Cancel discards them.",
                $"{preview.Count} 个刷新后的地址仅在当前草稿中。保存后保留，取消则丢弃。"),12,muted:true));
        var exportRow=new WrapPanel { Margin=new Thickness(0,12,0,0) };
        var includeNames=new CheckBox { Content=L("Include proxy names","包含代理名称"), VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,8,0) };
        exportRow.Children.Add(includeNames);
        var includePairs=new CheckBox {Content=L("Include saved HTTP pairs (JSON)","包含已保存的 HTTP 组合（JSON）"),
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
        exportRow.Children.Add(includePairs);
        exportRow.Children.Add(ToolWindow.Button(L("Export saved proxies…","导出已保存的代理…"),
            ()=>ExportCatalog(dialog,readCatalog(),includeNames.IsChecked==true)));
        exportRow.Children.Add(ToolWindow.Button(L("Export Lino JSON…","导出 Lino JSON…"),
            ()=>ExportCatalog(dialog,readCatalog(),includeNames.IsChecked==true,versioned:true,
                pairs:includePairs.IsChecked==true?readPairs():null)));
        exportRow.ToolTip=L("Exports saved entries only. Unsaved edits and Space routes are not exported.",
            "仅导出已保存条目，不导出未保存的修改或空间路由。");
        body.Children.Add(new Expander{Header=L("Export saved catalog","导出已保存的目录"),Content=exportRow,Margin=new Thickness(0,8,0,4)});
        var error=ToolWindow.Label("",12,muted:true);
        error.TextWrapping=TextWrapping.Wrap;
        error.SetResourceReference(TextBlock.ForegroundProperty,"LinoDangerText");
        body.Children.Add(error);
        var buttons=new DockPanel { LastChildFill=false, Margin=new Thickness(0,10,0,0) };
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>finish(false,false));if(dialog is not ToolWindow)cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Left);buttons.Children.Add(cancel);
        var save=ToolWindow.Button(L("Save","保存"),()=>{
            var after=picker.Profiles.ToArray();
            var afterPairs=picker.pairDraft.ToArray();
            var importedPairs=afterPairs.Except(beforePairs).ToArray();
            if (before.SequenceEqual(after) && importedPairs.Length==0) { finish(true,false); return; }
            var removed=before.Select(p=>p.Id).Except(after.Select(p=>p.Id)).ToArray();
            bool ValidateLive(out bool needsRestart)
            {
                needsRestart=false;
                var live=readCatalog().ToArray();
                if (!before.SequenceEqual(live) || !beforePairs.SequenceEqual(readPairs()))
                {
                    error.Text=L("The saved proxy list changed. Close and reopen this editor.",
                        "已保存代理列表已更改。请关闭后重新打开此编辑器。");
                    return false;
                }
                if(importedPairs.Any(pair=>!SavedHttpProxyChains.TryResolve(pair,after,afterPairs,out _,out _)))
                {
                    error.Text=L("An imported pair no longer matches both draft endpoints. Reopen the editor and import again.",
                        "导入的组合已无法匹配草稿中的两个地址。请重新打开编辑器再导入。");
                    return false;
                }
                var currentSpaces=readSpaces();
                if (removed.Any(id=>SavedProxyProfiles.IsReferenced(id,currentSpaces)))
                {
                    error.Text=L("A Space still uses a proxy marked for removal. Change that Space’s route first.",
                        "仍有空间使用待移除的代理。请先更改该空间的代理路由。");
                    return false;
                }
                if(currentSpaces.Any(space=>space.Preferences.ContainsKey(FixedProxyExceptions.Preference) &&
                    SavedProxyProfiles.EffectiveRoute(space.Preferences,live)!=
                    SavedProxyProfiles.EffectiveRoute(space.Preferences,after)))
                {
                    error.Text=L("Clear direct exceptions in the affected Space before changing its saved proxy endpoint.",
                        "请先清除受影响空间的直连例外，再更改对应的已保存代理地址。");
                    return false;
                }
                needsRestart=currentSpaces.Any(space=>
                    SavedProxyProfiles.EffectiveRoute(space.Preferences,live)!=
                    SavedProxyProfiles.EffectiveRoute(space.Preferences,after));
                return true;
            }
            if (!ValidateLive(out var restart)) return;
            if (restart && MessageBox.Show(dialog,
                L("Some Spaces will use a different endpoint. Save and quit so the new routes take effect next time? Active downloads may be interrupted.",
                  "部分空间的代理路由将更改。是否保存并退出，让新路由在下次启动时生效？正在进行的下载可能中断。"),
                L("Save and quit","保存并退出"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            // The confirmation dialog pumps messages. Check the catalog and live references again before writing.
            if (!ValidateLive(out var stillNeedsRestart)) return;
            if (stillNeedsRestart && !restart)
            {
                error.Text=L("Space routes changed. Review and press Save again.","空间路由已更改。请重新检查并点击保存。");
                return;
            }
            if (!saveCatalog(after,afterPairs))
            {
                error.Text=L("The saved proxy list could not be updated.","代理配置未能保存。");
                return;
            }
            finish(true,stillNeedsRestart);
        });
        save.IsDefault=true;ToolWindow.Accent(save);
        AutomationProperties.SetAutomationId(save,"ProxyCatalogSave");
        AutomationProperties.SetAutomationId(cancel,"ProxyCatalogCancel");
        DockPanel.SetDock(save,Dock.Right);buttons.Children.Add(save);body.Children.Add(buttons);
        return true;
    }

    private static void ExportCatalog(Window owner,IReadOnlyList<SavedProxyProfile> catalog,bool includeNames,bool versioned=false,IReadOnlyList<SavedHttpProxyChain>? pairs=null)
    {
        string title=L("Export saved proxies","导出已保存的代理");
        byte[] data;
        try
        {
            data=versioned?SavedProxyCatalogFile.Write(catalog,includeNames,pairs):
                System.Text.Encoding.UTF8.GetBytes(SavedProxyProfiles.ExportText(catalog,includeNames));
        }
        catch(FormatException)
        {
            MessageBox.Show(owner,L("The catalog needs 1 to 100 valid, distinct endpoints. Names must be valid and unique. Unavailable pairs cannot be exported; uncheck pairs or remove the unavailable ones.",
                "代理列表须包含 1 至 100 个有效且不重复的地址，导出的名称也须有效且不重复。无法导出不可用的组合，请取消勾选或移除这些组合。"),
                title,MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        string extension=versioned?".json":".txt";
        var dialog=new Microsoft.Win32.SaveFileDialog {Title=title,FileName="lino-proxies"+extension,DefaultExt=extension,
            AddExtension=true,OverwritePrompt=false,Filter=versioned?
                L("Lino catalog (*.json)|*.json","Lino 代理目录 (*.json)|*.json"):
                L("UTF-8 text (*.txt)|*.txt","UTF-8 文本 (*.txt)|*.txt")};
        if (dialog.ShowDialog(owner)!=true) return;
        try
        {
            string path=System.IO.Path.GetFullPath(dialog.FileName);
            string directory=System.IO.Path.GetDirectoryName(path)??throw new InvalidOperationException();
            // Don't follow mapped drives, UNC paths, or directory redirects out of the local target.
            if (path.StartsWith(@"\\",StringComparison.Ordinal) ||
                new System.IO.DriveInfo(System.IO.Path.GetPathRoot(path)??"").DriveType==System.IO.DriveType.Network)
                throw new InvalidOperationException();
            for (System.IO.DirectoryInfo? part=new(directory); part!=null; part=part.Parent)
                if ((part.Attributes & System.IO.FileAttributes.ReparsePoint)!=0)
                    throw new InvalidOperationException();
            if (System.IO.File.Exists(path)) throw new System.IO.IOException();
            string temporary=System.IO.Path.Combine(directory,$".lino-proxy-{Guid.NewGuid():N}.tmp");
            bool created=false;
            try
            {
                using (var output=new System.IO.FileStream(temporary,System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,System.IO.FileShare.None))
                {
                    created=true;
                    output.Write(data);
                    output.Flush(flushToDisk:true);
                }
                // A successful rename publishes the whole file. If the selected name
                // already exists or appeared after the dialog, keep it untouched.
                System.IO.File.Move(temporary,path);
                created=false;
            }
            finally
            {
                if (created)
                {
                    try { System.IO.File.Delete(temporary); }
                    catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            MessageBox.Show(owner,L("Could not export. Choose a new file name in an ordinary local folder. Existing files are never overwritten.",
                "无法导出。请在普通本地文件夹中选择新的文件名；不会覆盖现有文件。"),
                title,MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    internal void SelectRoute(Guid? id,bool useSystem)=>Populate(id,useSystem);

    internal void FocusRoute()
    {
        options.BringIntoView();
        options.Focus();
    }

    private Option? Current => options.SelectedItem as Option;
    private SavedProxyProfile? Selected => Current is { Id: { } id } && id!=Guid.Empty
        ? draft.FirstOrDefault(profile=>profile.Id==id) : null;

    private void Populate(Guid? id,bool systemMode=false)
    {
        var choice = catalogOnly ? new List<Option>() : new List<Option> { system,manual };
        choice.AddRange(draft.OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).Select(p=>new Option(catalogOnly?p.Name:L("Saved · ","已保存 · ")+p.Name,p.Id,Endpoint:DisplayableEndpoint(p)??L("Invalid endpoint","代理地址无效"))));
        if (!catalogOnly && id is not null && !choice.Any(c=>c.Id==id)) { choice.Add(missing); id=Guid.Empty; }
        options.ItemsSource=choice;
        options.SelectedItem=catalogOnly ? choice.FirstOrDefault(c=>c.Id==id) ?? choice.FirstOrDefault()
            : id is not null ? choice.First(c=>c.Id==id) : systemMode ? system : manual;
        Refresh();
    }

    private void Refresh()
    {
        endpoint.Visibility=Current==manual ? Visibility.Visible : Visibility.Collapsed;
        var selected=Selected;
        routeSummary.Text=selected==null ? "" : DisplayableEndpoint(selected) ?? L("Invalid endpoint","代理地址无效");
        if(catalogOnly && draft.Count==0)routeSummary.Text=L("No saved nodes. Add or import one to get started.","尚无节点，可新建或导入。");
        routeSummary.Visibility=(!catalogOnly && selected!=null)||(catalogOnly && draft.Count==0)?Visibility.Visible:Visibility.Collapsed;
        edit.IsEnabled=remove.IsEnabled=selected!=null;
        InvalidateReachability();
    }

    private string? ReachabilityEndpoint()
    {
        if (Selected is {} selected) return DisplayableEndpoint(selected);
        if (Current!=manual) return null;
        try { return ProxyEndpoint.Normalize(endpoint.Text.Trim()); }
        catch (FormatException) { return null; }
    }

    private void ShowReachability(string text)
    {
        reachabilityStatus.Text=text;
        reachabilityStatus.Visibility=text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void InvalidateReachability()
    {
        reachabilityCheck?.Cancel();
        ShowReachability("");
        testReachability.IsEnabled=reachabilityCheck==null && ReachabilityEndpoint()!=null;
    }

    private async Task CheckReachabilityAsync()
    {
        if (reachabilityCheck!=null || ReachabilityEndpoint() is not {} address) return;
        using var check=new CancellationTokenSource();
        reachabilityCheck=check;
        testReachability.IsEnabled=false;
        ShowReachability(L($"Checking {address}…",$"正在测试 {address}…"));
        try {
            var result=await ProxyReachability.CheckAsync(address,check.Token);
            if (!owner.IsVisible || check.IsCancellationRequested) return;
            ShowReachability(result.Status switch {
                ProxyReachabilityStatus.Reachable => L($"TCP connection opened ({result.ElapsedMilliseconds} ms). Proxy forwarding was not tested.",
                    $"TCP 连接成功（{result.ElapsedMilliseconds} 毫秒），未测试代理转发。"),
                ProxyReachabilityStatus.TimedOut => L("TCP connection timed out.","TCP 连接超时。"),
                ProxyReachabilityStatus.Unreachable => L("Could not open a TCP connection.","未能建立 TCP 连接。"),
                _ => ""
            });
        } finally {
            reachabilityCheck=null;
            if(owner.IsVisible) testReachability.IsEnabled=ReachabilityEndpoint()!=null;
        }
    }

    internal Dictionary<string,string> ApplyTo(IReadOnlyDictionary<string,string> prefs)
    {
        if (catalogOnly) throw new InvalidOperationException("A catalog editor does not select a Space route.");
        var result = new Dictionary<string,string>(prefs);
        result.Remove(ProxyEndpoint.Preference); result.Remove(SavedProxyProfiles.Preference);
        if (Current==manual) {
            result[ProxyEndpoint.Preference]=ProxyEndpoint.Normalize(endpoint.Text.Trim());
        } else if (Current!=system) {
            if (Selected is not { } p) throw new FormatException("Choose a valid saved proxy or use the system route.");
            ProxyEndpoint.Normalize(p.Endpoint);
            result[SavedProxyProfiles.Preference]=p.Id.ToString("D");
        }
        return result;
    }

    private void Edit(SavedProxyProfile? previous)
    {
        string caption=previous == null ? L("Add saved proxy","添加代理配置") : L("Edit saved proxy","编辑代理配置");
        var dialog = new Window { Title=caption, Owner=owner, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=460,SizeToContent=SizeToContent.Height,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        var sheet=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(caption,19,true));
        var guidance=ToolWindow.Label(L("Name an HTTP, HTTPS or SOCKS5 route so you can select it again in a Space.",
            "为 HTTP、HTTPS 或 SOCKS5 路由命名，以便在空间中复用。"),12,muted:true);
        guidance.Margin=new Thickness(0,4,0,16);body.Children.Add(guidance);
        var name = ToolWindow.Entry(L("Name","名称"),previous?.Name ?? "");
        var address = ToolWindow.Entry(L("Endpoint","代理地址"),previous!=null?DisplayableEndpoint(previous) ?? "" : Current==manual?endpoint.Text:"");
        body.Children.Add(ToolWindow.FormField(L("Name","名称"),name));
        body.Children.Add(ToolWindow.FormField(L("Proxy address","代理地址"),address));
        var hint=ToolWindow.Label(L("For example: socks5://127.0.0.1:1080. Do not include credentials.","例如 socks5://127.0.0.1:1080。不要包含账号密码。"),11.5,muted:true);
        hint.Margin=new Thickness(0,0,0,5);body.Children.Add(hint);
        var notice=ToolWindow.Label("",12);notice.SetResourceReference(TextBlock.ForegroundProperty,"LinoDangerText");body.Children.Add(notice);
        var buttons=new DockPanel { LastChildFill=false, Margin=new Thickness(0,10,0,0) };
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Left);buttons.Children.Add(cancel);
        SavedProxyProfile? made = null;
        var save = ToolWindow.Button(L("Save","保存"),()=>{
            try { made=SavedProxyProfiles.Create(name.Text,address.Text,draft,previous?.Id);dialog.DialogResult=true; }
            catch(FormatException ex) { notice.Text=L(ex.Message,"请输入有效的代理地址，不要填写账号密码、路径或参数。");address.Focus(); }
            catch(ArgumentException ex) { notice.Text=L(ex.Message,"请输入 1 至 60 个字符且不重复的名称。");name.Focus(); }
        });
        save.IsDefault=true;
        ToolWindow.Accent(save);
        DockPanel.SetDock(save,Dock.Right);buttons.Children.Add(save);body.Children.Add(buttons);dialog.Content=sheet;
        dialog.Loaded+=(_,_)=>{LinoMotion.RevealOpacity(sheet,.8);name.Focus();name.SelectAll();};
        if (dialog.ShowDialog()!=true || made==null) return;
        int index=previous is null ? -1 : draft.IndexOf(previous);
        if (index<0) draft.Add(made); else draft[index]=made;
        Populate(made.Id);
    }

    private static string? DisplayableEndpoint(SavedProxyProfile proxy)
    {
        try { return ProxyEndpoint.Normalize(proxy.Endpoint); }
        catch (FormatException) { return null; }
    }

    private static System.IO.FileStream OpenLocalImport(string selected)
    {
        if (!System.IO.Path.IsPathFullyQualified(selected)) throw new InvalidOperationException();
        string path=System.IO.Path.GetFullPath(selected);
        if (path.StartsWith(@"\\",StringComparison.Ordinal) ||
            new System.IO.DriveInfo(System.IO.Path.GetPathRoot(path)??"").DriveType is not
                (System.IO.DriveType.Fixed or System.IO.DriveType.Removable or System.IO.DriveType.CDRom))
            throw new InvalidOperationException();
        var file=new System.IO.FileInfo(path);
        for (System.IO.DirectoryInfo? part=file.Directory;part is not null;part=part.Parent)
            if ((part.Attributes&System.IO.FileAttributes.ReparsePoint)!=0) throw new InvalidOperationException();
        if ((file.Attributes&(System.IO.FileAttributes.ReparsePoint|System.IO.FileAttributes.Directory))!=0)
            throw new InvalidOperationException();
        return System.IO.File.Open(path,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read);
    }

    private void Import()
    {
        string title=L("Paste proxy endpoints","粘贴导入代理");
        var dialog=new Window {Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=490,SizeToContent=SizeToContent.Height,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        var sheet=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        var hint=ToolWindow.Label(L("Paste endpoints or open a UTF-8 list. Use one HTTP, HTTPS or SOCKS5 endpoint per line with optional #name. No credentials or subscription URLs.",
            "粘贴地址或打开 UTF-8 列表。每行一个 HTTP、HTTPS 或 SOCKS5 地址，可附 #名称。不填写账号密码或订阅链接。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        hint.Margin=new Thickness(0,4,0,10); body.Children.Add(hint);
        var subscription=new CheckBox
        {
            Content=L("Local subscription content (text or Base64)","本地订阅内容（文本或 Base64）"),
            Margin=new Thickness(0,0,0,6)
        };
        AutomationProperties.SetAutomationId(subscription,"ProxySubscriptionContent");
        body.Children.Add(subscription);
        var subscriptionHint=ToolWindow.Label(
            L("Reads only local content: HTTP(S) or SOCKS5 addresses with explicit ports and no credentials. Unsupported entries are skipped. Lino does not fetch, refresh or activate anything.",
              "只读取本地内容，识别带端口、不含凭据的 HTTP(S) 或 SOCKS5 地址，跳过不支持的记录。Lino 不联网、不刷新、不启用代理。"),
            12,muted:true);
        subscriptionHint.TextWrapping=TextWrapping.Wrap;
        subscriptionHint.Visibility=Visibility.Collapsed;
        body.Children.Add(subscriptionHint);
        var entry=ToolWindow.Entry(title,"");
        entry.AcceptsReturn=true;entry.Height=120;entry.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        AutomationProperties.SetAutomationId(entry,"ProxyImportInput");
        body.Children.Add(entry);
        var notice=ToolWindow.Label("",12);notice.Margin=new Thickness(0,8,0,4);body.Children.Add(notice);
        var previewText=ToolWindow.Label("",12,muted:true);
        var scroller=ToolWindow.Scroller(previewText);scroller.MaxHeight=106;scroller.Visibility=Visibility.Collapsed;
        body.Children.Add(scroller);
        IReadOnlyList<SavedProxyProfile> candidate=[];
        IReadOnlyList<SavedHttpProxyChain> candidatePairs=[];
        var buttons=new DockPanel {LastChildFill=false,Margin=new Thickness(0,12,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);cancel.IsCancel=true;
        AutomationProperties.SetAutomationId(cancel,"ProxyImportCancel");
        DockPanel.SetDock(cancel,Dock.Left);buttons.Children.Add(cancel);
        var confirm=ToolWindow.Button(L("Add to draft","加入草稿"),()=>dialog.DialogResult=true);confirm.IsEnabled=false;
        AutomationProperties.SetAutomationId(confirm,"ProxyImportConfirm");
        ToolWindow.Accent(confirm);
        DockPanel.SetDock(confirm,Dock.Right);buttons.Children.Add(confirm);
        void ClearPreview() {
            candidate=[];candidatePairs=[];notice.Text="";previewText.Text="";scroller.Visibility=Visibility.Collapsed;confirm.IsEnabled=false;
        }
        void ShowPreview()
        {
            previewText.Text=string.Join(Environment.NewLine,candidate.Select(item=>
                item.Name==item.Endpoint ? item.Endpoint : $"{item.Name} · {item.Endpoint}")
                .Concat(candidatePairs.Select(pair=>$"{pair.Name} · {pair.First.Endpoint} → {pair.Second.Endpoint}")));
            bool anything=candidate.Count>0 || candidatePairs.Count>0;
            scroller.Visibility=anything?Visibility.Visible:Visibility.Collapsed;
            confirm.IsEnabled=anything;
        }
        entry.TextChanged+=(_,_)=>ClearPreview();
        var preview=ToolWindow.Button(L("Preview","预览"),()=>{
            ClearPreview();
            if(subscription.IsChecked==true)
            {
                try
                {
                    var imported=SavedProxySubscriptionContent.Preview(entry.Text,draft);
                    candidate=imported.Profiles;
                    notice.Text=L($"New: {candidate.Count}. Duplicates skipped: {imported.Duplicates}. Invalid or unsupported: {imported.Unsupported}.",
                        $"新增 {candidate.Count} 项，跳过 {imported.Duplicates} 项重复记录和 {imported.Unsupported} 项无效或不支持的记录。");
                    ShowPreview();
                }
                catch(FormatException)
                {
                    notice.Text=L("Expected local UTF-8 text or one Base64 bundle, up to 64 KiB and 100 lines.",
                        "请输入本地 UTF-8 文本或一层 Base64 内容，最多 64 KiB、100 行。");
                }
                return;
            }
            try { candidate=SavedProxyProfiles.ParseImport(entry.Text,draft); }
            catch (ProxyImportLineException ex) {
                notice.Text=L($"Invalid endpoint on line {ex.Line}. Nothing was imported.",$"第 {ex.Line} 行代理地址无效，未导入任何配置。");
                return;
            }
            catch (FormatException ex) {
                notice.Text=L(ex.Message,"每次最多粘贴 100 个代理地址，总长不超过 32768 字符。");
                return;
            }
            notice.Text=candidate.Count==0?L("No new endpoints. Duplicates are skipped.","没有新地址，重复项会跳过。"):
                L($"New endpoints: {candidate.Count}. Duplicates are skipped.",$"新增 {candidate.Count} 个代理地址，重复项已跳过。");
            ShowPreview();
        });
        AutomationProperties.SetAutomationId(preview,"ProxyImportPreview");
        var open=ToolWindow.Button(L("Open text file…","打开文本文件…"),()=>{
            bool subscriptionMode=subscription.IsChecked==true;
            var picker=new Microsoft.Win32.OpenFileDialog { CheckFileExists=true, Multiselect=false,
                Filter=subscriptionMode?L("Text or Base64 files (*.txt;*.b64)|*.txt;*.b64","文本或 Base64 文件 (*.txt;*.b64)|*.txt;*.b64")
                    :L("Text files (*.txt)|*.txt","文本文件 (*.txt)|*.txt") };
            if (picker.ShowDialog(dialog)!=true) return;
            try {
                using var input=OpenLocalImport(picker.FileName);
                entry.Text=subscriptionMode?SavedProxySubscriptionContent.ReadText(input):SavedProxyProfiles.ReadImportText(input);
                ClearPreview();
                notice.Text=L("Text loaded. Preview before adding endpoints.","文本已载入，请先预览再添加。");
            }
            catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException) {
                ClearPreview();
                notice.Text=L("Could not read a local UTF-8 list. The previous text was kept.","无法读取本地 UTF-8 列表，已保留原文字。");
            }
        });

        var openSingBox=ToolWindow.Button(L("Open sing-box JSON…","打开 sing-box JSON…"),()=>{
            var picker=new Microsoft.Win32.OpenFileDialog { CheckFileExists=true,Multiselect=false,
                Filter=L("JSON files (*.json)|*.json","JSON 文件 (*.json)|*.json") };
            if (picker.ShowDialog(dialog)!=true) return;
            ClearPreview();
            try
            {
                using var input=OpenLocalImport(picker.FileName);
                var imported=SingBoxListenerImport.Read(input,draft);
                candidate=imported.Profiles;
                notice.Text=L($"New local listeners: {candidate.Count}. Unsupported listeners skipped: {imported.Skipped}. Start sing-box separately.",
                    $"可新增 {candidate.Count} 个本地监听地址，跳过 {imported.Skipped} 个不支持的监听。请单独启动 sing-box。");
                ShowPreview();
            }
            catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
            {
                notice.Text=L("Could not read a supported local sing-box JSON configuration.",
                    "无法读取受支持的本地 sing-box JSON 配置。");
            }
        });
        openSingBox.ToolTip=L("Reads only explicit loopback HTTP, mixed or SOCKS listeners without authentication or TLS. Does not start sing-box.",
            "只读取明确绑定在回环地址、无认证及 TLS 的 HTTP、mixed 或 SOCKS 监听。不启动 sing-box。");
        var openLocalCatalog=ToolWindow.Button(L("Open Lino JSON…","打开 Lino JSON…"),()=>{
            var picker=new Microsoft.Win32.OpenFileDialog {CheckFileExists=true,Multiselect=false,
                Filter=L("Lino catalog (*.json)|*.json","Lino 代理目录 (*.json)|*.json")};
            if(picker.ShowDialog(dialog)!=true) return;
            ClearPreview();
            try
            {
                using var input=OpenLocalImport(picker.FileName);
                var imported=SavedProxyCatalogFile.Read(input,draft,pairDraft);
                candidate=imported.Profiles;
                if(catalogOnly) candidatePairs=imported.Pairs;
                int skippedPairs=imported.SkippedPairs+imported.Pairs.Count-candidatePairs.Count;
                notice.Text=L($"New: {candidate.Count}. Duplicates skipped: {imported.Duplicates}. Unsupported skipped: {imported.Unsupported}.",
                    $"新增 {candidate.Count} 项，跳过 {imported.Duplicates} 项重复记录和 {imported.Unsupported} 项不支持的记录。");
                if(candidatePairs.Count+skippedPairs>0)
                    notice.Text+=catalogOnly
                        ?L($" HTTP pairs: {candidatePairs.Count} new, {skippedPairs} skipped. None are activated.",
                            $" HTTP 组合：新增 {candidatePairs.Count} 个，跳过 {skippedPairs} 个，不会自动启用。")
                        :L(" Import pairs in Settings → Proxies, not Space settings.",
                            " 请在「设置 → 代理」中导入组合，空间设置不导入组合。");
                ShowPreview();
            }
            catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or
                FormatException or ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
            {
                notice.Text=L("Could not read a local Lino proxy catalog (v1/v2). Nothing was imported.",
                    "无法读取本地 Lino 代理目录（v1/v2），未导入任何记录。");
            }
        });
        void ShowMode()
        {
            ClearPreview();
            bool enabled=subscription.IsChecked==true;
            subscriptionHint.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
            hint.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
            open.Content=enabled?L("Open local subscription file…","打开本地订阅文件…"):L("Open text file…","打开文本文件…");
        }
        subscription.Checked+=(_,_)=>ShowMode();
        subscription.Unchecked+=(_,_)=>ShowMode();
        var fileButtons=new WrapPanel { Margin=new Thickness(0,0,0,8) };
        open.Margin=new Thickness(0,0,8,0);
        openLocalCatalog.Margin=new Thickness(0,0,8,0);
        fileButtons.Children.Add(open);fileButtons.Children.Add(openLocalCatalog);fileButtons.Children.Add(openSingBox);
        body.Children.Insert(body.Children.IndexOf(entry),fileButtons);
        preview.Margin=new Thickness(0,0,8,0);
        DockPanel.SetDock(preview,Dock.Right);buttons.Children.Add(preview);body.Children.Add(buttons);dialog.Content=sheet;
        dialog.Loaded+=(_,_)=>{LinoMotion.RevealOpacity(sheet,.8);entry.Focus();};
        if(dialog.ShowDialog()!=true) return;
        var previous=Current;
        draft.AddRange(candidate);
        pairDraft.AddRange(candidatePairs);
        Populate(previous?.Id,previous==system);
    }

    private void Remove()
    {
        if (Selected is not { } p) return;
        if (SavedProxyProfiles.IsReferenced(p.Id,spaces)) {
            MessageBox.Show(owner,L("A Space still uses this proxy. Select and save a different route there before removing it.",
                "仍有空间使用此代理。请先在对应空间选择并保存其它路由，再移除。"));
            return;
        }
        if (MessageBox.Show(owner,L($"Remove saved proxy {p.Name}?",$"移除代理配置「{p.Name}」？"),L("Remove proxy","移除代理"),
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        draft.Remove(p); Populate(initialProfile,initialSystem);
    }
}
