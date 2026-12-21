using Lino.Core;
using Microsoft.Data.Sqlite;

var folder = Path.Combine(Path.GetTempPath(), "lino-firefox-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
try
{
    using var store = new BrowserStore(Path.Combine(folder,"lino.db"));
    var session = store.LoadSession();
    var first = session.Spaces[0];
    var second = new SpaceState { Name="Another Space" };
    second.Tabs.Add(new TabState { Title="Existing pin",Kind=TabKind.Pinned,Url="https://example.test/moved",SavedUrl="https://example.test/a" });
    second.SelectedTabId=second.Tabs[0].Id;
    session.Spaces.Add(second);store.SaveSession(session);
    store.AddBookmark(first.Id,"https://example.test/a","Keep my name");

    var sourcePath = Path.Combine(folder,"places #测试 %;.sqlite");
    using (var firefox=Open(sourcePath))
        Sql(firefox,"""
            PRAGMA journal_mode=WAL;
            CREATE TABLE moz_places(id INTEGER PRIMARY KEY,url TEXT,title TEXT,visit_count INTEGER);
            CREATE TABLE moz_bookmarks(id INTEGER PRIMARY KEY,type INTEGER,fk INTEGER,parent INTEGER,position INTEGER,title TEXT,guid TEXT);
            INSERT INTO moz_places VALUES
                (1,'https://example.test/a','Page fallback, not preferred',0),
                (2,'https://mozilla.example/b?lang=中文','Firefox title',0),
                (3,'https://not-a-bookmark.test/history','Visited but never bookmarked',10),
                (4,'https://not-a-bookmark.test/not-link','Used to detect import of non-bookmark kinds',0),
                (5,'place:type=6','Firefox special folder',0),
                (6,'file:///not-a-site','Local file',0),
                (7,'https://userinfo:secret@example.test/','Disallowed',0),
                (8,'http://no-title.test/','',0),
                (9,'javascript:alert(1)','Bookmarklet',0);
            INSERT INTO moz_bookmarks VALUES
                (1,2,4,0,0,'Toolbar','toolbar_____'),
                (2,2,NULL,1,3,'Nested folder','subfolder___'),
                (3,1,1,1,1,'我的书签',NULL),
                (4,1,2,2,1,NULL,NULL),
                (5,1,2,2,2,'Duplicate naming',NULL),
                (6,3,4,1,2,'Separator',NULL),
                (7,4,4,1,2,'Unsupported historical dynamic container',NULL),
                (8,1,5,1,4,NULL,NULL),(9,1,6,1,4,NULL,NULL),(10,1,7,1,4,NULL,NULL),
                (11,1,8,1,5,'',NULL),(12,1,9,1,5,'',NULL),(13,1,100,1,0,'Orphan',NULL);
            PRAGMA wal_checkpoint(TRUNCATE);
            """);

    var bytes=File.ReadAllBytes(sourcePath);
    var lastWrite=File.GetLastWriteTimeUtc(sourcePath);
    Check(store.ImportBookmarks(first.Id,sourcePath)==2 && store.GetBookmarks(first.Id).Count==3,
        "imports only Firefox HTTP(S) bookmark-kind rows and skips existing and intra-file duplicates");
    Check(store.GetBookmarks(first.Id,"example.test/a").Single().Title=="Keep my name" &&
        store.GetBookmarks(first.Id,"Mozilla.Example").Single().Title=="Firefox title" &&
        store.GetBookmarks(first.Id,"no-title.test").Single().Title=="no-title.test",
        "existing names preserved; fallback page titles and hosts for unnamed Firefox links");
    Check(store.GetHistory(first.Id).Count==0 && store.GetBookmarks(second.Id).Count==0 && first.Tabs.Count==0 &&
        store.ImportBookmarks(first.Id,sourcePath)==0,
        "selected Space only, no history import, idempotent");
    Check(store.ImportPinnedTabs(session,second.Id,sourcePath)==2 && store.ImportPinnedTabs(session,second.Id,sourcePath)==0 &&
        second.Tabs.Select(t=>t.Title).SequenceEqual(new[]{"Existing pin","no-title.test","Firefox title"}) &&
        second.Tabs.All(t=>t.Kind==TabKind.Pinned) && second.SelectedTabId==second.Tabs[0].Id &&
        store.LoadSession().Spaces[1].Tabs.Count==3,
        "same parser imports ordered pins, deduplicates saved pin addresses, persists without changing selection");
    Check(bytes.SequenceEqual(File.ReadAllBytes(sourcePath)) && File.GetLastWriteTimeUtc(sourcePath)==lastWrite &&
        !File.Exists(sourcePath+"-wal") && !File.Exists(sourcePath+"-shm"),
        "opening a closed WAL-mode source doesn't modify it or create journal sidecars");

    var invalidPath=Path.Combine(folder,"different.sqlite");
    using(var invalid=Open(invalidPath))Sql(invalid,"CREATE TABLE moz_places(id INTEGER PRIMARY KEY,url TEXT,title TEXT); CREATE VIEW moz_bookmarks AS SELECT 1 as id");
    Check(Rejected(()=>store.ImportBookmarks(first.Id,invalidPath)) && Rejected(()=>store.ImportPinnedTabs(session,second.Id,invalidPath)),
        "reject SQLite databases with a view instead of the official bookmark table");
    using(var invalid=Open(invalidPath))Sql(invalid,"DROP VIEW moz_bookmarks; CREATE TABLE moz_bookmarks(unrelated_column INTEGER)");
    Check(Rejected(()=>store.ImportBookmarks(first.Id,invalidPath)) && store.GetBookmarks(first.Id).Count==3 &&
        second.Tabs.Count==3, "unsupported columns leave destination unchanged");

    var activePath=Path.Combine(folder,"active.sqlite");
    using(var active=Open(activePath))
    {
        Sql(active,"PRAGMA journal_mode=WAL; CREATE TABLE moz_places(id INTEGER PRIMARY KEY,url TEXT,title TEXT); CREATE TABLE moz_bookmarks(id INTEGER PRIMARY KEY,type INTEGER,fk INTEGER,parent INTEGER,position INTEGER,title TEXT); INSERT INTO moz_places VALUES(1,'https://active.test',NULL); INSERT INTO moz_bookmarks VALUES(1,1,1,1,0,'Incomplete copy');");
        static byte[] ReadWal(string path)
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        var wal=activePath+"-wal";var oldWal=ReadWal(wal);
        Check(oldWal.Length>0 && Rejected(()=>store.ImportBookmarks(first.Id,activePath)) && oldWal.SequenceEqual(ReadWal(wal)),
            "uncheckpointed sources are rejected without writing to the WAL");
    }
    var html=Path.Combine(folder,"bookmarks.html");
    File.WriteAllText(html,"""<!DOCTYPE NETSCAPE-Bookmark-file-1><DT><A HREF="https://html.test/">Export</A>""");
    var json=Path.Combine(folder,"Bookmarks");
    File.WriteAllText(json,"""{"roots":{"other":{"type":"folder","children":[{"type":"url","name":"JSON","url":"https://json.test/"}]}}}""");
    Check(store.ImportBookmarks(first.Id,html)==1 && store.ImportBookmarks(first.Id,json)==1,
        "file picker path overload preserves HTML and extensionless Chromium support");

    var favoritesSpace=new SpaceState{Name="Favorites import"};
    session.Spaces.Add(favoritesSpace);store.SaveSession(session);
    Check(store.ImportBookmarks(favoritesSpace.Id,sourcePath)==3 && favoritesSpace.Tabs.Count==0,
          "Firefox bookmarks create no tabs");
    Check(bytes.SequenceEqual(File.ReadAllBytes(sourcePath)) && File.GetLastWriteTimeUtc(sourcePath)==lastWrite,
          "preserving Firefox toolbar information still leaves source bytes unchanged");

    var chromeFile=Path.Combine(folder,"Chrome-with-toolbar.json");
    var tabBar=Enumerable.Range(1,10).Select(n=>new {type="url",name="Bar "+n,url=$"https://bar.test/{n}"}).ToArray();
    File.WriteAllText(chromeFile,System.Text.Json.JsonSerializer.Serialize(new {roots=new {
        other=new {type="folder",children=new[]{new {type="url",name="Other",url="https://other.test/"} }},
        bookmark_bar=new {type="folder",children=new[]{new {type="folder",name="Work",children=tabBar} }}
    }}));
    Check(store.ImportBookmarks(favoritesSpace.Id,chromeFile)==11 &&
          store.ImportBookmarks(favoritesSpace.Id,chromeFile)==0,
          "Chromium imports all toolbar links without a favorites limit or duplicates");
    var tree=store.GetBookmarkTree(favoritesSpace.Id);
    var work=tree.Single(n=>n.Title=="Work");
    Check(tree.Count(n=>n.ParentId==work.Id)==10, "Chromium nested bookmarks retain their parent folder");

    var htmlFavorites=Path.Combine(folder,"toolbar.html");
    File.WriteAllText(htmlFavorites,"""<!DOCTYPE NETSCAPE-Bookmark-file-1><DL><DT><H3>Work</H3><DL><DT><H3>Docs</H3><DL><DT><A HREF="https://html-bar.test/">Guide</A></DL></DL></DL>""");
    Check(store.ImportBookmarks(favoritesSpace.Id,htmlFavorites)==1, "HTML nested folder import");
    tree=store.GetBookmarkTree(favoritesSpace.Id);
    var docs=tree.Single(n=>n.Title=="Docs");
    Check(docs.ParentId==work.Id && tree.Single(n=>n.Title=="Guide").ParentId==docs.Id,
          "HTML import reuses the existing folder and preserves nested paths");
    var persisted=store.LoadSession().Spaces.Single(s=>s.Id==favoritesSpace.Id);
    Check(persisted.SelectedTabId==null && persisted.Tabs.Count==0 &&
          store.GetBookmarks(favoritesSpace.Id).Count==15 && store.GetHistory(favoritesSpace.Id).Count==0 &&
          second.Tabs.Count==3,
          "imports create no tabs or history and leave other Spaces' pinned tabs unchanged");

    static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path,Pooling=false }.ToString());
        db.Open();return db;
    }
    static void Sql(SqliteConnection db,string sql)
    {
        using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
    }
    static bool Rejected(Action action)
    {
        try { action();return false; } catch (InvalidDataException) { return true; }
    }
    static void Check(bool condition,string name)
    {
        if(!condition)throw new InvalidOperationException(name);
        Console.WriteLine("PASS "+name);
    }
}
finally {Directory.Delete(folder,true);}
