using System.Diagnostics;
using System.Reflection;
using System.Text;
using Lino.Core;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

// Subprocesses open independent connections and CLR heaps against the same temporary SQLite file.
if (args is ["--child", var mode, var profile])
{
    using var db = new BrowserStore(profile);
    var session = db.LoadSession();
    if (mode == "open")
    {
        if (session.Spaces.Count != 1) throw new Exception("Fresh profile was initialized more than once.");
        return;
    }
    if (mode != "write") throw new ArgumentException("Invalid subprocess mode.");
    var space = new SpaceState { Name = "From second process" };
    space.Tabs.Add(new TabState { Title = "Saved in other process", Url = "https://other-process.test/" });
    space.SelectedTabId = space.Tabs[0].Id;
    session.Spaces.Add(space);
    session.SelectedSpaceId = space.Id;
    db.SaveSession(session);
    var settings = db.LoadSettings();
    settings.Theme = "Dark";
    db.SaveSettings(settings);
    db.RecordVisit(space.Id, space.Tabs[0].Url, space.Tabs[0].Title);
    db.AddBookmark(space.Id, space.Tabs[0].Url, space.Tabs[0].Title);
    return;
}

static Process StartChild(string mode, string file)
{
    var cmd = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),"dotnet",StringComparison.OrdinalIgnoreCase))
        cmd.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
    cmd.ArgumentList.Add("--child"); cmd.ArgumentList.Add(mode); cmd.ArgumentList.Add(file);
    return Process.Start(cmd) ?? throw new Exception("Could not start SQLite smoke subprocess.");
}

static bool ChildOk(Process p)
{
    if (p.WaitForExit(15000)) return p.ExitCode == 0;
    p.Kill(entireProcessTree: true); p.WaitForExit();
    throw new TimeoutException("SQLite smoke subprocess did not exit.");
}

var dir = Path.Combine(Path.GetTempPath(), "lino-core-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var file = Path.Combine(dir,"Browser.db");
var checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    checks++;
}

try
{
    using(var pairStore=new BrowserStore(Path.Combine(dir,"Pairs.db")))
    {
        var pairSettings=pairStore.LoadSettings();
        var a=SavedProxyProfiles.Create("Entry","http://entry.invalid:7010",[]);
        var b=SavedProxyProfiles.Create("Exit","http://exit.invalid:7020",[a]);
        Check(pairSettings.SavedHttpChains.Count==0,"legacy/default settings have no saved HTTP pair");
        var pair=SavedHttpProxyChains.Create("Work pair",a,b,[a,b],[]);
        pairSettings.SavedProxies=[a,b];
        pairSettings.SavedHttpChains=[pair];
        pairStore.SaveSettings(pairSettings);
        var loaded=pairStore.LoadSettings();
        Check(loaded.SavedHttpChains.Single()==pair &&
            SavedHttpProxyChains.TryResolve(pair,loaded.SavedProxies,loaded.SavedHttpChains,out var entry,out var exit) &&
            entry==a && exit==b,"named HTTP pair round-trips SQLite with exact ordered nodes");
        Check(!SavedHttpProxyChains.TryResolve(pair,[a,b with{Endpoint="http://changed.invalid:7020"}],[pair],out _,out _) &&
            !SavedHttpProxyChains.TryResolve(pair,[a,b with{Id=Guid.NewGuid()}],[pair],out _,out _) &&
            !SavedHttpProxyChains.TryResolve(pair,[a,b,b],[pair],out _,out _) &&
            !SavedHttpProxyChains.TryResolve(pair,[a,b,b with{Id=Guid.NewGuid()}],[pair],out _,out _) &&
            !SavedHttpProxyChains.TryResolve(pair,[a,b],[pair,pair with{Id=Guid.NewGuid()}],out _,out _) &&
            !SavedHttpProxyChains.TryResolve(pair,[a,b],[],out _,out _),
            "named HTTP pair never silently retargets edited, replaced or ambiguous catalog rows");
        var renamed=a with{Name="New display name"};
        Check(SavedHttpProxyChains.TryResolve(pair,[renamed,b],[pair],out var sameEntry,out _) && sameEntry==renamed,
            "display-only node rename retains exact named HTTP pair route");
    }
    Guid spaceId, workId, tabId, dlId;
    var sentinel = Path.Combine(dir,"do-not-touch.txt");
    File.WriteAllText(sentinel,"user download");
    using (var s = new BrowserStore(file))
    {
        var session = s.LoadSession();
        var first = session.Spaces.Single();
        spaceId = first.Id;
        Check(session.SelectedSpaceId == spaceId && first.Name == "Default" && first.Tabs.Count == 0, "fresh durable space");
        var work = new SpaceState { Name="Work", Icon="💻", Preferences={ ["block"]="true" } };
        var tab = new TabState { Url="https://example.org/next", Title="查资料", Kind=TabKind.Pinned, SavedUrl="https://example.org/" };
        tabId=tab.Id; workId=work.Id;
        work.Tabs.Add(tab);
        work.Tabs.Add(new TabState { Url="https://example.com/", Kind=TabKind.Favorite });
        work.SelectedTabId=tab.Id;
        session.Spaces.Insert(0,work);
        session.SelectedSpaceId = workId;
        s.SaveSession(session);
        // Trigger failure on the second space after writing the altered first space: transaction rolls back both.
        using (var injection = new SqliteConnection("Data Source="+file+";Pooling=False"))
        {
            injection.Open();
            using var cmd=injection.CreateCommand();
            cmd.CommandText="CREATE TRIGGER fault BEFORE UPDATE ON spaces WHEN OLD.key='"+spaceId.ToString("N")+"' BEGIN SELECT RAISE(FAIL,'test fault'); END;";
            cmd.ExecuteNonQuery();
            work.Name="uncommitted"; first.Name="failure";
            bool failed=false;
            try { s.SaveSession(session); } catch(SqliteException) { failed=true; }
            Check(failed && s.LoadSession().Spaces[0].Name == "Work", "partial session update rolls back");
            cmd.CommandText="DROP TRIGGER fault";
            cmd.ExecuteNonQuery();
        }
        var prefs = s.LoadSettings();
        Check(!prefs.AgentEnabled && prefs.Theme=="System" && prefs.RestoreSession, "first-run settings & opt-in automation");
        Check(prefs.HomeShortcuts.Count==0,"fresh Home has no imported or fabricated shortcuts");
        prefs.HomeShortcuts.Add(new HomeShortcut { Title="Independent",Url="https://shortcut.test/" });
        prefs.HomeShortcuts.Add(new HomeShortcut { Title="First",Url="https://shortcut.test/first" });
        prefs.HomeShortcuts.Reverse();
        prefs.OnboardingComplete=true; prefs.SidebarRight=true; prefs.Language="zh-CN";
        prefs.SearchEngine="DuckDuckGo"; prefs.ShowSidebar=false; prefs.SidebarWidth=332; s.SaveSettings(prefs);
        s.RecordVisit(workId,"https://example.org","Old");
        s.RecordVisit(workId,"https://example.org/","100% 私有");
        s.RecordVisit(workId,"https://example.org/","");
        s.RecordVisit(spaceId,"https://example.org/","Personal");
        s.RecordVisit(workId,"file:///secret.txt","sensitive");
        s.RecordVisit(workId,"https://user:secret@example.com/path","not a valid history row");
        var hit=s.GetHistory(workId,"%").Single();
        Check(hit.VisitCount==3 && hit.Title=="100% 私有" && s.GetHistory(spaceId).Single().Title=="Personal", "history uniquely scoped per Space and literal query");
        Check(s.GetHistory(workId).Count==1 && s.GetHistory(workId,"私").Count==1, "private/internal schemes skipped; Unicode match");
        for (int i=0;i<30;i++) s.RecordVisit(workId,$"https://example.org/p{i}","Page");
        var p1=s.GetHistory(workId,"page",10).Select(row=>row.Url).ToHashSet();
        var p2=s.GetHistory(workId,"page",10,10).Select(row=>row.Url).ToHashSet();
        Check(p1.Count==10 && p2.Count==10 && !p1.Overlaps(p2), "stable bounded history pagination");
        Parallel.For(0,12,i=>s.RecordVisit(workId,"https://parallel.test","P"));
        Check(s.GetHistory(workId,"parallel").Single().VisitCount==12, "concurrent calls serialized");
        s.AddBookmark(workId,"https://example.org","My name");
        s.AddBookmark(spaceId,"https://example.org","Private bookmark");
        var html="""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <TITLE>Bookmarks</TITLE><DL><p>
            <DT><A HREF="https://example.org/">Duplicate should not replace</A>
            <DT><A DATA-HREF="https://wrong.invalid" HREF='https://example.com/search?a=1&amp;b=2' ICON="don't fetch.jpg">猫 &amp; Dogs</A>
            <DT><A HREF="javascript:alert(1)">Disallowed</A>
            <DT><A HREF="file:///do-not-open">Disallowed</A>
            <DT><H3>Folder</H3><DL><p><DT><A HREF=https://nested.test/page>Nested</A></DL>
            </DL>
            """;
        using var export=new MemoryStream(Encoding.UTF8.GetBytes(html));
        Check(s.ImportBookmarks(workId,export)==2, "import real Netscape layout, flatten folders, skip unsafe schemes and duplicates");
        export.Position=0;
        Check(s.ImportBookmarks(workId,export)==0 && s.GetBookmarks(workId,"猫").Single().Url=="https://example.com/search?a=1&b=2", "decoded bookmark text, URL and idempotent import");
        Check(s.GetBookmarks(workId,"example.org").Single().Title=="My name", "existing bookmark preserved");
        using var chromiumBookmarks=new MemoryStream(Encoding.UTF8.GetBytes("""
            {"roots":{"bookmark_bar":{"type":"folder","children":[{"type":"folder","children":[{"type":"url","name":"A","url":"https://nested-json.test/path"}]},{"type":"url","url":"file:///private"}]},"other":{"type":"folder","children":[{"type":"url","name":"Duplicate","url":"https://example.org/"}]}}}
            """));
        Check(s.ImportBookmarks(workId,chromiumBookmarks)==1 && s.GetBookmarks(workId,"nested-json").Single().Title=="A", "Chromium native JSON bookmarks: nested folders, URL filtering, duplicates");
        foreach(bool chrome in new[]{true,false})
        {
            var source=Path.Combine(dir,chrome?"History":"places.sqlite");
            using (var original=new SqliteConnection("Data Source="+source+";Pooling=False"))
            {
                original.Open();using var c=original.CreateCommand();
                c.CommandText=chrome ?
                    "CREATE TABLE urls(url TEXT,title TEXT,visit_count INT,last_visit_time INT); INSERT INTO urls VALUES('https://chrome.test/','Chromium',5,13344473600000000),('file:///private','local',5,13344473600000000)" :
                    "CREATE TABLE moz_places(url TEXT,title TEXT,visit_count INT,last_visit_date INT); INSERT INTO moz_places VALUES('https://firefox.test/','Firefox',3,1700000000000000)";
                c.ExecuteNonQuery();
            }
            var before=File.ReadAllBytes(source);
            Check(s.ImportHistory(workId,source)==1 && s.ImportHistory(workId,source)==0 &&
                before.SequenceEqual(File.ReadAllBytes(source)), (chrome?"Chromium":"Firefox")+" history import read-only, idempotent");
            var imported=s.GetHistory(workId,chrome?"chrome.test":"firefox.test").Single();
            Check(imported.LastVisited.ToUnixTimeMilliseconds()==1700000000000L && imported.VisitCount==(chrome?5:3), "source timestamps and counts preserved");
        }
        dlId=Guid.NewGuid();
        s.SaveDownload(dlId,workId,sentinel,"https://example.org/download","InProgress",1,null);
        s.SaveDownload(dlId,workId,sentinel,"https://example.org/download","InProgress",10,20);
        Check(s.GetDownloads(workId).Single().BytesReceived==10 && s.GetDownloads(spaceId).Count==0, "download metadata upsert and isolation");
        Check(s.GetDownloads(workId,query:Path.GetFileName(sentinel).ToUpperInvariant()).Single().Id==dlId, "download filename search case-insensitive");
        Check(s.GetDownloads(workId,query:"example.org/down").Single().Id==dlId, "download source search");
        Check(s.GetDownloads(workId,query:"%").Count==0 && s.GetDownloads(spaceId,query:"download").Count==0, "download query is literal and scoped to its Space");
    }

    using (var s = new BrowserStore(file))
    {
        var session=s.LoadSession();
        var work=session.Spaces[0];
        Check(session.SelectedSpaceId==workId && work.Id==workId && work.SelectedTabId==tabId && work.Preferences["block"]=="true", "selected Space/tab/order/prefs survive restart");
        Check(work.Tabs[0].Kind==TabKind.Pinned && work.Tabs[0].SavedUrl=="https://example.org/" && work.Tabs[1].Kind==TabKind.Favorite, "pinned/favorite tabs retain kinds and original URL");
        var prefs=s.LoadSettings();
        Check(prefs.HomeShortcuts.Select(i=>i.Title).SequenceEqual(new[]{"First","Independent"}) && s.GetBookmarks(workId,"shortcut.test").Count==0 && prefs.OnboardingComplete && prefs.SidebarRight && prefs.Language=="zh-CN", "global ordered shortcuts and onboarding independent of a Space’s library");
        prefs.HomeShortcuts.RemoveAt(0);s.SaveSettings(prefs);
        Check(s.LoadSettings().HomeShortcuts.Single().Title=="Independent" && s.GetBookmarks(workId,"example.org").Count==1,"remove global shortcut leaves Space bookmarks intact");
        Check(prefs.SearchEngine=="DuckDuckGo" && !prefs.ShowSidebar && prefs.SidebarWidth==332, "settings survive process reopen");
        Check(s.GetDownloads(workId).Single() is { State:"InProgress",TotalBytes:20 }, "opening another connection doesn't interrupt downloads");
        s.RecoverInterruptedDownloads();
        Check(s.GetDownloads(workId).Single() is { State:"Interrupted",TotalBytes:20 }, "profile startup recovers an unfinished download");
        s.RemoveHistory(workId,"https://parallel.test");
        s.RemoveBookmark(workId,"https://example.org");
        Check(s.GetHistory(workId,"parallel").Count==0 && s.GetBookmarks(workId,"example.org").Count==0, "single-row removal");
        session.Spaces.Remove(work);
        session.SelectedSpaceId=spaceId;
        s.SaveSession(session);
        Check(s.GetHistory(workId).Count==0 && s.GetBookmarks(workId).Count==0 && s.GetDownloads(workId).Count==0 && s.GetHistory(spaceId).Count==1, "deleting a Space atomically drops only its local metadata");
        s.RecordVisit(workId,"https://late.test/","late page completion");
        s.SaveDownload(dlId,workId,sentinel,"https://late.test/","Completed",20,20);
        Check(s.GetHistory(workId).Count==0 && s.GetDownloads(workId).Count==0,"closing events cannot re-create metadata for a deleted Space");
        s.ClearHistory(spaceId);
        Check(s.GetHistory(spaceId).Count==0 && s.GetBookmarks(spaceId).Count==1 && File.ReadAllText(sentinel)=="user download", "clear history never removes bookmarks or downloaded files");
    }

    using (var old = new SqliteConnection("Data Source="+file+";Pooling=False"))
    {
        old.Open();using var cmd=old.CreateCommand();
        cmd.CommandText="""PRAGMA user_version=1; DELETE FROM app WHERE key IN ('sessionRevision','settingsRevision'); UPDATE app SET value='{"SearchEngine":"Bing"}' WHERE key='settings'""";
        cmd.ExecuteNonQuery();
    }
    using (var v2=new BrowserStore(file))
    {
        var migrated=v2.LoadSettings();
        Check(migrated.SearchEngine=="Bing" && migrated.HomeShortcuts.Count==0 && !migrated.AgentEnabled && migrated.Language=="System" &&
            v2.LoadSession().Spaces.Single().Id==spaceId && v2.GetBookmarks(spaceId).Count==1,
            "v1 profile migrates without losing settings, Space data or library rows");
        var staleSession=v2.LoadSession(); var staleSettings=v2.LoadSettings();
        using (var writer=StartChild("write",file)) Check(ChildOk(writer),"second process can write canonical profile");
        var current=v2.LoadSession(); var added=current.Spaces.Single(e=>e.Name=="From second process");
        bool staleRejected=false;
        try { v2.SaveSession(staleSession); } catch (BrowserStateConflictException) { staleRejected=true; }
        Check(staleRejected && v2.LoadSession().SelectedSpaceId==added.Id && v2.LoadSession().Spaces.Count==2 &&
            v2.GetHistory(added.Id).Count==1 && v2.GetBookmarks(added.Id).Count==1,
            "stale process cannot delete a newer Space, its tab or cascading library records");
        staleSettings.Language="en";
        staleRejected=false;
        try { v2.SaveSettings(staleSettings); } catch (BrowserStateConflictException) { staleRejected=true; }
        Check(staleRejected && v2.LoadSettings().Theme=="Dark" && v2.LoadSettings().Language=="System",
            "stale settings cannot undo a committed update in another process");
        current.Spaces[0].Tabs.Add(new TabState { Url="https://fresh.test/" });
        v2.SaveSession(current);
        Check(v2.LoadSession().Spaces[0].Tabs.Count==1 && v2.LoadSession().Spaces[1].Tabs.Count==1, "fresh shared snapshot adds tabs without dropping the other window's tabs");
    }
    var tabsFile=Path.Combine(dir,"PinnedTabs.db");
    using (var importer = new BrowserStore(tabsFile))
    {
        var session = importer.LoadSession();
        var target = session.Spaces[0];
        var other = new SpaceState { Name="Another Space" };
        var kept = new TabState { Title="Kept",Url="https://sample.test/current",SavedUrl="https://sample.test/home",Kind=TabKind.Pinned };
        target.Tabs.Add(kept); target.SelectedTabId=kept.Id;
        session.Spaces.Add(other); importer.SaveSession(session);
        var source = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1><DL>
            <DT><A HREF="https://sample.test/current">Duplicate current</A>
            <DT><A HREF="https://sample.test/home">Duplicate original</A>
            <DT><A HREF="https://sample.test/new">New 1</A>
            <DT><A HREF="https://sample.test/new">Duplicate file row</A>
            <DT><A HREF="https://sample.test/New">New 2</A>
            <DT><A HREF="file:///do-not-open">Ignored local link</A>
            </DL>
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source));
        using (var injected = new SqliteConnection("Data Source="+tabsFile+";Pooling=False"))
        {
            injected.Open(); using var c=injected.CreateCommand();
            c.CommandText="CREATE TRIGGER fault BEFORE UPDATE ON spaces BEGIN SELECT RAISE(FAIL,'import test fault'); END;";
            c.ExecuteNonQuery();
            bool failed=false;
            try { importer.ImportPinnedTabs(session,target.Id,stream); } catch(SqliteException) { failed=true; }
            Check(failed && target.Tabs.SequenceEqual(new[]{kept}) && importer.LoadSession().Spaces[0].Tabs.Count==1,
                "pin import failure keeps both durable and live tab state intact");
            c.CommandText="DROP TRIGGER fault"; c.ExecuteNonQuery();
        }
        stream.Position=0;
        Check(importer.ImportPinnedTabs(session,target.Id,stream)==2 && target.Tabs.Count==3 &&
            target.Tabs.Skip(1).All(t=>t.Kind==TabKind.Pinned && t.Url==t.SavedUrl) &&
            target.Tabs.Skip(1).Select(t=>t.Title).SequenceEqual(new[]{"New 1","New 2"}),
            "import appends real pins in source order, deduping both current and original tab addresses");
        stream.Position=0;
        Check(importer.ImportPinnedTabs(session,target.Id,stream)==0 && target.SelectedTabId==kept.Id && other.Tabs.Count==0 &&
            importer.GetBookmarks(target.Id).Count==0 && importer.LoadSession().Spaces[0].Tabs.Count==3,
            "pin import is idempotent, persisted, scoped, and leaves selection and bookmark library untouched");
        stream.Position=0;
        Check(importer.ImportPinnedTabs(session,other.Id,stream)==4 && session.SelectedSpaceId==target.Id &&
            importer.LoadSession().Spaces[1].Tabs.Count==4,
            "separate Space can import the same addresses without sharing tabs");
        var stale=importer.LoadSession();
        using (var second=StartChild("write",tabsFile)) Check(ChildOk(second),"independent profile update before pin import");
        using var delayed=new MemoryStream(Encoding.UTF8.GetBytes("""<!DOCTYPE NETSCAPE-Bookmark-file-1><DT><A HREF="https://stale.test">Stale</A>"""));
        bool rejectedImport=false;
        try { importer.ImportPinnedTabs(stale,target.Id,delayed); } catch(BrowserStateConflictException) { rejectedImport=true; }
        Check(rejectedImport && stale.Spaces[0].Tabs.Count==3 && importer.LoadSession().Spaces.Count==3,
            "pin import cannot overwrite a newer snapshot or mutate an obsolete in-memory catalog");
    }
    var freshFile=Path.Combine(dir,"Concurrent.db");
    using (var first=StartChild("open",freshFile))
    using (var second=StartChild("open",freshFile))
        Check(ChildOk(first) && ChildOk(second),"both processes can open a new database without a schema-creation race");
    using (var db = new SqliteConnection("Data Source="+file+";Pooling=False")) { db.Open(); using var cmd=db.CreateCommand(); cmd.CommandText="PRAGMA user_version=999";cmd.ExecuteNonQuery(); }
    bool rejected=false;
    try { using var s = new BrowserStore(file); } catch(InvalidDataException) { rejected=true; }
    Check(rejected, "incompatible future schema not overwritten");
    Check(AddressBar.Resolve("example.org/path?q=1")?.AbsoluteUri=="https://example.org/path?q=1", "naked domain");
    Check(AddressBar.Resolve("localhost:4312/test")?.AbsoluteUri=="http://localhost:4312/test" && AddressBar.Resolve("[::1]:4312")?.Scheme=="http", "local servers including IPv6");
    Check(AddressBar.Resolve("https://例子.测试/a")?.IdnHost=="xn--fsqu00a.xn--0zwm56d", "IDN domain");
    Check(AddressBar.Resolve("猫 & dogs","DuckDuckGo")?.AbsoluteUri=="https://duckduckgo.com/?q=%E7%8C%AB%20%26%20dogs", "selected engine and URL escaping");
    Check(new[]{"javascript:alert(1)","file:///a", @"C:\example", @"\\host\share","https://me:secret@example.org","data:text/plain,hello", " "}.All(s=>AddressBar.Resolve(s)==null), "unsafe schemes and credential URLs never sent to search");
    var customSettings=new BrowserSettings {SearchEngine="Docs",CustomSearchEngines=[new("Docs","https://docs.example/search/{query}?mode=all")]};
    var scoped=new SpaceState();
    Check(AddressBar.Resolve("C# & .NET",customSettings,scoped)?.AbsoluteUri=="https://docs.example/search/C%23%20%26%20.NET?mode=all", "custom search template");
    scoped.Preferences[AddressBar.SpaceSearchEnginePreference]="Kagi";
    Check(AddressBar.Resolve("site:example.com docs",customSettings,scoped)?.Host=="kagi.com", "Space search override and typed search operators");
    scoped.Preferences[AddressBar.SpaceSearchEnginePreference]="Removed";
    Check(AddressBar.Resolve("hello",customSettings,scoped)?.Host=="docs.example", "removed override falls back to browser choice");
    Check(!AddressBar.TryValidateCustomEngine("Name","https://{query}.test/",out _) &&
          !AddressBar.TryValidateCustomEngine("Name","file:///tmp/{query}",out _) &&
          !AddressBar.TryValidateCustomEngine("Name","https://user:password@example.com?q={query}",out _) &&
          !AddressBar.TryValidateCustomEngine("Google","https://search.test/?q={query}",out _), "invalid or built-in shadowing search definitions rejected");
    var treeFile=Path.Combine(dir,"BookmarksTree.db");
    using (var treeStore=new BrowserStore(treeFile))
    {
        var treeSession=treeStore.LoadSession();
        var spaceA=treeSession.Spaces[0];
        var spaceB=new SpaceState{Name="Other Space"};
        treeSession.Spaces.Add(spaceB);
        treeStore.SaveSession(treeSession);

        var workFolder=treeStore.CreateBookmarkFolder(spaceA.Id,"Work");
        var docsFolder=treeStore.CreateBookmarkFolder(spaceA.Id,"Docs",workFolder.Id);
        var b1=treeStore.AddBookmarkNode(spaceA.Id,"https://alpha.test/","Alpha",docsFolder.Id,[1,2,3,4]);
        var b2=treeStore.AddBookmarkNode(spaceA.Id,"https://beta.test/","Beta");
        var b3=treeStore.AddBookmarkNode(spaceA.Id,"https://gamma.test/","Gamma");
        treeStore.AddBookmarkNode(spaceB.Id,"https://space-b.test/","Space B Only");

        Check(treeStore.GetBookmarkTree(spaceA.Id).Count==5 && treeStore.GetBookmarkTree(spaceB.Id).Count==1 &&
            treeStore.GetBookmarks(spaceA.Id).Count==3 && treeStore.GetBookmarks(spaceB.Id).Count==1,
            "hierarchical bookmark tree is shared with bookmark search and isolated per Space");
        Check(treeStore.GetBookmarkTree(spaceA.Id).Single(n=>n.Id==b1.Id).FaviconPng?.SequenceEqual(new byte[]{1,2,3,4})==true,
            "bookmark favicon bytes persist without network fetches");

        treeStore.SetBookmarkFolderExpanded(spaceA.Id,workFolder.Id,false);
        Check(!treeStore.GetBookmarkTree(spaceA.Id).Single(n=>n.Id==workFolder.Id).Expanded,
            "bookmark folder collapsed state persists");

        Check(treeStore.RenameBookmarkNode(spaceA.Id,docsFolder.Id,"Guides") &&
            treeStore.RenameBookmarkNode(spaceA.Id,b2.Id,"Beta Renamed","https://beta.test/v2") &&
            treeStore.GetBookmarkTree(spaceA.Id).Single(n=>n.Id==docsFolder.Id).Title=="Guides" &&
            treeStore.GetBookmarkTree(spaceA.Id).Single(n=>n.Id==b2.Id) is { Title:"Beta Renamed", Url:"https://beta.test/v2" },
            "bookmark folder rename and bookmark title/URL edit persist");

        Check(!treeStore.MoveBookmarkNode(spaceA.Id,workFolder.Id,docsFolder.Id,0) &&
            !treeStore.MoveBookmarkNode(spaceA.Id,workFolder.Id,workFolder.Id,0),
            "moving a folder into itself or a descendant is rejected");

        Check(treeStore.MoveBookmarkNodeRelative(spaceA.Id,b3.Id,null,workFolder.Id,insertAfter:false) &&
            treeStore.GetBookmarkTree(spaceA.Id).Where(n=>n.ParentId is null).Select(n=>n.Id).SequenceEqual(new[]{b3.Id,workFolder.Id,b2.Id}),
            "drag reordering updates sibling positions deterministically");

        Check(treeStore.MoveBookmarkNode(spaceA.Id,b2.Id,docsFolder.Id,0) &&
            treeStore.GetBookmarkTree(spaceA.Id).Where(n=>n.ParentId==docsFolder.Id).Select(n=>n.Id).SequenceEqual(new[]{b2.Id,b1.Id}),
            "moving a bookmark into a nested folder updates parent and order");

        Check(treeStore.RemoveBookmarkNode(spaceA.Id,workFolder.Id) &&
            treeStore.GetBookmarkTree(spaceA.Id).Select(n=>n.Id).SequenceEqual(new[]{b3.Id}),
            "deleting a folder cascades recursively to nested subfolders and bookmarks");

        treeSession.Spaces.Remove(spaceB);
        treeStore.SaveSession(treeSession);
        Check(treeStore.GetBookmarkTree(spaceB.Id).Count==0 && treeStore.GetBookmarkTree(spaceA.Id).Count==1,
            "deleting a Space cascades only its own bookmark tree");
    }
    Console.WriteLine($"{checks} checks passed");
}
finally {Directory.Delete(dir,true);}
