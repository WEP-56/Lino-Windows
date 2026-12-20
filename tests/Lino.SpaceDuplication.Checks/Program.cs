using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(),"Lino-SpaceDuplicate-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var path = Path.Combine(root, "browser.db");
try {
    Guid originalId, copyId;
    using (var store = new BrowserStore(path)) {
        var session = store.LoadSession();
        var source = session.Spaces.Single();
        originalId = source.Id;
        source.Name = "Work";
        source.Icon = "🌐";
        source.Color = "#775533";
        source.Preferences[SavedProxyProfiles.Preference] = Guid.NewGuid().ToString("N");
        source.Preferences[BrowserPrivacy.Ads] = "false";
        source.Preferences[AddressBar.SpaceSearchEnginePreference] = "Kagi";
        const string page = "https://example.test/notes";
        source.Tabs.Add(new TabState { Url=page, SavedUrl=page, Kind=TabKind.Pinned });
        source.Tabs.Add(new TabState { Url="https://other.test/", Kind=TabKind.Favorite });
        source.SelectedTabId=source.Tabs[0].Id;
        store.SaveSession(session);
        store.RecordVisit(source.Id,page,"Visited");
        store.AddBookmark(source.Id,page,"Saved");
        store.SaveDownload(Guid.NewGuid(),source.Id,"demo.zip",page,"Completed",42,42);

        using (var inject = new SqliteConnection($"Data Source={path};Pooling=False")) {
            inject.Open(); using var command = inject.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_new_space BEFORE INSERT ON spaces WHEN NOT EXISTS (SELECT 1 FROM spaces WHERE key=NEW.key) BEGIN SELECT RAISE(FAIL,'test'); END";
            command.ExecuteNonQuery();
            bool rejected=false;
            try { store.DuplicateSpace(session,source.Id,"Work Copy"); } catch (SqliteException) { rejected=true; }
            Check(rejected && session.Spaces.Count==1 && store.LoadSession().Spaces.Count==1 &&
                store.GetHistory(source.Id).Count==1, "failed disk write leaves durable and live catalogs unchanged");
            command.CommandText = "DROP TRIGGER reject_new_space";
            command.ExecuteNonQuery();
        }

        var stale = store.LoadSession();
        var copy = store.DuplicateSpace(session,source.Id,"Work Copy");
        copyId = copy.Id;
        Check(copy.Id!=source.Id && copy.Name=="Work Copy" && copy.Icon==source.Icon && copy.Color==source.Color &&
            copy.Preferences.OrderBy(e=>e.Key).SequenceEqual(source.Preferences.OrderBy(e=>e.Key)),
            "new identity with name, icon, color and independent settings");
        Check(copy.Tabs.Count==0 && copy.SelectedTabId==null && source.Tabs.Count==2 && source.SelectedTabId!=null &&
            store.GetHistory(copy.Id).Count==0 && store.GetBookmarks(copy.Id).Count==0 && store.GetDownloads(copy.Id).Count==0 &&
            store.GetBookmarks(source.Id).Count==1 && store.GetDownloads(source.Id).Count==1,
            "no tabs, favorites, bookmarks, history, or downloads copied out of the source");
        Check(session.SelectedSpaceId==source.Id && session.Spaces.Count==2 &&
            ReferenceEquals(session.Spaces.Last(),copy), "copy enters one shared catalog, originating window owns selection");
        copy.Preferences[BrowserPrivacy.Ads]="true";
        Check(source.Preferences[BrowserPrivacy.Ads]=="false", "editing the copy cannot change source preferences");
        store.SaveSession(session);
        bool conflict = false;
        try { store.DuplicateSpace(stale,source.Id,"Another copy"); } catch (BrowserStateConflictException) { conflict=true; }
        Check(conflict && stale.Spaces.Count==1 && store.LoadSession().Spaces.Count==2,
            "stale snapshot can't discard the latest copy or register a phantom duplicate");
    }

    using (var reopened = new BrowserStore(path)) {
        var session=reopened.LoadSession();
        var source=session.Spaces.Single(s=>s.Id==originalId);
        var copy=session.Spaces.Single(s=>s.Id==copyId);
        Check(copy.Name=="Work Copy" && copy.Tabs.Count==0 && copy.Preferences[BrowserPrivacy.Ads]=="true" &&
            source.Preferences[BrowserPrivacy.Ads]=="false", "copy and its own settings survive restart");
        session.Spaces.Remove(source); session.SelectedSpaceId=copy.Id;reopened.SaveSession(session);
        Check(reopened.LoadSession().Spaces.Single().Id==copyId && reopened.GetHistory(originalId).Count==0,
            "deleting the original does not delete the independent duplicate");
    }
}
finally { Directory.Delete(root,true); }

static void Check(bool passed,string name)
{
    if(!passed)throw new InvalidOperationException(name);
    Console.WriteLine("PASS "+name);
}
