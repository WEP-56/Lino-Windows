using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lino.Core;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    private static async Task RunFavoritesTreeAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lino-favorites-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "browser.db");
        IDisposable? profile = null;
        MainWindow? window = null;
        try
        {
            using (var seed = new BrowserStore(dbPath))
            {
                var settings = seed.LoadSettings();
                settings.OnboardingComplete = true;
                settings.Theme = "Light";
                settings.ShowSidebar = true;
                seed.SaveSettings(settings);

                var session = seed.LoadSession();
                var spaceA = session.Spaces[0];
                spaceA.Name = "Space A";
                spaceA.Tabs.Add(new TabState
                {
                    Id = Guid.NewGuid(),
                    Title = "Pinned Site",
                    Url = "https://pinned.invalid/",
                    SavedUrl = "https://pinned.invalid/",
                    Kind = TabKind.Pinned
                });
                var spaceB = new SpaceState { Name = "Space B" };
                session.Spaces.Add(spaceB);
                seed.SaveSession(session);

                var work = seed.CreateBookmarkFolder(spaceA.Id, "Work");
                var docs = seed.CreateBookmarkFolder(spaceA.Id, "Docs", work.Id);
                seed.AddBookmarkNode(spaceA.Id, "https://docs.invalid/guide", "Guide", docs.Id);
                seed.AddBookmarkNode(spaceA.Id, "https://root.invalid/", "Root Link");
                seed.AddBookmarkNode(spaceB.Id, "https://space-b.invalid/", "Space B Bookmark");
            }

            var profileType = typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile", throwOnError: true)!;
            var profileObj = Activator.CreateInstance(
                profileType,
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                [dbPath, null],
                null)!;
            profile = (IDisposable)profileObj;

            var store = (BrowserStore)profileType.GetProperty("Store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(profileObj)!;
            var sessionLive = (BrowserSession)profileType.GetProperty("Session", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(profileObj)!;
            var spaceAId = sessionLive.Spaces[0].Id;
            var spaceBId = sessionLive.Spaces[1].Id;

            window = (MainWindow)typeof(MainWindow).GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                [profileType],
                null)!.Invoke([profileObj]);
            typeof(Lino.Windows.Engine.TabSurface).GetMethod("ConfigureProfileRoot", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window.FindName("Surface"), [Path.Combine(dir, "WebView")]);
            window.Width = 960;
            window.Height = 680;
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var favoritesPanel = (StackPanel)window.FindName("Favorites")!;
            var pinnedPanel = (StackPanel)window.FindName("Pinned")!;
            var tabListPanel = (StackPanel)window.FindName("TabList")!;
            var surface = (FrameworkElement)window.FindName("Surface")!;

            static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is T match) yield return match;
                    foreach (var nested in Descendants<T>(child)) yield return nested;
                }
            }

            static void InvokeButton(Button button)
            {
                var peer = new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            }

            // 1. Visual check: no UniformGrid tiles, no resting card background, compact 28px rows.
            Check(!Descendants<UniformGrid>(favoritesPanel).Any(),
                "favorites sidebar removes the old UniformGrid favicon tiles");

            var favoriteButtons = Descendants<Button>(favoritesPanel).ToList();
            var workBtn = favoriteButtons.Single(b => b.ToolTip is "Work");
            var docsBtn = favoriteButtons.Single(b => b.ToolTip is "Docs");
            var guideBtn = favoriteButtons.Single(b => AutomationProperties.GetName(b) == "Guide");
            var rootLinkBtn = favoriteButtons.Single(b => AutomationProperties.GetName(b) == "Root Link");

            Check(workBtn.Background == Brushes.Transparent && guideBtn.Background == Brushes.Transparent && rootLinkBtn.Background == Brushes.Transparent,
                "favorites tree items have no resting card background");
            Check(workBtn.ActualHeight <= 30 && guideBtn.ActualHeight <= 30,
                "favorites tree uses compact Explorer-style rows");

            // 2. Lifecycle separation before clicking: zero Favorite tabs, zero normal tabs, zero WebView shown.
            Check(sessionLive.Spaces[0].Tabs.All(t => t.Kind != TabKind.Favorite) &&
                  sessionLive.Spaces[0].Tabs.Count(t => t.Kind == TabKind.Pinned) == 1 &&
                  sessionLive.Spaces[0].Tabs.Count(t => t.Kind == TabKind.Normal) == 0 &&
                  surface.Visibility == Visibility.Collapsed &&
                  !(bool)profileType.GetMethod("HasRequestedSpaceEnvironment", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(profileObj, [spaceAId])!,
                "unopened favorites create no tabs and no WebView while pinned tabs stay intact");
            Check(Descendants<Button>(pinnedPanel).Any(b => AutomationProperties.GetName(b) == "Pinned Site"),
                "pinned tab renders normally below favorites");

            // 3. Collapse and re-expand folder.
            InvokeButton(workBtn);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(!store.GetBookmarkTree(spaceAId).Single(n => n.Title == "Work").Expanded &&
                  !Descendants<Button>(favoritesPanel).Any(b => AutomationProperties.GetName(b) == "Guide"),
                "clicking a folder collapses it, hides descendants, and persists state");

            workBtn = Descendants<Button>(favoritesPanel).Single(b => b.ToolTip is "Work");
            InvokeButton(workBtn);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            guideBtn = Descendants<Button>(favoritesPanel).Single(b => AutomationProperties.GetName(b) == "Guide");
            Check(store.GetBookmarkTree(spaceAId).Single(n => n.Title == "Work").Expanded,
                "clicking a collapsed folder re-expands it and restores nested bookmarks");

            // 4. Clicking a favorite opens a NEW ordinary tab in TabList, never selects the bookmark itself.
            InvokeButton(guideBtn);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var openedNormal = sessionLive.Spaces[0].Tabs.Single(t => t.Kind == TabKind.Normal);
            Check(openedNormal.Url == "https://docs.invalid/guide" &&
                  sessionLive.Spaces[0].Tabs.All(t => t.Kind != TabKind.Favorite) &&
                  Descendants<Button>(tabListPanel).Any(b => AutomationProperties.GetName(b) == openedNormal.Title),
                "clicking a favorite creates and opens a new ordinary tab in TabList");

            // 5. Closing the normal tab does not affect the favorite record.
            var closeTab = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.NonPublic | BindingFlags.Instance)!;
            closeTab.Invoke(window, [openedNormal]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(sessionLive.Spaces[0].Tabs.Count(t => t.Kind == TabKind.Normal) == 0 &&
                  store.GetBookmarkTree(spaceAId).Any(n => n.Title == "Guide" && n.Url == "https://docs.invalid/guide") &&
                  Descendants<Button>(favoritesPanel).Any(b => AutomationProperties.GetName(b) == "Guide"),
                "closing the ordinary tab preserves the favorite record and sidebar tree item");

            // 6. Space isolation in sidebar UI.
            var switchSpace = typeof(MainWindow).GetMethod("SwitchSpace", BindingFlags.NonPublic | BindingFlags.Instance)!;
            switchSpace.Invoke(window, [sessionLive.Spaces[1]]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var spaceBButtons = Descendants<Button>(favoritesPanel).Select(AutomationProperties.GetName).ToList();
            Check(spaceBButtons.Contains("Space B Bookmark") && !spaceBButtons.Contains("Guide") && !spaceBButtons.Contains("Root Link"),
                "favorites sidebar is strictly isolated per Space");

            // 7. Live sync when mutating shared bookmark store (same path used by Bookmarks Manager).
            store.AddBookmarkNode(spaceBId, "https://shared-manager.invalid/", "Added From Manager");
            typeof(MainWindow).GetMethod("NotifySpaceBookmarksChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [spaceBId]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(Descendants<Button>(favoritesPanel).Any(b => AutomationProperties.GetName(b) == "Added From Manager"),
                "sidebar favorites tree stays live-synced with shared bookmark store mutations");

            Console.WriteLine("PASS all Favorites tree UI & lifecycle separation checks");
        }
        finally
        {
            if (window?.IsLoaded == true) window.Close();
            profile?.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { Console.WriteLine("Disposable favorites profile still in use by WebView2."); }
            catch (UnauthorizedAccessException) { Console.WriteLine("Disposable favorites profile still in use by WebView2."); }
        }
    }
}
