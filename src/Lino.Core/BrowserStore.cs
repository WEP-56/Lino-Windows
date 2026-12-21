using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Lino.Core.Privacy;

namespace Lino.Core;

/// <summary>A per-user local SQLite store. Operations are serialized; session replacements are atomic
/// and do not rewrite history. File payloads, cookies, native-browser passwords, and web storage do not belong here;
/// the separate local vault table stores only Windows-protected ciphertext.</summary>
public sealed partial class BrowserStore : IDisposable
{
    private const int SchemaVersion = 2;
    private const string SessionRevision = "sessionRevision", SettingsRevision = "settingsRevision";
    private readonly SqliteConnection db;
    private readonly object gate = new();

    public BrowserStore(string databasePath)
    {
        if (databasePath != ":memory:")
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        db = new(new SqliteConnectionStringBuilder {
            DataSource = databasePath, ForeignKeys = true, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            db.CreateFunction<string?,string>("download_name", DownloadHistory.FileName, isDeterministic:true);
            UpgradeSchema();
            Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
        }
        catch { db.Dispose(); throw; }
    }

    private void UpgradeSchema()
    {
        if (ReadVersion(null) == SchemaVersion) return;

        // Re-check under the SQLite write lock: two processes may open a new/v1 profile together.
        using var tx = db.BeginTransaction();
        var version = ReadVersion(tx);
        if (version == 0) Initialize(tx);
        if (version < SchemaVersion) Exec($"PRAGMA user_version={SchemaVersion}", tx);
        tx.Commit();
    }

    private int ReadVersion(SqliteTransaction? tx)
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version", tx));
        if (version is < 0 or > SchemaVersion) throw new InvalidDataException($"Unsupported Lino database version: {version}.");
        return version;
    }

    /// <summary>Only the process that takes ownership of the normal profile calls this, once at startup.
    /// WebView2 won't reattach a transfer from the previous process.</summary>
    public void RecoverInterruptedDownloads()
    {
        lock (gate) Exec("UPDATE downloads SET state='Interrupted' WHERE state IN ('InProgress','Paused','Resumable')");
    }

    private void Initialize(SqliteTransaction tx)
    {
        Exec("""
            CREATE TABLE spaces (key TEXT PRIMARY KEY, position INTEGER NOT NULL, value TEXT NOT NULL);
            CREATE TABLE app (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE history (
                space TEXT NOT NULL REFERENCES spaces(key) ON DELETE CASCADE,
                url TEXT NOT NULL, title TEXT NOT NULL, visits INTEGER NOT NULL, updated INTEGER NOT NULL,
                PRIMARY KEY(space,url));
            CREATE INDEX history_recent ON history(space,updated DESC,url);
            CREATE TABLE bookmarks (
                space TEXT NOT NULL REFERENCES spaces(key) ON DELETE CASCADE,
                url TEXT NOT NULL, title TEXT NOT NULL, updated INTEGER NOT NULL, PRIMARY KEY(space,url));
            CREATE INDEX bookmarks_recent ON bookmarks(space,updated DESC,url);
            CREATE TABLE downloads (
                id TEXT PRIMARY KEY, space TEXT NOT NULL REFERENCES spaces(key) ON DELETE CASCADE,
                path TEXT NOT NULL,url TEXT NOT NULL,state TEXT NOT NULL,received INTEGER NOT NULL,
                total INTEGER,updated INTEGER NOT NULL);
            CREATE INDEX downloads_recent ON downloads(space,updated DESC,id);
            """, tx);
        var first = new SpaceState();
        Exec("INSERT INTO spaces VALUES ($id,0,$value)", tx, ("$id", Key(first.Id)), ("$value", JsonSerializer.Serialize(first)));
        Put("selectedSpace", Key(first.Id), tx);
    }

    public BrowserSession LoadSession()
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction(deferred: true);
            var spaces = Rows("SELECT value FROM spaces ORDER BY position", r => Decode<SpaceState>(r.GetString(0)), tx);
            if (spaces.Count == 0) throw new InvalidDataException("The Lino profile contains no Spaces.");
            var selected = Guid.TryParse((string?)Scalar("SELECT value FROM app WHERE key='selectedSpace'", tx), out var id)
                && spaces.Any(s=>s.Id==id) ? id : spaces[0].Id;
            foreach (var space in spaces)
                if (space.SelectedTabId is { } tabId && space.Tabs.All(t=>t.Id!=tabId)) space.SelectedTabId=null;
            var result = new BrowserSession { Spaces = spaces, SelectedSpaceId = selected, Revision = ReadRevision(SessionRevision, tx) };
            tx.Commit();
            return result;
        }
    }

    public void SaveSession(BrowserSession session) => SaveSession(session,null);

    private void SaveSession(BrowserSession session,long? expectedSettingsRevision)
    {
        var ids = session.Spaces.Select(s => s.Id).ToHashSet();
        var tabs = new HashSet<Guid>();
        if (!ids.Contains(session.SelectedSpaceId) || ids.Contains(Guid.Empty) || ids.Count != session.Spaces.Count ||
            session.Spaces.Any(s => s.Tabs.Any(t => t.Id == Guid.Empty || !tabs.Add(t.Id)) ||
                (s.SelectedTabId is { } selected && s.Tabs.All(t => t.Id != selected))))
            throw new ArgumentException("Invalid space or tab selection / duplicate ID.", nameof(session));

        lock (gate)
        {
            using var tx = db.BeginTransaction();
            if (expectedSettingsRevision is { } expected && ReadRevision(SettingsRevision,tx)!=expected)
                throw new BrowserStateConflictException();
            var revision = NextRevision(SessionRevision, session.Revision, tx);
            var prior = Rows("SELECT key FROM spaces", r => Guid.Parse(r.GetString(0)), tx);
            for (var i = 0; i < session.Spaces.Count; i++)
            {
                var s = session.Spaces[i];
                Exec("""
                    INSERT INTO spaces VALUES ($id,$i,$value)
                    ON CONFLICT(key) DO UPDATE SET position=excluded.position,value=excluded.value
                    WHERE position!=excluded.position OR value!=excluded.value
                    """, tx, ("$id", Key(s.Id)), ("$i", i), ("$value", JsonSerializer.Serialize(s)));
            }
            foreach (var old in prior.Where(id => !ids.Contains(id)))
                Exec("DELETE FROM spaces WHERE key=$id", tx, ("$id", Key(old)));
            Put("selectedSpace", Key(session.SelectedSpaceId), tx);
            tx.Commit();
            session.Revision = revision;
        }
    }

    /// <summary>Create an empty Space with a copy of the source's settings. Does not open or copy any browser profile data.
    /// Call on the profile dispatcher; the caller selects the new Space in its own window after this save succeeds.</summary>
    public SpaceState DuplicateSpace(BrowserSession session, Guid sourceId, string copyName)
    {
        var source = session.Spaces.FirstOrDefault(s => s.Id == sourceId)
            ?? throw new ArgumentException("The source Space no longer exists.", nameof(sourceId));
        if (string.IsNullOrWhiteSpace(copyName)) throw new ArgumentException("A Space needs a name.", nameof(copyName));

        var copy = new SpaceState
        {
            Name = copyName.Trim(),
            Icon = source.Icon,
            Color = source.Color,
            Preferences = new(source.Preferences, source.Preferences.Comparer)
        };
        // Managed intent identifies only the original persistent Space.
        copy.Preferences.Remove(ManagedSpaceIntent.Preference);
        // Direct exceptions are separately authorized for the source Space only.
        copy.Preferences.Remove(FixedProxyExceptions.Preference);
        // The provider disclosure is opted in for one Space, not a new duplicate.
        if(BrowserTimeDisplay.IsFollowingProxy(copy.Preferences))copy.Preferences.Remove(BrowserTimeDisplay.Preference);
        var staged = new BrowserSession
        {
            Spaces = [..session.Spaces, copy],
            SelectedSpaceId = session.SelectedSpaceId,
            Revision = session.Revision
        };
        SaveSession(staged);
        session.Spaces.Add(copy);
        session.Revision = staged.Revision;
        return copy;
    }

    /// <summary>Atomically change only an existing fixed Space binding. The caller
    /// owns renderer retirement and must call on the profile dispatcher.</summary>
    public void SaveFixedSpaceRoute(BrowserSession session, BrowserSettings settings, Guid spaceId,
        IReadOnlyDictionary<string,string> preferences)
    {
        var source=session.Spaces.Single(space=>space.Id==spaceId);
        var stagedPreferences=new Dictionary<string,string>(preferences,source.Preferences.Comparer);
        if (BrowserTimeDisplay.IsFollowingProxy(stagedPreferences)&&!BrowserTimeDisplay.CanFollowProxy(stagedPreferences,settings.SavedProxies))
            throw new ArgumentException("Follow proxy exit requires a supported fixed route without direct exceptions.",nameof(preferences));
        if (!SavedProxyProfiles.IsFixedBindingChange(source.Preferences,stagedPreferences,settings.SavedProxies))
            throw new ArgumentException("Only a change between two fixed routes is allowed.",nameof(preferences));

        // Clone the target without replacing the live object that windows own.
        var target=source.WithTabs([]);
        target.Preferences=stagedPreferences;
        var staged=new BrowserSession
        {
            Spaces=session.Spaces.Select(space=>space==source ? target : space).ToList(),
            SelectedSpaceId=session.SelectedSpaceId,
            Revision=session.Revision
        };
        SaveSession(staged,settings.Revision);
        source.Preferences=stagedPreferences;
        session.Revision=staged.Revision;
    }

    /// <summary>Re-read one exact managed binding in a coherent SQLite snapshot.
    /// This is a read, not a grant or an instruction to launch. Null must not
    /// clear intent or allow an ordinary route.</summary>
    public SavedProxyProfile? ReadManagedStartupRoute(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId) => ReadManagedStartupRoutePlan(expectedSession,expectedSettings,spaceId)?.First;

    public ManagedStartupRoute? ReadManagedStartupRoutePlan(BrowserSession expectedSession,
        BrowserSettings expectedSettings,Guid spaceId,bool allowChain=false,bool allowAdvanced=false,bool allowMixed=false)
    {
        if (spaceId==Guid.Empty) return null;
        var candidates=expectedSession.Spaces.Where(space=>space.Id==spaceId).Take(2).ToArray();
        if (candidates.Length!=1 || string.IsNullOrWhiteSpace(candidates[0].Name)) return null;
        var expected=candidates[0];
        var expectedRoute=ManagedSpaceIntent.ResolveExactStartupRoute(expected.Preferences,expectedSettings.SavedProxies,allowChain);
        if (!expected.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var expectedMarker) ||
            (expectedRoute is null && !allowAdvanced && !allowMixed)) return null;

        lock (gate)
        {
            using var tx=db.BeginTransaction(deferred:true);
            if (!ManagedRevisionsMatch(expectedSession,expectedSettings,tx)) return null;
            var current=ReadSpaceRow(spaceId,tx);
            var settings=ReadSettingsRow(tx);
            if (current is null || settings is null || current.Id!=spaceId || current.Name!=expected.Name ||
                !current.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var marker) ||
                !string.Equals(marker,expectedMarker,StringComparison.Ordinal)) return null;
            var route=ManagedSpaceIntent.ResolveExactStartupRoute(current.Preferences,settings.SavedProxies,allowChain);
            if(allowAdvanced && route is null && expectedRoute is null)
            {
                var nodes=ReadManagedProxyNodeRows(tx).Nodes;
                expectedRoute=ManagedSpaceIntent.ResolveExactAdvancedRoute(expected.Preferences,expectedSettings.SavedProxies,nodes);
                route=ManagedSpaceIntent.ResolveExactAdvancedRoute(current.Preferences,settings.SavedProxies,nodes);
            }
            if(allowMixed && route is null && expectedRoute is null)
            {
                var nodes=ReadManagedProxyNodeRows(tx).Nodes;var mixed=ReadHttpAdvancedChainRows(tx).Chains;
                expectedRoute=ManagedSpaceIntent.ResolveExactMixedRoute(expected.Preferences,expectedSettings.SavedProxies,nodes,mixed);
                route=ManagedSpaceIntent.ResolveExactMixedRoute(current.Preferences,settings.SavedProxies,nodes,mixed);
            }
            tx.Commit();
            return route==expectedRoute ? route : null;
        }
    }

    /// <summary>Reserve an already bound, saved single HTTP route on disk for the
    /// next launch. Deliberately does not publish to the live session or advance
    /// its revision; a stale live writer must not erase the reservation.</summary>
    public void ReserveManagedSpaceOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId,SavedProxyProfile expectedRoute) =>
        SaveManagedIntentOnRestart(expectedSession,expectedSettings,spaceId,expectedRoute,disable:false,capturedIntent:null);

    /// <summary>Reserve an exact named HTTP pair, with the currently bound normal route as its entry.
    /// The on-disk marker freezes both nodes independently of later preset edits.</summary>
    public void ReserveManagedHttpChainOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId,SavedHttpProxyChain chain)
    {
        if(!SavedHttpProxyChains.TryResolve(chain,expectedSettings.SavedProxies,expectedSettings.SavedHttpChains ?? [],
            out var entry,out var exit))
            throw new InvalidOperationException("The exact saved HTTP pair is required.");
        SaveManagedIntentOnRestart(expectedSession,expectedSettings,spaceId,entry,disable:false,capturedIntent:null,
            chain:chain,expectedExit:exit);
    }

    /// <summary>Release the exact captured reservation on disk for the next
    /// launch and explicitly bind an existing fixed saved route. Never falls
    /// back to System or publishes changes to the running session.</summary>
    public void DisableManagedSpaceOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId,string? capturedIntent,SavedProxyProfile ordinaryRoute) =>
        SaveManagedIntentOnRestart(expectedSession,expectedSettings,spaceId,ordinaryRoute,disable:true,capturedIntent:capturedIntent);

    private void SaveManagedIntentOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId,SavedProxyProfile expectedRoute,bool disable,string? capturedIntent,SavedHttpProxyChain? chain=null,
        SavedProxyProfile? expectedExit=null)
    {
        if (spaceId==Guid.Empty) throw new ArgumentException("An existing Space is required.",nameof(spaceId));
        string? marker=null;
        if (disable)
        {
            if (expectedRoute.Id==Guid.Empty) throw new ArgumentException("An explicit saved fixed route is required.",nameof(expectedRoute));
            _=ProxyEndpoint.Normalize(expectedRoute.Endpoint);
        }
        else marker=expectedExit is null ? ManagedSpaceIntent.EncodeBinding(expectedRoute)
            : ManagedSpaceIntent.EncodeHttpChain(expectedRoute,expectedExit);

        var expectedSpace=expectedSession.Spaces.SingleOrDefault(space=>space.Id==spaceId)
            ?? throw new InvalidOperationException("The selected persistent Space no longer exists.");
        RequireCandidate(expectedSpace,expectedSettings);
        lock (gate)
        {
            using var tx=db.BeginTransaction();
            if (!ManagedRevisionsMatch(expectedSession,expectedSettings,tx))
                throw new BrowserStateConflictException();

            var current=ReadSpaceRow(spaceId,tx) ?? throw new BrowserStateConflictException();
            if (current.Id!=spaceId || current.Name!=expectedSpace.Name) throw new BrowserStateConflictException();
            var settings=ReadSettingsRow(tx) ?? throw new BrowserStateConflictException();
            RequireCandidate(current,settings);

            if (disable)
            {
                current.Preferences[SavedProxyProfiles.Preference]=expectedRoute.Id.ToString("D");
                current.Preferences.Remove(ProxyEndpoint.Preference);
                current.Preferences.Remove(FixedProxyExceptions.Preference);
                current.Preferences.Remove(ManagedSpaceIntent.Preference);
            }
            else current.Preferences.Add(ManagedSpaceIntent.Preference,marker!);
            NextRevision(SessionRevision,expectedSession.Revision,tx);
            Exec("UPDATE spaces SET value=$value WHERE key=$id",tx,
                ("$value",JsonSerializer.Serialize(current)),("$id",Key(spaceId)));
            tx.Commit();
        }

        void RequireCandidate(SpaceState space,BrowserSettings settingsSnapshot)
        {
            if(chain is not null && (!SavedHttpProxyChains.TryResolve(chain,settingsSnapshot.SavedProxies,
                settingsSnapshot.SavedHttpChains ?? [],out var first,out var second) ||
                first!=expectedRoute || second!=expectedExit))
                throw new InvalidOperationException("The exact saved HTTP pair changed.");
            var matches=settingsSnapshot.SavedProxies.Where(profile=>profile.Id==expectedRoute.Id).ToArray();
            if (string.IsNullOrWhiteSpace(space.Name) || matches.Length!=1 || matches[0]!=expectedRoute)
                throw new InvalidOperationException("The named Space and exact saved fixed route are required.");
            if (disable)
            {
                if (!space.Preferences.TryGetValue(ManagedSpaceIntent.Preference,out var actualIntent) ||
                    !string.Equals(actualIntent,capturedIntent,StringComparison.Ordinal))
                    throw new InvalidOperationException("The exact captured managed reservation is required.");
            }
            else if (ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences) ||
                space.Preferences.ContainsKey(ProxyEndpoint.Preference) ||
                space.Preferences.ContainsKey(FixedProxyExceptions.Preference) ||
                space.Preferences.ContainsKey(BrowserTimeDisplay.Preference) || BrowserWebRtcPolicy.IsEnabled(space.Preferences) ||
                !space.Preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding) ||
                !Guid.TryParse(binding,out var routeId) || routeId!=expectedRoute.Id)
                throw new InvalidOperationException("The Space must have an unreserved, exact saved single HTTP binding.");
        }
    }

    private bool ManagedRevisionsMatch(BrowserSession session,BrowserSettings settings,SqliteTransaction tx) =>
        ReadRevision(SessionRevision,tx)==session.Revision && ReadRevision(SettingsRevision,tx)==settings.Revision;

    private SpaceState? ReadSpaceRow(Guid spaceId,SqliteTransaction tx) =>
        Scalar("SELECT value FROM spaces WHERE key=$id",tx,("$id",Key(spaceId))) is string json ? Decode<SpaceState>(json) : null;

    private BrowserSettings? ReadSettingsRow(SqliteTransaction tx) =>
        Scalar("SELECT value FROM app WHERE key='settings'",tx) is string json ? Decode<BrowserSettings>(json) : null;

    public BrowserSettings LoadSettings()
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction(deferred: true);
            var settings=ReadSettingsRow(tx) ?? new BrowserSettings();
            settings.Revision = ReadRevision(SettingsRevision, tx);
            tx.Commit();
            return settings;
        }
    }

    public void SaveSettings(BrowserSettings settings)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            var revision = NextRevision(SettingsRevision, settings.Revision, tx);
            Put("settings", JsonSerializer.Serialize(settings), tx);
            tx.Commit();
            settings.Revision = revision;
        }
    }

    private long ReadRevision(string key, SqliteTransaction tx)
    {
        using var cmd = Command("SELECT value FROM app WHERE key=$key", tx, [("$key", key)]);
        return cmd.ExecuteScalar() is string value ? long.Parse(value, CultureInfo.InvariantCulture) : 0;
    }

    private long NextRevision(string key, long expected, SqliteTransaction tx)
    {
        if (ReadRevision(key, tx) != expected) throw new BrowserStateConflictException();
        var next = checked(expected + 1);
        Put(key, next.ToString(CultureInfo.InvariantCulture), tx);
        return next;
    }

    public void RecordVisit(Guid spaceId, string url, string title)
    {
        var web = AddressBar.WebUrl(url);
        if (web is null) return; // Internal and failed-load pages aren't ordinary history.
        lock (gate) Exec("""
            INSERT INTO history
            SELECT $space,$url,$title,1,$now WHERE EXISTS (SELECT 1 FROM spaces WHERE key=$space)
            ON CONFLICT(space,url) DO UPDATE SET visits=min(visits+1,2147483647), updated=excluded.updated,
                title=CASE WHEN excluded.title='' THEN title ELSE excluded.title END
            """, null, ("$space", Key(spaceId)), ("$url", web.AbsoluteUri), ("$title", title), ("$now", Now()));
    }

    public List<HistoryEntry> GetHistory(Guid spaceId, string query = "", int limit = 100, int offset = 0)
    {
        lock (gate) return Rows("SELECT url,title,visits,updated FROM history " + FilterAndPage,
            r => new HistoryEntry(r.GetString(0), r.GetString(1), r.GetInt32(2), Date(r.GetInt64(3))),
            null, QueryArgs(spaceId, query, limit, offset));
    }

    /// <summary>Read only URL/title/visit metadata from a user-selected browser history database.
    /// Accept Chromium History or Firefox places.sqlite. Import is transactional and re-imports do not double counts.</summary>
    public int ImportHistory(Guid spaceId, string selectedFile)
    {
        using var input = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.GetFullPath(selectedFile), Mode=SqliteOpenMode.ReadOnly, Pooling=false, DefaultTimeout=2
        }.ToString());
        input.Open();
        using var select=input.CreateCommand();
        select.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
        select.ExecuteNonQuery();
        // Require a real table and not an executable view or virtual table.
        select.CommandText="SELECT name FROM pragma_table_list WHERE schema='main' AND type='table' AND name IN ('urls','moz_places') LIMIT 1";
        bool chromium=select.ExecuteScalar() switch { "urls"=>true, "moz_places"=>false, _=>throw new InvalidDataException("Choose a copy of a Chromium History or Firefox places.sqlite file.") };
        // External profile stores timestamps in microseconds since 1601 (Chromium) or 1970 (Firefox).
        select.CommandText=chromium
            ? "SELECT url, title, visit_count, last_visit_time / 1000 - 11644473600000 FROM main.urls WHERE visit_count>0"
            : "SELECT url, title, visit_count, last_visit_date / 1000 FROM main.moz_places WHERE visit_count>0";
        using var rows=select.ExecuteReader();
        lock (gate)
        {
            using var tx=db.BeginTransaction();
            using var upsert=Command("""
                INSERT INTO history VALUES($space,$url,$title,$visits,$updated)
                ON CONFLICT(space,url) DO UPDATE SET visits=max(visits,excluded.visits),
                    title=CASE WHEN excluded.updated>updated AND excluded.title!='' THEN excluded.title ELSE title END,
                    updated=max(updated,excluded.updated) WHERE excluded.visits>visits OR excluded.updated>updated
                """,tx,[("$space",Key(spaceId)),("$url",""),("$title",""),("$visits",0),("$updated",0L)]);
            upsert.Prepare();
            int changed=0;
            while (rows.Read())
            {
                if (rows.IsDBNull(0) || rows.IsDBNull(3) || AddressBar.WebUrl(rows.GetString(0)) is not { } url) continue;
                long stamp=rows.GetInt64(3);
                if (stamp < 0 || stamp > 253402300799999L) continue;
                upsert.Parameters["$url"].Value=url.AbsoluteUri;
                upsert.Parameters["$title"].Value=rows.IsDBNull(1) ? "" : rows.GetString(1);
                upsert.Parameters["$visits"].Value=Math.Clamp(rows.GetInt64(2),1,int.MaxValue);
                upsert.Parameters["$updated"].Value=stamp;
                changed+=upsert.ExecuteNonQuery();
            }
            tx.Commit();return changed;
        }
    }

    public void ClearHistory(Guid spaceId)
    {
        lock (gate) Exec("DELETE FROM history WHERE space=$space", null, ("$space", Key(spaceId)));
    }

    public void RemoveHistory(Guid spaceId, string url)
    {
        if (AddressBar.WebUrl(url) is not { } web) return;
        lock (gate) Exec("DELETE FROM history WHERE space=$space AND url=$url", null,
            ("$space", Key(spaceId)), ("$url", web.AbsoluteUri));
    }

    /// <summary>Import an explicitly selected Netscape export, Chromium Bookmarks file, or Firefox places.sqlite copy.
    /// Does not visit pages or read any Firefox history entries. Existing bookmarks are preserved on duplicates.</summary>
    public int ImportBookmarks(Guid spaceId, string selectedFile) => ImportBookmarks(spaceId, BookmarkFile.Read(selectedFile));

    public int ImportBookmarks(Guid spaceId, Stream html) => ImportBookmarks(spaceId, BookmarkFile.Read(html));

    private int ImportBookmarks(Guid spaceId, List<ImportedBookmark> entries)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            using var cmd = Command("INSERT INTO bookmarks VALUES($space,$url,$title,$now) ON CONFLICT(space,url) DO NOTHING",
                tx, [("$space",Key(spaceId)),("$url",""),("$title",""),("$now",Now())]);
            cmd.Prepare();
            int added = 0;
            foreach (var (url,title,_) in entries)
            {
                cmd.Parameters["$url"].Value = url;
                cmd.Parameters["$title"].Value = title;
                added += cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return added;
        }
    }

    /// <summary>Append selected bookmark-file links as sidebar tabs in one Space, without opening any page.
    /// Call from the profile dispatcher. Existing tabs and their stored pin destinations are preserved.</summary>
    public int ImportPinnedTabs(BrowserSession session, Guid spaceId, string selectedFile,bool preserveFavorites=false) =>
        ImportPinnedTabs(session, spaceId, BookmarkFile.Read(selectedFile),preserveFavorites);

    public int ImportPinnedTabs(BrowserSession session, Guid spaceId, Stream bookmarkFile,bool preserveFavorites=false) =>
        ImportPinnedTabs(session, spaceId, BookmarkFile.Read(bookmarkFile),preserveFavorites);

    private int ImportPinnedTabs(BrowserSession session, Guid spaceId, List<ImportedBookmark> entries,bool preserveFavorites)
    {
        var index = session.Spaces.FindIndex(s=>s.Id==spaceId);
        if (index < 0) throw new ArgumentException("The destination Space no longer exists.", nameof(spaceId));
        var target = session.Spaces[index];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in target.Tabs)
        {
            if (AddressBar.WebUrl(tab.Url) is { } current) seen.Add(current.AbsoluteUri);
            if (tab.SavedUrl is { } saved && AddressBar.WebUrl(saved) is { } pinned) seen.Add(pinned.AbsoluteUri);
        }

        List<TabState> added = [];
        foreach (var (url,title,favorite) in entries)
            if (seen.Add(url))
                added.Add(new TabState { Title = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title,
                    Url = url, SavedUrl = url, Kind = preserveFavorites&&favorite?TabKind.Favorite:TabKind.Pinned });
        if (added.Count == 0) return 0;

        // Stage off the live model: a busy database, write error or stale revision must not leak tabs into any window.
        var staged = new BrowserSession { Spaces = [..session.Spaces], Revision = session.Revision,
            SelectedSpaceId = session.SelectedSpaceId };
        staged.Spaces[index] = target.WithTabs(added);
        SaveSession(staged);
        target.Tabs.AddRange(added);
        session.Revision = staged.Revision;
        return added.Count;
    }

    public void AddBookmark(Guid spaceId, string url, string title)
    {
        var web = AddressBar.WebUrl(url) ?? throw new ArgumentException("Bookmark must have an HTTP(S) URL.", nameof(url));
        lock (gate) Exec("""
            INSERT INTO bookmarks VALUES($space,$url,$title,$now)
            ON CONFLICT(space,url) DO UPDATE SET title=excluded.title
            """, null, ("$space", Key(spaceId)), ("$url", web.AbsoluteUri), ("$title", title), ("$now", Now()));
    }

    public void RemoveBookmark(Guid spaceId, string url)
    {
        if (AddressBar.WebUrl(url) is not { } web) return;
        lock (gate) Exec("DELETE FROM bookmarks WHERE space=$space AND url=$url", null,
            ("$space", Key(spaceId)), ("$url", web.AbsoluteUri));
    }

    public List<BookmarkEntry> GetBookmarks(Guid spaceId, string query = "", int limit = 100, int offset = 0)
    {
        lock (gate) return Rows("SELECT url,title,updated FROM bookmarks " + FilterAndPage,
            r => new BookmarkEntry(r.GetString(0), r.GetString(1), Date(r.GetInt64(2))),
            null, QueryArgs(spaceId, query, limit, offset));
    }

    public void SaveDownload(Guid id, Guid spaceId, string path, string url, string state, long bytesReceived, long? totalBytes)
    {
        lock (gate) Exec("""
            INSERT INTO downloads
            SELECT $id,$space,$path,$url,$state,$received,$total,$now WHERE EXISTS (SELECT 1 FROM spaces WHERE key=$space)
            ON CONFLICT(id) DO UPDATE SET path=excluded.path,state=excluded.state,received=excluded.received,
                total=excluded.total,updated=excluded.updated WHERE downloads.space=excluded.space
            """, null, ("$id", Key(id)), ("$space", Key(spaceId)), ("$path", path), ("$url", url), ("$state", state),
            ("$received", bytesReceived), ("$total", totalBytes), ("$now", Now()));
    }

    public List<DownloadEntry> GetDownloads(Guid spaceId, int limit = 100, int offset = 0, string query = "")
    {
        lock (gate) return Rows("""
            SELECT id,path,url,state,received,total,updated FROM downloads
            WHERE space=$space AND ($query='' OR instr(lower(download_name(path)),lower($query))>0 OR instr(lower(url),lower($query))>0)
            ORDER BY updated DESC,id LIMIT $limit OFFSET $offset
            """, r => new DownloadEntry(Guid.Parse(r.GetString(0)),spaceId,r.GetString(1),r.GetString(2),
                r.GetString(3),r.GetInt64(4),r.IsDBNull(5) ? null : r.GetInt64(5),Date(r.GetInt64(6))),
            null, QueryArgs(spaceId,query,limit,offset));
    }

    public bool HasDownloadHistory(Guid spaceId)
    {
        lock(gate)return Scalar("SELECT 1 FROM downloads WHERE space=$space AND "+EndedDownloadSql+" LIMIT 1",null,("$space",Key(spaceId))) is not null;
    }

    /// <summary>Remove only ended transfer metadata. Never opens or modifies a filesystem path.</summary>
    public void ForgetDownloadHistory(Guid spaceId,Guid? transferId=null)
    {
        lock(gate)Exec("DELETE FROM downloads WHERE space=$space AND "+EndedDownloadSql+" AND ($id IS NULL OR id=$id)",null,
            ("$space",Key(spaceId)),("$id",transferId is {} id?Key(id):null));
    }

    private const string EndedDownloadSql="state IN ('Completed','Canceled','Interrupted')";

    private const string FilterAndPage = """
        WHERE space=$space AND ($query='' OR instr(lower(title),lower($query))>0 OR instr(lower(url),lower($query))>0)
        ORDER BY updated DESC,url LIMIT $limit OFFSET $offset
        """;

    private static (string, object?)[] QueryArgs(Guid id, string q, int limit, int offset) =>
        [("$space", Key(id)), ("$query", q), ("$limit", Math.Clamp(limit,1,500)), ("$offset", Math.Max(0,offset))];
    private static string Key(Guid id) => id.ToString("N");
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static DateTimeOffset Date(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    private static T Decode<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException("Empty saved state.");

    private void Put(string key, string value, SqliteTransaction? tx = null) =>
        Exec("INSERT INTO app VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value WHERE value!=excluded.value",
            tx, ("$key",key), ("$value",value));

    private SqliteCommand Command(string sql, SqliteTransaction? tx, (string, object?)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }
    private void Exec(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Command(sql,tx,args);
        cmd.ExecuteNonQuery();
    }
    private object? Scalar(string sql, SqliteTransaction? tx = null, params (string,object?)[] args)
    {
        using var cmd = Command(sql,tx,args);
        return cmd.ExecuteScalar();
    }
    private List<T> Rows<T>(string sql, Func<SqliteDataReader,T> map, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Command(sql,tx,args);
        using var r = cmd.ExecuteReader();
        List<T> rows = [];
        while (r.Read()) rows.Add(map(r));
        return rows;
    }
    public void Dispose() { lock (gate) db.Dispose(); }
}

/// <summary>A different profile writer already saved a newer snapshot. The stale edit was not applied.</summary>
public sealed class BrowserStateConflictException() : InvalidOperationException("The Lino profile changed in another process. Reopen the profile before making more changes.");
