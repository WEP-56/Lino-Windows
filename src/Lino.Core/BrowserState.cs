namespace Lino.Core;

public enum TabKind { Normal, Pinned, Favorite }

public sealed class TabState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public TabKind Kind { get; set; }
    // Pinned and favorite tabs may navigate away from their original address.
    public string? SavedUrl { get; set; }
}

public sealed class SpaceState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Default";
    public string Icon { get; set; } = "•";
    public string Color { get; set; } = "#5679CB";
    public Guid? SelectedTabId { get; set; }
    public List<TabState> Tabs { get; set; } = [];
    public Dictionary<string, string> Preferences { get; set; } = [];

    internal SpaceState WithTabs(IEnumerable<TabState> added)
    {
        var copy = (SpaceState)MemberwiseClone();
        copy.Tabs = [..Tabs, ..added];
        return copy;
    }
}

public sealed class BrowserSession
{
    internal long Revision { get; set; }
    public Guid SelectedSpaceId { get; set; }
    public List<SpaceState> Spaces { get; set; } = [];
}

public sealed class HomeShortcut
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed record CustomSearchEngine(string Name, string Template, string[]? Aliases = null, bool IsAI = false);

public sealed class BrowserSettings
{
    internal long Revision { get; set; }
    public string SearchEngine { get; set; } = "Google";
    public string AIEngine { get; set; } = "ChatGPT";
    public List<CustomSearchEngine> CustomSearchEngines { get; set; } = [];
    public List<HomeShortcut> HomeShortcuts { get; set; } = [];
    public bool HomeShortcutsInitialized { get; set; }
    public string HomeTheme { get; set; } = "System";
    public bool OnboardingComplete { get; set; }
    public bool SidebarRight { get; set; }
    public string Language { get; set; } = "System";
    public string SettingsSection { get; set; } = "general";
    public Dictionary<string, string> ShortcutOverrides { get; set; } = [];
    // A stable package ID list also defines the toolbar order. Keep the old preview action pinned.
    public List<string> ExtensionPinnedPackages { get; set; } = ["immersive-translate"];
    public Dictionary<string,string> ExtensionShortcutOverrides { get; set; } = [];
    public List<Privacy.SavedProxyProfile> SavedProxies { get; set; } = [];
    public List<Privacy.SavedHttpProxyChain> SavedHttpChains { get; set; } = [];
    public bool AgentEnabled { get; set; }
    // null follows the selected normal Space. An unavailable explicit ID is never a fallback.
    public Guid? AgentWorkspaceId { get; set; }
    public bool AgentTabFocusEnabled { get; set; }
    public bool AgentFindEnabled { get; set; }
    public bool AgentTabCloseEnabled { get; set; }
    public bool AgentBlankTabEnabled { get; set; }
    public bool AgentAddressDraftEnabled { get; set; }
    public bool AgentPageActionsEnabled { get; set; }
    // Retain the serialized preference name for existing settings files.
    public bool AutoPictureInPicture { get; set; } = true;
    public bool RestoreSession { get; set; } = true;
    public string Theme { get; set; } = "System";
    // Legacy serialized preference only. The unverified menu experiment was retired; never read by the UI.
    public bool ExperimentalMenuAcrylic { get; set; }
    public bool ShowSidebar { get; set; } = true;
    public bool ShowToolbar { get; set; } = true;
    public bool ShowFullAddress { get; set; } = true;
    public double SidebarWidth { get; set; } = 260;
    // 0 = off; otherwise the selected number of idle background minutes.
    public int BackgroundTabSleepMinutes { get; set; }
    public bool TabHoverPreviewEnabled { get; set; } = true;
}

public enum BookmarkNodeKind { Url = 0, Folder = 1 }

public sealed record BookmarkNode(
    Guid Id,
    Guid SpaceId,
    Guid? ParentId,
    BookmarkNodeKind Kind,
    string Title,
    string? Url,
    int Position,
    bool Expanded,
    DateTimeOffset UpdatedAt,
    byte[]? FaviconPng = null);

public sealed record BookmarkEntry(string Url, string Title, DateTimeOffset AddedAt, Guid Id);
public sealed record HistoryEntry(string Url, string Title, int VisitCount, DateTimeOffset LastVisited);
public sealed record DownloadEntry(Guid Id, Guid SpaceId, string Path, string Url, string State, long BytesReceived, long? TotalBytes, DateTimeOffset UpdatedAt);
