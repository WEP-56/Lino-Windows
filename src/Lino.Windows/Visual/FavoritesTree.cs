using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Lino.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    private const string BookmarkDragFormat = "LinoBrowser.Bookmark.Private";
    private sealed record BookmarkDrag(MainWindow Source, Guid SpaceId, BookmarkNode Node, string Token);
    private enum FavoriteDropMode { Before, Into, After }

    private static BookmarkDrag? activeBookmarkDrag;
    private static readonly ConditionalWeakTable<FrameworkElement, object> favoriteDropWired = new();
    private readonly HashSet<Guid> favoritesSectionCollapsed = [];
    private readonly Dictionary<Guid, (int Hash, ImageSource Image)> bookmarkNodeIcons = new();
    private (Guid Space, Guid? Active, string Language)? renderedFavorites;
    private Dictionary<Guid, BookmarkNode> renderedBookmarkNodes = [];

    private void OnBookmarksChanged(Guid spaceId)
    {
        if (!ready || privateMode || Space.Id != spaceId) return;
        RenderFavorites();
        DrawShortcuts();
    }

    internal void NotifySpaceBookmarksChanged(Guid spaceId)
    {
        if (privateMode) return;
        profile.NotifyBookmarksChanged(spaceId);
    }

    private void RenderFavorites()
    {
        Favorites.Children.Clear();
        if (privateMode)
        {
            var note = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
            var title = Label(Space.Name, 16);
            title.FontWeight = FontWeights.SemiBold;
            note.Children.Add(title);
            var hint = Label(temporarySpaceWindow
                ? L("Closing this window discards the Space, its tabs and site data. Downloaded files remain.",
                    "关闭窗口后将丢弃此空间、标签页和站点数据。已下载的文件会保留。")
                : L("Your activity is not being saved", "你的浏览活动不会被保存"), 12, "Secondary");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            note.Children.Add(hint);
            Favorites.Children.Add(Rounded(note, "Hover", 12));
            return;
        }

        renderedFavorites = (Space.Id, Active?.Id, settings.Language);
        WireFavoritesContainerDrop(Favorites);
        var nodes = store.GetBookmarkTree(Space.Id);
        var nodesById = renderedBookmarkNodes = nodes.ToDictionary(n => n.Id);
        foreach (var id in bookmarkNodeIcons.Keys.Where(id => !nodesById.ContainsKey(id)).ToArray())
            bookmarkNodeIcons.Remove(id);
        var childrenByParent = new Dictionary<Guid, List<BookmarkNode>>();
        foreach (var node in nodes)
        {
            var parentKey = node.ParentId ?? Guid.Empty;
            if (!childrenByParent.TryGetValue(parentKey, out var bucket))
                childrenByParent[parentKey] = bucket = [];
            bucket.Add(node);
        }

        bool collapsed = favoritesSectionCollapsed.Contains(Space.Id);
        Favorites.Children.Add(FavoritesSectionHeader(collapsed, nodesById));

        if (!collapsed)
        {
            var rootNodes = childrenByParent.GetValueOrDefault(Guid.Empty);
            if (rootNodes is null || rootNodes.Count == 0)
            {
                Favorites.Children.Add(EmptyFavoritesDropRow(nodesById));
            }
            else
            {
                bool alignWithChevrons = rootNodes.Any(n => n.Kind == BookmarkNodeKind.Folder);
                RenderFavoriteSubtree(rootNodes, 0, alignWithChevrons, nodesById, childrenByParent);
            }
        }

        var divider = new Border
        {
            Height = 1,
            Margin = new Thickness(4, 6, 4, 2),
            IsHitTestVisible = false
        };
        divider.SetResourceReference(Border.BackgroundProperty, "LinoSeparator");
        Favorites.Children.Add(divider);
    }

    private FrameworkElement FavoritesSectionHeader(bool collapsed, Dictionary<Guid, BookmarkNode> nodesById)
    {
        var header = new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var toggleContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var chevron = Glyph(collapsed ? "ChevronRight" : "Down", 11, "LinoTextSecondary");
        chevron.Margin = new Thickness(0, 0, 5, 0);
        toggleContent.Children.Add(chevron);
        var title = Label(L("Favorites", "收藏"), 12, "LinoTextSecondary");
        title.FontWeight = FontWeights.SemiBold;
        toggleContent.Children.Add(title);

        var toggle = new Button
        {
            Content = toggleContent,
            Padding = new Thickness(6, 0, 6, 0),
            MinHeight = 0,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            ToolTip = collapsed ? L("Expand favorites", "展开收藏") : L("Collapse favorites", "折叠收藏")
        };
        toggle.SetResourceReference(StyleProperty, "ChromeButton");
        AutomationProperties.SetName(toggle, L("Favorites", "收藏"));
        toggle.Click += (_, _) =>
        {
            if (!favoritesSectionCollapsed.Add(Space.Id)) favoritesSectionCollapsed.Remove(Space.Id);
            RenderFavorites();
        };
        header.Children.Add(toggle);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var newFolderBtn = CompactHeaderIconButton("FolderAdd", L("New folder", "新建文件夹"), () => PromptCreateFolder(null));
        var addFavoriteBtn = CompactHeaderIconButton("Add", L("Add favorite", "添加收藏"), () => PromptAddFavorite(null));
        actions.Children.Add(newFolderBtn);
        actions.Children.Add(addFavoriteBtn);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);

        header.ContextMenu = FavoritesRootMenu();
        WireRootDropElement(header, nodesById, showWash: true);
        return header;
    }

    private Button CompactHeaderIconButton(string icon, string tip, Action run)
    {
        var button = new Button
        {
            Content = Glyph(icon, 14, "LinoTextSecondary"),
            ToolTip = tip,
            Width = 24,
            Height = 24,
            MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(1, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "ChromeButton");
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => run();
        return button;
    }

    private FrameworkElement EmptyFavoritesDropRow(Dictionary<Guid, BookmarkNode> nodesById)
    {
        var grid = new Grid { Height = 28, Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent };
        var wash = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };
        var stroke = new Rectangle
        {
            RadiusX = 4,
            RadiusY = 4,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        stroke.SetResourceReference(Shape.StrokeProperty, "LinoAccent");
        var hint = Label(L("Drag a tab here or click + to add", "拖入标签页或点击 + 添加收藏"), 12, "LinoTextSecondary");
        hint.Margin = new Thickness(10, 0, 8, 0);
        hint.IsHitTestVisible = false;
        grid.Children.Add(wash);
        grid.Children.Add(stroke);
        grid.Children.Add(hint);
        grid.ContextMenu = FavoritesRootMenu();

        WireRootDropElement(grid, nodesById, showWash: false, onHighlight: active =>
        {
            stroke.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (active) wash.SetResourceReference(Border.BackgroundProperty, "LinoStateHover");
            else wash.Background = Brushes.Transparent;
        });
        return grid;
    }

    private void RenderFavoriteSubtree(
        List<BookmarkNode> siblings,
        int depth,
        bool alignWithChevrons,
        Dictionary<Guid, BookmarkNode> nodesById,
        Dictionary<Guid, List<BookmarkNode>> childrenByParent)
    {
        foreach (var node in siblings)
        {
            Favorites.Children.Add(FavoriteRow(node, depth, alignWithChevrons, nodesById, childrenByParent));
            if (node.Kind == BookmarkNodeKind.Folder && node.Expanded)
            {
                var kids = childrenByParent.GetValueOrDefault(node.Id);
                if (kids is { Count: > 0 })
                    RenderFavoriteSubtree(kids, depth + 1, alignWithChevrons: true, nodesById, childrenByParent);
                else
                    Favorites.Children.Add(EmptyFolderRow(node, depth + 1, nodesById));
            }
        }
    }

    private FrameworkElement EmptyFolderRow(BookmarkNode folder, int depth, Dictionary<Guid, BookmarkNode> nodesById)
    {
        var grid = new Grid { Height = 24, Margin = new Thickness(0, 0.5, 0, 0.5), Background = Brushes.Transparent };
        var wash = new Border { CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, IsHitTestVisible = false };
        var text = Label(L("(Empty)", "(空文件夹)"), 12, "LinoTextSecondary");
        text.Margin = new Thickness(6 + Math.Min(depth, 8) * 14 + 18, 0, 8, 0);
        text.Opacity = 0.75;
        text.IsHitTestVisible = false;
        grid.Children.Add(wash);
        grid.Children.Add(text);
        grid.ContextMenu = FolderNodeMenu(folder, []);
        grid.AllowDrop = true;
        void Dragging(object sender, DragEventArgs e)
        {
            var effect = FavoriteDropEffect(e.Data, folder, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            e.Effects = effect;
            e.Handled = true;
            if (effect != DragDropEffects.None) wash.SetResourceReference(Border.BackgroundProperty, "LinoStateHover");
            else wash.Background = Brushes.Transparent;
        }
        grid.DragEnter += Dragging;
        grid.DragOver += Dragging;
        grid.DragLeave += (_, _) => wash.Background = Brushes.Transparent;
        grid.Drop += (_, e) =>
        {
            wash.Background = Brushes.Transparent;
            e.Handled = true;
            e.Effects = FavoriteDropEffect(e.Data, folder, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            if (e.Effects == DragDropEffects.None) return;
            ApplyFavoriteDrop(e.Data, folder, FavoriteDropMode.Into, nodesById);
        };
        return grid;
    }

    private FrameworkElement FavoriteRow(
        BookmarkNode node,
        int depth,
        bool alignWithChevrons,
        Dictionary<Guid, BookmarkNode> nodesById,
        Dictionary<Guid, List<BookmarkNode>> childrenByParent)
    {
        bool isFolder = node.Kind == BookmarkNodeKind.Folder;
        var rowGrid = new Grid { Height = 28, Margin = new Thickness(0, 0.5, 0, 0.5), Background = Brushes.Transparent };

        var content = new Grid();
        int col = 0;
        if (isFolder || depth > 0 || alignWithChevrons)
        {
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            if (isFolder)
            {
                var arrow = Glyph(node.Expanded ? "Down" : "ChevronRight", 10, "LinoTextSecondary");
                arrow.HorizontalAlignment = HorizontalAlignment.Center;
                arrow.VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(arrow);
            }
            col++;
        }

        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement icon = isFolder
            ? Glyph(node.Expanded ? "FolderOpen" : "Folder", 15, "LinoTextSecondary")
            : BookmarkSiteIcon(node, 15);
        icon.Margin = new Thickness(isFolder || depth > 0 || alignWithChevrons ? 4 : 0, 0, 7, 0);
        Grid.SetColumn(icon, col);
        content.Children.Add(icon);
        col++;

        content.ColumnDefinitions.Add(new ColumnDefinition());
        var title = Label(node.Title, 13, "LinoTextPrimary");
        Grid.SetColumn(title, col);
        content.Children.Add(title);

        double leftPad = 6 + Math.Min(depth, 8) * 14;
        var item = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            MinHeight = 0,
            Padding = new Thickness(leftPad, 0, 26, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = isFolder ? node.Title : node.Title + "\n" + node.Url
        };
        item.SetResourceReference(StyleProperty, "ChromeButton");
        AutomationProperties.SetName(item, isFolder
            ? (node.Expanded ? L("Folder, expanded: ", "文件夹，已展开：") : L("Folder, collapsed: ", "文件夹，已折叠：")) + node.Title
            : node.Title);

        var directChildren = isFolder ? (childrenByParent.GetValueOrDefault(node.Id) ?? []) : [];
        var contextMenu = isFolder ? FolderNodeMenu(node, directChildren) : UrlNodeMenu(node);
        item.ContextMenu = contextMenu;

        if (isFolder)
        {
            item.Click += (_, _) =>
            {
                if (!CanWriteWindowSpace(Space.Id)) return;
                store.SetBookmarkFolderExpanded(Space.Id, node.Id, !node.Expanded);
                NotifySpaceBookmarksChanged(Space.Id);
            };
        }
        else
        {
            item.Click += (_, _) =>
            {
                if (node.Url is { } url) OpenUrl(url);
            };
            item.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle && node.Url is { } url)
                {
                    e.Handled = true;
                    OpenUrlInBackground(url, node.Title);
                }
            };
        }

        BindBookmarkDrag(item, node);
        rowGrid.Children.Add(item);

        // Hover-revealed overflow button (mirrors TabRow's declarative close-button pattern).
        var more = new Button
        {
            Content = Glyph("More", 12, "LinoTextSecondary"),
            ToolTip = L("More actions", "更多操作"),
            Width = 22,
            Height = 22,
            MinHeight = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0)
        };
        AutomationProperties.SetName(more, L("More actions for ", "更多操作：") + node.Title);
        var moreStyle = new Style(typeof(Button), (Style)FindResource("ChromeButton"));
        moreStyle.Setters.Add(new Setter(OpacityProperty, 0d));
        moreStyle.Setters.Add(new Setter(IsHitTestVisibleProperty, false));
        foreach (string triggerProp in new[] { nameof(IsMouseOver), nameof(IsKeyboardFocusWithin) })
        {
            var reveal = new DataTrigger { Binding = new Binding(triggerProp) { Source = rowGrid }, Value = true };
            reveal.Setters.Add(new Setter(OpacityProperty, 1d));
            reveal.Setters.Add(new Setter(IsHitTestVisibleProperty, true));
            moreStyle.Triggers.Add(reveal);
        }
        more.Style = moreStyle;
        more.Click += (_, e) =>
        {
            e.Handled = true;
            var flyout = isFolder ? FolderNodeMenu(node, directChildren) : UrlNodeMenu(node);
            flyout.PlacementTarget = more;
            flyout.Placement = PlacementMode.Custom;
            flyout.CustomPopupPlacementCallback = LinoPopupChrome.Trail;
            flyout.IsOpen = true;
        };
        rowGrid.Children.Add(more);

        WireFavoriteRowDrop(rowGrid, node, nodesById);
        return rowGrid;
    }

    private FrameworkElement BookmarkSiteIcon(BookmarkNode node, double size)
    {
        if (TryGetBookmarkImage(node) is { } image)
        {
            var img = new Image
            {
                Source = image,
                Width = size,
                Height = size,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }
        return Glyph("Globe", size, "LinoTextSecondary");
    }

    private ImageSource? TryGetBookmarkImage(BookmarkNode node)
    {
        if (node.FaviconPng is { Length: > 0 } bytes)
        {
            var digest = new HashCode();
            digest.AddBytes(bytes);
            int hash = digest.ToHashCode();
            if (bookmarkNodeIcons.TryGetValue(node.Id, out var cached) && cached.Hash == hash)
                return cached.Image;
            if (DecodeIcon(bytes) is { } decoded)
            {
                bookmarkNodeIcons[node.Id] = (hash, decoded);
                return decoded;
            }
        }
        return null;
    }

    private static ImageSource? DecodeIcon(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png, false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 32;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private ContextMenu FavoritesRootMenu()
    {
        var menu = new ContextMenu();
        if (Active is { } tab)
        {
            var (url, _) = LocalDetails(tab);
            if (IsWebUrl(url))
                AddMenu(menu, L("Add current page", "收藏当前页"), () => AddTabToFavorites(tab, null));
        }
        AddMenu(menu, L("Add favorite…", "添加收藏…"), () => PromptAddFavorite(null));
        AddMenu(menu, L("New folder…", "新建文件夹…"), () => PromptCreateFolder(null));
        menu.Items.Add(new Separator());
        AddMenu(menu, L("Manage bookmarks…", "管理书签…"), () => OpenLibrary("Bookmarks"));
        return menu;
    }

    private ContextMenu FolderNodeMenu(BookmarkNode folder, List<BookmarkNode> directChildren)
    {
        var menu = new ContextMenu();
        var directUrls = directChildren.Where(c => c.Kind == BookmarkNodeKind.Url && c.Url is not null).ToList();
        if (directUrls.Count > 0)
        {
            AddMenu(menu, L($"Open all ({directUrls.Count}) in new tabs", $"在新标签页中打开全部 ({directUrls.Count})"), () =>
            {
                for (int i = 0; i < directUrls.Count; i++)
                {
                    var child = directUrls[i];
                    if (child.Url is not { } url) continue;
                    if (i == 0) OpenUrl(url);
                    else OpenUrlInBackground(url, child.Title);
                }
            });
            menu.Items.Add(new Separator());
        }
        if (Active is { } tab)
        {
            var (url, _) = LocalDetails(tab);
            if (IsWebUrl(url))
                AddMenu(menu, L("Add current page here", "将当前页添加到此文件夹"), () => AddTabToFavorites(tab, folder.Id));
        }
        AddMenu(menu, L("Add favorite here…", "添加收藏到此文件夹…"), () => PromptAddFavorite(folder.Id));
        AddMenu(menu, L("New subfolder…", "新建子文件夹…"), () => PromptCreateFolder(folder.Id));
        menu.Items.Add(new Separator());
        AddMenu(menu, L("Rename…", "重命名…"), () => PromptRenameFolder(folder));
        AddMenu(menu, L("Delete folder", "删除文件夹"), () => DeleteBookmarkNodeWithConfirm(folder, directChildren.Count > 0));
        return menu;
    }

    private ContextMenu UrlNodeMenu(BookmarkNode bookmark)
    {
        var menu = new ContextMenu();
        AddMenu(menu, L("Open in new tab", "在新标签页中打开"), () => { if (bookmark.Url is { } url) OpenUrl(url); });
        AddMenu(menu, L("Open in background tab", "在后台标签页中打开"), () => { if (bookmark.Url is { } url) OpenUrlInBackground(url, bookmark.Title); });
        AddMenu(menu, L("Copy URL", "复制网址"), () =>
        {
            if (bookmark.Url is not { } url) return;
            try { Clipboard.SetText(url); } catch (ExternalException) { }
        });
        menu.Items.Add(new Separator());
        AddMenu(menu, L("Rename / Edit…", "重命名 / 编辑…"), () => PromptEditBookmark(bookmark));
        AddMenu(menu, L("New folder…", "新建文件夹…"), () => PromptCreateFolder(bookmark.ParentId));
        AddMenu(menu, L("Delete", "删除"), () => DeleteBookmarkNodeWithConfirm(bookmark, hasChildren: false));
        return menu;
    }

    internal void AddTabToFavorites(TabState tab, Guid? parentId = null)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        var (url, title) = LocalDetails(tab);
        if (!IsWebUrl(url)) return;
        var png = TryGetTabIconBytes(tab.Id);
        store.AddBookmarkNode(Space.Id, url, title, parentId, png);
        if (parentId is { } folderId) store.SetBookmarkFolderExpanded(Space.Id, folderId, true);
        NotifySpaceBookmarksChanged(Space.Id);
    }

    private void PromptCreateFolder(Guid? parentId)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        var result = EditFields(
            parentId is null ? L("New folder", "新建文件夹") : L("New subfolder", "新建子文件夹"),
            (L("Folder name", "文件夹名称"), L("New folder", "新建文件夹")));
        if (result is null || HasManagedPersistentLatch) return;
        var name = result[0].Trim();
        if (name.Length == 0)
        {
            LinoContentDialog.Notice(this, L("Folder name required", "请输入文件夹名称"), L("Enter a name for the folder.", "请输入有效的文件夹名称。"));
            return;
        }
        try
        {
            store.CreateBookmarkFolder(Space.Id, name, parentId);
            if (parentId is { } pid) store.SetBookmarkFolderExpanded(Space.Id, pid, true);
            favoritesSectionCollapsed.Remove(Space.Id);
            NotifySpaceBookmarksChanged(Space.Id);
        }
        catch (ArgumentException ex)
        {
            LinoContentDialog.Notice(this, L("Could not create folder", "无法创建文件夹"), ex.Message);
        }
    }

    private void PromptAddFavorite(Guid? parentId)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        string defaultTitle = "", defaultUrl = "";
        byte[]? activePng = null;
        if (Active is { } tab)
        {
            var (url, title) = LocalDetails(tab);
            if (IsWebUrl(url))
            {
                defaultTitle = title;
                defaultUrl = url;
                activePng = TryGetTabIconBytes(tab.Id);
            }
        }
        var result = EditFields(L("Add favorite", "添加收藏"),
            (L("Name", "名称"), defaultTitle),
            (L("Website address", "网址"), defaultUrl));
        if (result is null || HasManagedPersistentLatch) return;
        var rawUrl = result[1].Trim();
        var resolved = ResolveBookmarkHttpUrl(rawUrl);
        if (resolved is null)
        {
            LinoContentDialog.Notice(this, L("Invalid website address", "网址无效"), L("Enter an HTTP or HTTPS address.", "请输入 HTTP 或 HTTPS 网址。"));
            return;
        }
        var titleText = string.IsNullOrWhiteSpace(result[0]) ? resolved.Host : result[0].Trim();
        var png = string.Equals(resolved.AbsoluteUri, defaultUrl, StringComparison.Ordinal) ? activePng : null;
        try
        {
            store.AddBookmarkNode(Space.Id, resolved.AbsoluteUri, titleText, parentId, png);
            if (parentId is { } pid) store.SetBookmarkFolderExpanded(Space.Id, pid, true);
            favoritesSectionCollapsed.Remove(Space.Id);
            NotifySpaceBookmarksChanged(Space.Id);
        }
        catch (ArgumentException ex)
        {
            LinoContentDialog.Notice(this, L("Could not add favorite", "无法添加收藏"), ex.Message);
        }
    }

    private void PromptRenameFolder(BookmarkNode folder)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        var result = EditFields(L("Rename folder", "重命名文件夹"), (L("Folder name", "文件夹名称"), folder.Title));
        if (result is null || HasManagedPersistentLatch) return;
        var name = result[0].Trim();
        if (name.Length == 0)
        {
            LinoContentDialog.Notice(this, L("Folder name required", "请输入文件夹名称"), L("Enter a name for the folder.", "请输入有效的文件夹名称。"));
            return;
        }
        store.RenameBookmarkNode(Space.Id, folder.Id, name);
        NotifySpaceBookmarksChanged(Space.Id);
    }

    private void PromptEditBookmark(BookmarkNode bookmark)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        var result = EditFields(L("Edit favorite", "编辑收藏"),
            (L("Name", "名称"), bookmark.Title),
            (L("Website address", "网址"), bookmark.Url ?? ""));
        if (result is null || HasManagedPersistentLatch) return;
        var resolved = ResolveBookmarkHttpUrl(result[1].Trim());
        if (resolved is null)
        {
            LinoContentDialog.Notice(this, L("Invalid website address", "网址无效"), L("Enter an HTTP or HTTPS address.", "请输入 HTTP 或 HTTPS 网址。"));
            return;
        }
        var titleText = string.IsNullOrWhiteSpace(result[0]) ? resolved.Host : result[0].Trim();
        store.RenameBookmarkNode(Space.Id, bookmark.Id, titleText, resolved.AbsoluteUri);
        NotifySpaceBookmarksChanged(Space.Id);
    }

    private void DeleteBookmarkNodeWithConfirm(BookmarkNode node, bool hasChildren)
    {
        if (privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id)) return;
        if (node.Kind == BookmarkNodeKind.Folder && hasChildren)
        {
            if (MessageBox.Show(this,
                L($"Delete folder “{node.Title}” and all favorites inside it?", $"删除文件夹“{node.Title}”及其中的所有收藏项？"),
                L("Delete folder", "删除文件夹"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        bookmarkNodeIcons.Remove(node.Id);
        store.RemoveBookmarkNode(Space.Id, node.Id);
        NotifySpaceBookmarksChanged(Space.Id);
    }

    internal static Uri? ResolveBookmarkHttpUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var candidate = raw.Contains("://", StringComparison.Ordinal) ? raw : "https://" + raw;
        return AddressBar.WebUrl(candidate);
    }

    private void OpenUrlInBackground(string url, string? fallbackTitle = null)
    {
        if (!CanWriteWindowSpace(Space.Id)) return;
        if (managedTemporaryWindow && !ready) return;
        if (AddressBar.Resolve(url, settings, Space) is not { } uri) return;
        var title = string.IsNullOrWhiteSpace(fallbackTitle) ? HostTitle(uri.AbsoluteUri) : fallbackTitle.Trim();
        var t = new TabState { Id = Guid.NewGuid(), Url = uri.AbsoluteUri, Title = title, Kind = TabKind.Normal };
        Space.Tabs.Insert(0, t);
        profile.Windows.OwnNewTab(cursor, Space.Id, t.Id);
        // Do not select or start a WebView until the user opens this tab.
        ProfileChanged();
    }

    // ---- Drag & Drop for Favorites Tree ----

    private bool CanDragBookmark() => ready && !privateMode && !videoFullscreen && !HasManagedPersistentLatch && CanWriteWindowSpace(Space.Id);

    private void BindBookmarkDrag(Button item, BookmarkNode node)
    {
        Point? start = null;
        item.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(item);
        item.PreviewMouseLeftButtonUp += (_, _) => start = null;
        item.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) { start = null; return; }
            if (start is not { } origin || activeBookmarkDrag != null || activeTabDrag != null || !CanDragBookmark()) return;
            var here = e.GetPosition(item);
            if (Math.Abs(here.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(here.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            e.Handled = true;
            var drag = new BookmarkDrag(this, Space.Id, node, Guid.NewGuid().ToString("N"));
            activeBookmarkDrag = drag;
            try
            {
                DragDrop.DoDragDrop(item, new DataObject(BookmarkDragFormat, drag.Token), DragDropEffects.Move);
            }
            catch (ExternalException) { }
            finally
            {
                activeBookmarkDrag = null;
            }
        };
    }

    private static bool TryBookmarkDrag(IDataObject data, out BookmarkDrag? drag)
    {
        drag = null;
        if (!data.GetDataPresent(BookmarkDragFormat, false)) return false;
        if (data.GetData(BookmarkDragFormat, false) is string token && activeBookmarkDrag?.Token == token)
            drag = activeBookmarkDrag;
        return true;
    }

    private static bool IsDescendantOrSelf(Dictionary<Guid, BookmarkNode> nodesById, Guid? candidateParentId, Guid ancestorId)
    {
        Guid? cur = candidateParentId;
        int guard = 0;
        while (cur is { } id && guard++ < 512)
        {
            if (id == ancestorId) return true;
            cur = nodesById.TryGetValue(id, out var node) ? node.ParentId : null;
        }
        return false;
    }

    private DragDropEffects FavoriteDropEffect(
        IDataObject data,
        BookmarkNode? target,
        FavoriteDropMode mode,
        DragDropEffects allowed,
        Dictionary<Guid, BookmarkNode> nodesById)
    {
        if (!ready || privateMode || HasManagedPersistentLatch || !CanWriteWindowSpace(Space.Id))
            return DragDropEffects.None;
        try
        {
            if (TryBookmarkDrag(data, out var bDrag))
            {
                if (bDrag is null || !ReferenceEquals(bDrag.Source.profile, profile) || bDrag.SpaceId != Space.Id || !allowed.HasFlag(DragDropEffects.Move))
                    return DragDropEffects.None;
                if (target is not null && bDrag.Node.Id == target.Id)
                    return DragDropEffects.None;
                Guid? destParent = target is null
                    ? null
                    : mode == FavoriteDropMode.Into ? target.Id : target.ParentId;
                if (target is not null && mode == FavoriteDropMode.Into && target.Kind != BookmarkNodeKind.Folder)
                    return DragDropEffects.None;
                if (IsDescendantOrSelf(nodesById, destParent, bDrag.Node.Id))
                    return DragDropEffects.None;
                return DragDropEffects.Move;
            }

            if (TryTabDrag(data, out var tDrag))
            {
                if (tDrag is null || tDrag.Space != Space.Id || !ReferenceEquals(tDrag.Source.profile, profile)
                    || tDrag.Source.HasManagedPersistentLatch || !tDrag.Source.CanDragTab(tDrag.Tab))
                    return DragDropEffects.None;
                var (url, _) = tDrag.Source.LocalDetails(tDrag.Tab);
                if (!IsWebUrl(url)) return DragDropEffects.None;
                if (allowed.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
                if (allowed.HasFlag(DragDropEffects.Move)) return DragDropEffects.Move;
                return DragDropEffects.None;
            }

            return DroppedHttpAddress(data) != null ? LinkEffect(allowed) : DragDropEffects.None;
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or ArgumentException)
        {
            return DragDropEffects.None;
        }
    }

    private void ApplyFavoriteDrop(IDataObject data, BookmarkNode? target, FavoriteDropMode mode, Dictionary<Guid, BookmarkNode> nodesById)
    {
        try
        {
            if (TryBookmarkDrag(data, out var bDrag))
            {
                if (bDrag is null) return;
                bool moved;
                if (target is null)
                {
                    moved = store.MoveBookmarkNode(Space.Id, bDrag.Node.Id, null, int.MaxValue);
                }
                else if (mode == FavoriteDropMode.Into)
                {
                    moved = store.MoveBookmarkNode(Space.Id, bDrag.Node.Id, target.Id, int.MaxValue);
                    if (moved) store.SetBookmarkFolderExpanded(Space.Id, target.Id, true);
                }
                else
                {
                    moved = store.MoveBookmarkNodeRelative(Space.Id, bDrag.Node.Id, target.ParentId, target.Id, insertAfter: mode == FavoriteDropMode.After);
                }
                if (moved) NotifySpaceBookmarksChanged(Space.Id);
                return;
            }

            string? url = null;
            string? title = null;
            byte[]? png = null;
            if (TryTabDrag(data, out var tDrag) && tDrag is not null)
            {
                var details = tDrag.Source.LocalDetails(tDrag.Tab);
                url = details.Url;
                title = details.Title;
                png = tDrag.Source.TryGetTabIconBytes(tDrag.Tab.Id);
            }
            else if (DroppedHttpAddress(data) is { } externalUrl)
            {
                url = externalUrl;
                title = HostTitle(externalUrl);
            }

            if (url is null || !IsWebUrl(url)) return;

            Guid? destParent;
            int? insertIndex;
            if (target is null)
            {
                destParent = null;
                insertIndex = null;
            }
            else if (mode == FavoriteDropMode.Into && target.Kind == BookmarkNodeKind.Folder)
            {
                destParent = target.Id;
                insertIndex = null;
            }
            else
            {
                destParent = target.ParentId;
                var siblings = nodesById.Values
                    .Where(n => n.ParentId == destParent)
                    .OrderBy(n => n.Position).ThenBy(n => n.UpdatedAt).ThenBy(n => n.Id)
                    .ToList();
                int idx = siblings.FindIndex(n => n.Id == target.Id);
                insertIndex = idx < 0 ? null : mode == FavoriteDropMode.After ? idx + 1 : idx;
            }

            store.AddBookmarkNode(Space.Id, url, title ?? HostTitle(url), destParent, png, insertIndex);
            if (destParent is { } folderId) store.SetBookmarkFolderExpanded(Space.Id, folderId, true);
            favoritesSectionCollapsed.Remove(Space.Id);
            NotifySpaceBookmarksChanged(Space.Id);
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or ArgumentException) { }
    }

    private void WireFavoriteRowDrop(Grid rowGrid, BookmarkNode node, Dictionary<Guid, BookmarkNode> nodesById)
    {
        bool isFolder = node.Kind == BookmarkNodeKind.Folder;
        var topLine = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4, -1, 4, 0),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        topLine.SetResourceReference(Border.BackgroundProperty, "LinoAccent");

        var bottomLine = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(4, 0, 4, -1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        bottomLine.SetResourceReference(Border.BackgroundProperty, "LinoAccent");

        var intoWash = new Border
        {
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        intoWash.SetResourceReference(Border.BackgroundProperty, "LinoStateHover");

        var intoBox = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        intoBox.SetResourceReference(Border.BorderBrushProperty, "LinoAccent");

        rowGrid.Children.Insert(0, intoWash);
        rowGrid.Children.Add(intoBox);
        rowGrid.Children.Add(topLine);
        rowGrid.Children.Add(bottomLine);
        rowGrid.AllowDrop = true;

        void ClearIndicators()
        {
            topLine.Visibility = Visibility.Collapsed;
            bottomLine.Visibility = Visibility.Collapsed;
            intoWash.Visibility = Visibility.Collapsed;
            intoBox.Visibility = Visibility.Collapsed;
        }

        FavoriteDropMode ComputeMode(DragEventArgs e)
        {
            double h = Math.Max(rowGrid.ActualHeight, 1);
            double y = e.GetPosition(rowGrid).Y;
            if (isFolder)
            {
                if (y < h * 0.25) return FavoriteDropMode.Before;
                if (y > h * 0.75) return FavoriteDropMode.After;
                return FavoriteDropMode.Into;
            }
            return y < h * 0.5 ? FavoriteDropMode.Before : FavoriteDropMode.After;
        }

        void Dragging(object sender, DragEventArgs e)
        {
            var mode = ComputeMode(e);
            var effect = FavoriteDropEffect(e.Data, node, mode, e.AllowedEffects, nodesById);
            e.Effects = effect;
            e.Handled = true;
            ClearIndicators();
            if (effect == DragDropEffects.None) return;
            switch (mode)
            {
                case FavoriteDropMode.Before: topLine.Visibility = Visibility.Visible; break;
                case FavoriteDropMode.After: bottomLine.Visibility = Visibility.Visible; break;
                case FavoriteDropMode.Into:
                    intoWash.Visibility = Visibility.Visible;
                    intoBox.Visibility = Visibility.Visible;
                    break;
            }
        }

        rowGrid.DragEnter += Dragging;
        rowGrid.DragOver += Dragging;
        rowGrid.DragLeave += (_, _) => ClearIndicators();
        rowGrid.Drop += (_, e) =>
        {
            var mode = ComputeMode(e);
            ClearIndicators();
            e.Handled = true;
            e.Effects = FavoriteDropEffect(e.Data, node, mode, e.AllowedEffects, nodesById);
            if (e.Effects == DragDropEffects.None) return;
            ApplyFavoriteDrop(e.Data, node, mode, nodesById);
        };
    }

    private void WireRootDropElement(FrameworkElement element, Dictionary<Guid, BookmarkNode> nodesById, bool showWash, Action<bool>? onHighlight = null)
    {
        element.AllowDrop = true;
        void Highlight(bool active)
        {
            if (onHighlight is not null) { onHighlight(active); return; }
            if (showWash && element is Panel p)
            {
                if (active) p.SetResourceReference(Panel.BackgroundProperty, "LinoStateHover");
                else p.Background = Brushes.Transparent;
            }
        }
        void Dragging(object sender, DragEventArgs e)
        {
            var effect = FavoriteDropEffect(e.Data, null, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            e.Effects = effect;
            e.Handled = true;
            Highlight(effect != DragDropEffects.None);
        }
        element.DragEnter += Dragging;
        element.DragOver += Dragging;
        element.DragLeave += (_, _) => Highlight(false);
        element.Drop += (_, e) =>
        {
            Highlight(false);
            e.Handled = true;
            e.Effects = FavoriteDropEffect(e.Data, null, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            if (e.Effects == DragDropEffects.None) return;
            ApplyFavoriteDrop(e.Data, null, FavoriteDropMode.Into, nodesById);
        };
    }

    private void WireFavoritesContainerDrop(Panel container)
    {
        if (favoriteDropWired.TryGetValue(container, out _)) return;
        favoriteDropWired.Add(container, new object());
        container.AllowDrop = true;
        if (container.Background is null) container.Background = Brushes.Transparent;
        void Dragging(object sender, DragEventArgs e)
        {
            var nodesById = renderedBookmarkNodes;
            e.Effects = FavoriteDropEffect(e.Data, null, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            e.Handled = true;
        }
        container.DragEnter += Dragging;
        container.DragOver += Dragging;
        container.Drop += (_, e) =>
        {
            var nodesById = renderedBookmarkNodes;
            e.Handled = true;
            e.Effects = FavoriteDropEffect(e.Data, null, FavoriteDropMode.Into, e.AllowedEffects, nodesById);
            if (e.Effects == DragDropEffects.None) return;
            ApplyFavoriteDrop(e.Data, null, FavoriteDropMode.Into, nodesById);
        };
    }
}
