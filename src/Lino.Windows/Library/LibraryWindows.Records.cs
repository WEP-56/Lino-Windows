using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;

internal static partial class LibraryWindows
{
    internal static void Show(MainWindow owner, BrowserStore store, Guid spaceId, string section, Action<string> openUrl, Action? onBookmarksChanged = null)
    {
        const int pageSize = 30;
        string history = L("History", "历史记录"), bookmarks = L("Bookmarks", "书签");
        var w = new ToolWindow(owner, L("Library", "资料库"));
        var selected = section == "Bookmarks" ? "Bookmarks" : "History";
        int offset = 0;
        var rows = new StackPanel();
        var scroll = Scroller(rows);
        var input = Entry(L("Search by title or URL", "按标题或网址搜索"), "");
        var bar = new WrapPanel();
        var pageText = Label("", 12, muted: true);
        Button prev = null!, next = null!;
        prev = Button(L("Previous", "上一页"), () => { offset = Math.Max(0, offset - pageSize); Load(); scroll.ScrollToHome(); });
        next = Button(L("Next", "下一页"), () => { offset += pageSize; Load(); scroll.ScrollToHome(); });
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        debounce.Tick += (_, _) => { debounce.Stop(); Load(); };
        input.TextChanged += (_, _) => { offset = 0; debounce.Stop(); debounce.Start(); };
        w.Closed += (_, _) => debounce.Stop();

        string[]? PromptFields(string title, params (string Label, string Value)[] fields)
        {
            var dialog = new Window
            {
                Title = title,
                Owner = w,
                Width = 390,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            ToolWindowAppearance.Apply(dialog);
            var body = new StackPanel { Margin = new Thickness(20) };
            var boxes = new List<TextBox>();
            var heading = Label(title, 18, true);
            heading.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(heading);
            foreach (var (fieldLabel, fieldValue) in fields)
            {
                var l = Label(fieldLabel, 12, muted: true);
                l.Margin = new Thickness(0, 6, 0, 4);
                body.Children.Add(l);
                var box = new TextBox { Text = fieldValue, Padding = new Thickness(8, 6, 8, 6) };
                System.Windows.Automation.AutomationProperties.SetName(box, fieldLabel);
                boxes.Add(box);
                body.Children.Add(box);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = new Button { Content = L("Cancel", "取消"), IsCancel = true, Padding = new Thickness(11, 5, 11, 5) };
            var ok = new Button { Content = L("Save", "保存"), IsDefault = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(13, 5, 13, 5) };
            ok.SetResourceReference(Control.BackgroundProperty, "Selected");
            ok.Click += (_, _) => dialog.DialogResult = true;
            actions.Children.Add(cancel);
            actions.Children.Add(ok);
            body.Children.Add(actions);
            dialog.Content = body;
            dialog.Loaded += (_, _) => { boxes[0].Focus(); boxes[0].SelectAll(); };
            return dialog.ShowDialog() == true ? boxes.Select(b => b.Text).ToArray() : null;
        }

        void NotifyBookmarks() => onBookmarksChanged?.Invoke();

        void Row(string title, string subtitle, string info, Action open, Action remove)
        {
            var more = Button(L("Remove", "移除"), remove);
            more.VerticalAlignment = VerticalAlignment.Center;
            var text = new StackPanel();
            var main = Label(string.IsNullOrEmpty(title) ? subtitle : title, 14, true);
            main.TextWrapping = TextWrapping.NoWrap;
            main.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(main);
            var sub = Label(subtitle, 12, muted: true);
            sub.TextWrapping = TextWrapping.NoWrap;
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.ToolTip = subtitle;
            text.Children.Add(sub);
            if (info.Length != 0) text.Children.Add(Label(info, 11, muted: true));
            var b = Button(main.Text, open);
            b.Content = text;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(7);
            b.Background = Brushes.Transparent;
            b.BorderThickness = new Thickness(0);
            rows.Children.Add(SettingsCard(b, more));
        }

        void CreateFolder(Guid? parentId)
        {
            var res = PromptFields(
                parentId is null ? L("New folder", "新建文件夹") : L("New subfolder", "新建子文件夹"),
                (L("Folder name", "文件夹名称"), L("New folder", "新建文件夹")));
            if (res is null) return;
            var name = res[0].Trim();
            if (name.Length == 0)
            {
                LinoContentDialog.Notice(w, L("Folder name required", "请输入文件夹名称"), L("Enter a name for the folder.", "请输入有效的文件夹名称。"));
                return;
            }
            store.CreateBookmarkFolder(spaceId, name, parentId);
            if (parentId is { } pid) store.SetBookmarkFolderExpanded(spaceId, pid, true);
            NotifyBookmarks();
            Load();
        }

        void AddBookmark(Guid? parentId)
        {
            var res = PromptFields(L("Add favorite", "添加收藏"),
                (L("Name", "名称"), ""),
                (L("Website address", "网址"), ""));
            if (res is null) return;
            var resolved = MainWindow.ResolveBookmarkHttpUrl(res[1].Trim());
            if (resolved is null)
            {
                LinoContentDialog.Notice(w, L("Invalid website address", "网址无效"), L("Enter an HTTP or HTTPS address.", "请输入 HTTP 或 HTTPS 网址。"));
                return;
            }
            var title = string.IsNullOrWhiteSpace(res[0]) ? resolved.Host : res[0].Trim();
            store.AddBookmarkNode(spaceId, resolved.AbsoluteUri, title, parentId);
            if (parentId is { } pid) store.SetBookmarkFolderExpanded(spaceId, pid, true);
            NotifyBookmarks();
            Load();
        }

        void RenderBookmarkTreeNode(BookmarkNode node, int depth, Dictionary<Guid, List<BookmarkNode>> childrenByParent)
        {
            bool isFolder = node.Kind == BookmarkNodeKind.Folder;
            var kids = isFolder ? (childrenByParent.GetValueOrDefault(node.Id) ?? []) : [];

            var lead = new Grid();
            lead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            lead.ColumnDefinitions.Add(new ColumnDefinition());

            var iconStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Math.Min(depth, 8) * 16, 0, 8, 0)
            };
            if (isFolder)
            {
                var arrow = MainWindow.Glyph(node.Expanded ? "Down" : "ChevronRight", 12, "LinoTextSecondary");
                arrow.Margin = new Thickness(0, 0, 6, 0);
                iconStack.Children.Add(arrow);
                iconStack.Children.Add(MainWindow.Glyph(node.Expanded ? "FolderOpen" : "Folder", 16, "LinoTextSecondary"));
            }
            else
            {
                iconStack.Children.Add(MainWindow.Glyph("Bookmark", 16, "LinoTextSecondary"));
            }
            lead.Children.Add(iconStack);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var main = Label(node.Title, 13, isFolder);
            main.TextWrapping = TextWrapping.NoWrap;
            main.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(main);
            if (!isFolder && node.Url is { } url)
            {
                var sub = Label(url, 11, muted: true);
                sub.TextWrapping = TextWrapping.NoWrap;
                sub.TextTrimming = TextTrimming.CharacterEllipsis;
                sub.ToolTip = url;
                text.Children.Add(sub);
            }
            Grid.SetColumn(text, 1);
            lead.Children.Add(text);

            var clickBtn = Button(node.Title, () =>
            {
                if (isFolder)
                {
                    store.SetBookmarkFolderExpanded(spaceId, node.Id, !node.Expanded);
                    NotifyBookmarks();
                    Load();
                }
                else if (node.Url is { } targetUrl)
                {
                    w.Close();
                    openUrl(targetUrl);
                }
            });
            clickBtn.Content = lead;
            clickBtn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            clickBtn.Padding = new Thickness(6, 5, 6, 5);
            clickBtn.Background = Brushes.Transparent;
            clickBtn.BorderThickness = new Thickness(0);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (isFolder)
            {
                var addSub = Button(L("+ Folder", "+ 子文件夹"), () => CreateFolder(node.Id));
                addSub.Margin = new Thickness(0, 0, 4, 0);
                actions.Children.Add(addSub);
            }
            var editBtn = Button(isFolder ? L("Rename", "重命名") : L("Edit", "编辑"), () =>
            {
                if (isFolder)
                {
                    var res = PromptFields(L("Rename folder", "重命名文件夹"), (L("Folder name", "文件夹名称"), node.Title));
                    if (res is null || string.IsNullOrWhiteSpace(res[0])) return;
                    store.RenameBookmarkNode(spaceId, node.Id, res[0].Trim());
                }
                else
                {
                    var res = PromptFields(L("Edit favorite", "编辑收藏"), (L("Name", "名称"), node.Title), (L("Website address", "网址"), node.Url ?? ""));
                    if (res is null) return;
                    var resolved = MainWindow.ResolveBookmarkHttpUrl(res[1].Trim());
                    if (resolved is null)
                    {
                        LinoContentDialog.Notice(w, L("Invalid website address", "网址无效"), L("Enter an HTTP or HTTPS address.", "请输入 HTTP 或 HTTPS 网址。"));
                        return;
                    }
                    store.RenameBookmarkNode(spaceId, node.Id, string.IsNullOrWhiteSpace(res[0]) ? resolved.Host : res[0].Trim(), resolved.AbsoluteUri);
                }
                NotifyBookmarks();
                Load();
            });
            editBtn.Margin = new Thickness(0, 0, 4, 0);
            actions.Children.Add(editBtn);

            var removeBtn = Button(L("Remove", "移除"), () =>
            {
                if (isFolder && kids.Count > 0 &&
                    MessageBox.Show(w,
                        L($"Delete folder “{node.Title}” and all favorites inside it?", $"删除文件夹“{node.Title}”及其中的所有收藏项？"),
                        L("Delete folder", "删除文件夹"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                store.RemoveBookmarkNode(spaceId, node.Id);
                NotifyBookmarks();
                Load();
            });
            actions.Children.Add(removeBtn);

            rows.Children.Add(SettingsCard(clickBtn, actions));

            if (isFolder && node.Expanded)
                foreach (var child in kids)
                    RenderBookmarkTreeNode(child, depth + 1, childrenByParent);
        }

        void Load()
        {
            rows.Children.Clear();
            var skip = offset;
            int count;
            bool paging = true;
            if (selected == "History")
            {
                var entries = store.GetHistory(spaceId, input.Text, pageSize + 1, skip);
                count = entries.Count;
                foreach (var e in entries.Take(pageSize))
                    Row(e.Title, e.Url, e.LastVisited.ToLocalTime().ToString("g") + "  ·  " + L($"{e.VisitCount} visits", $"{e.VisitCount} 次访问"),
                        () => { w.Close(); openUrl(e.Url); }, () => { store.RemoveHistory(spaceId, e.Url); Load(); });
            }
            else if (input.Text.Trim().Length > 0)
            {
                var entries = store.GetBookmarks(spaceId, input.Text.Trim(), pageSize + 1, skip);
                count = entries.Count;
                foreach (var e in entries.Take(pageSize))
                    Row(e.Title, e.Url, e.AddedAt.ToLocalTime().ToString("g"),
                        () => { w.Close(); openUrl(e.Url); },
                        () => { store.RemoveBookmarkNode(spaceId, e.Id); NotifyBookmarks(); Load(); });
            }
            else
            {
                paging = false;
                var tree = store.GetBookmarkTree(spaceId);
                count = tree.Count;
                if (count > 0)
                {
                    var childrenByParent = new Dictionary<Guid, List<BookmarkNode>>();
                    foreach (var n in tree)
                    {
                        var key = n.ParentId ?? Guid.Empty;
                        if (!childrenByParent.TryGetValue(key, out var list))
                            childrenByParent[key] = list = [];
                        list.Add(n);
                    }
                    foreach (var root in childrenByParent.GetValueOrDefault(Guid.Empty) ?? [])
                        RenderBookmarkTreeNode(root, 0, childrenByParent);
                }
            }

            if (paging && count == 0 && offset != 0) { offset -= pageSize; Load(); return; }
            if (count == 0)
            {
                var empty = Label(input.Text.Length != 0 ? L("No matching entries.", "没有匹配项。") :
                    selected == "History" ? L("Pages visited in this Space will appear here.", "此空间访问过的页面将显示在这里。") :
                    L("Add favorites from the sidebar, browser menu, or import a bookmarks file.", "可从侧栏、浏览器菜单添加收藏，或导入书签文件。"), 14, muted: true);
                var emptyState = new StackPanel { Margin = new Thickness(12, 28, 12, 30) };
                var glyph = MainWindow.Glyph(input.Text.Length != 0 ? "Search" : selected == "History" ? "History" : "Bookmark", 24, "LinoTextSecondary");
                glyph.HorizontalAlignment = HorizontalAlignment.Center;
                glyph.Margin = new Thickness(0, 0, 0, 10);
                empty.TextAlignment = TextAlignment.Center;
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                emptyState.Children.Add(glyph);
                emptyState.Children.Add(empty);
                rows.Children.Add(emptyState);
            }
            prev.IsEnabled = paging && offset > 0;
            next.IsEnabled = paging && count > pageSize;
            pageText.Text = !paging
                ? (count == 0 ? "" : L($"{count} items", $"共 {count} 项"))
                : (count == 0 ? "" : $"{offset + 1}–{offset + Math.Min(count, pageSize)}");
        }

        void Draw(string key)
        {
            debounce.Stop();
            selected = key;
            offset = 0;
            input.Text = "";
            debounce.Stop();
            bar.Children.Clear();
            var name = key == "History" ? history : bookmarks;
            w.Section(name, key == "History" ? L("Recently visited pages in this Space.", "此空间最近浏览的页面。") :
                L("Favorites and bookmark folders shared with this Space's sidebar.", "与此空间侧栏收藏区共享的收藏夹和文件夹。"));
            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            // Reparent the query field before switching Library sections.
            if (input.Parent is Panel parent) parent.Children.Remove(input);
            input.ToolTip = L("Search by title or URL", "按标题或网址搜索");
            var inputLabel = Label((string)input.ToolTip, 12, muted: true);
            inputLabel.Margin = new Thickness(0, 0, 0, 6);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(input, inputLabel);
            header.Children.Add(inputLabel);
            header.Children.Add(input);
            if (bar.Parent is Panel old) old.Children.Remove(bar);
            bar.Margin = new Thickness(0, 8, 0, 12);
            header.Children.Add(bar);
            if (key == "History")
            {
                bar.Children.Add(Button(L("Clear history…", "清除历史记录…"), () =>
                {
                    if (MessageBox.Show(w, L("Clear all browsing history in this Space? This cannot be undone.", "清除此空间全部浏览历史？此操作无法撤销。"), history, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    {
                        store.ClearHistory(spaceId);
                        offset = 0;
                        Load();
                    }
                }));
                var import = new Button { Content = L("Import history…", "导入历史记录…"), Padding = new Thickness(10, 5, 10, 5) };
                import.Click += async (_, _) =>
                {
                    var path = BrowserImportDialogs.Pick(w, history: true, L("Choose a copy of Chromium History or Firefox places.sqlite", "选择 Chromium History 或 Firefox places.sqlite 的副本"));
                    if (path == null) return;
                    import.IsEnabled = false; w.IsEnabled = false; w.Cursor = Cursors.Wait;
                    try
                    {
                        var n = await Task.Run(() => store.ImportHistory(spaceId, path));
                        if (!w.IsVisible) return;
                        input.Clear(); offset = 0; Load();
                        MessageBox.Show(w, L($"Imported or updated {n} history entries in this Space.", $"已向此空间导入或更新 {n} 条历史记录。"), history);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
                    {
                        if (w.IsVisible) MessageBox.Show(w, ex.Message, history, MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    finally { w.IsEnabled = true; w.Cursor = null; import.IsEnabled = true; }
                };
                bar.Children.Add(import);
            }
            if (key == "Bookmarks")
            {
                void ImportBookmarks(bool asPins)
                {
                    var caption = asPins ? L("Import as pinned tabs", "导入为固定标签") : L("Import browser bookmarks", "导入浏览器书签");
                    var path = BrowserImportDialogs.Pick(w, history: false, caption);
                    if (path == null) return;
                    try
                    {
                        if (asPins)
                        {
                            int count = owner.ImportPinnedTabs(spaceId, path);
                            MessageBox.Show(w, L($"Imported {count} pinned tabs into this Space. They will load when opened.", $"已向此空间导入 {count} 个固定标签，打开后才会加载。"), caption);
                        }
                        else
                        {
                            int count = store.ImportBookmarks(spaceId, path);
                            input.Clear(); offset = 0; NotifyBookmarks(); Load();
                            MessageBox.Show(w, L($"Imported {count} new bookmarks into this Space.", $"已向此空间导入 {count} 个新书签。"), caption);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or BrowserStateConflictException)
                    {
                        MessageBox.Show(w, ex.Message, caption, MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                bar.Children.Add(Button(L("Add favorite…", "添加收藏…"), () => AddBookmark(null)));
                bar.Children.Add(Button(L("New folder…", "新建文件夹…"), () => CreateFolder(null)));
                bar.Children.Add(Button(L("Import bookmarks…", "导入书签…"), () => ImportBookmarks(false)));
                bar.Children.Add(Button(L("Import as pinned tabs…", "导入为固定标签…"), () => ImportBookmarks(true)));
            }
            foreach (var button in bar.Children.OfType<Button>())
            {
                button.MinHeight = 32;
                button.Margin = new Thickness(0, 0, 6, 4);
            }
            w.Body.Children.Add(header);
            var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var b in new[] { prev, next }) { if (b.Parent is Panel par) par.Children.Remove(b); b.Margin = new Thickness(6, 0, 0, 0); nav.Children.Add(b); }
            DockPanel.SetDock(nav, Dock.Right);
            foot.Children.Add(nav);
            if (pageText.Parent is Panel prior) prior.Children.Remove(pageText);
            pageText.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(pageText);
            DockPanel.SetDock(foot, Dock.Bottom);
            w.Body.Children.Add(foot);
            w.Body.Children.Add(scroll);
            scroll.ScrollToHome();
            Load();
        }
        w.AddSection(history, "History", () => Draw("History"));
        w.AddSection(bookmarks, "Bookmark", () => Draw("Bookmarks"));
        Draw(selected);
        w.ShowDialog();
    }
}
