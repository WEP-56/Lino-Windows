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
        BrowserControlledExtensions.SetEnabled(source.Preferences, BrowserControlledExtensions.ImmersiveTranslatePackageId, true);
        BrowserControlledExtensions.SetEnabled(source.Preferences, new string('a',32), true);
        BrowserControlledExtensions.SetEnabled(source.Preferences, new string('b',32), true);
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
            copy.Preferences.OrderBy(e=>e.Key).SequenceEqual(source.Preferences.Where(e=>e.Key!=BrowserControlledExtensions.ImmersiveTranslatePreference && !e.Key.StartsWith(BrowserControlledExtensions.PackagePreferencePrefix,StringComparison.Ordinal)).OrderBy(e=>e.Key)),
            "new identity with name, icon, color and independent settings");
        Check(BrowserControlledExtensions.EnabledPackageIds(source.Preferences).Count==3 && !BrowserControlledExtensions.IsEnabled(copy.Preferences), "duplicate Space must not inherit any extension consent");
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

    using (var routeStore = new BrowserStore(Path.Combine(root,"route.db"))) {
        const string a="http://127.0.0.1:19701",b="http://127.0.0.1:19702";
        var session=routeStore.LoadSession();
        var space=session.Spaces.Single();
        var original=new TabState{Title="kept",Url="about:blank",Kind=TabKind.Pinned,SavedUrl="https://fixture.test/"};
        space.Tabs.Add(original);space.SelectedTabId=original.Id;
        space.Preferences[ProxyEndpoint.Preference]=a;
        space.Preferences[BrowserPrivacy.Ads]="false";
        routeStore.SaveSession(session);
        var settings=routeStore.LoadSettings();
        var draft=new Dictionary<string,string>(space.Preferences){[ProxyEndpoint.Preference]=b};
        var system=new Dictionary<string,string>(draft);
        system.Remove(ProxyEndpoint.Preference);
        bool invalid=false;
        try { routeStore.SaveFixedSpaceRoute(session,settings,space.Id,system); } catch (ArgumentException) { invalid=true; }
        Check(invalid && space.Preferences[ProxyEndpoint.Preference]==a,"fixed-route write rejects a system-route fallback");
        invalid=false;
        try {
            routeStore.SaveFixedSpaceRoute(session,settings,space.Id,new Dictionary<string,string>(draft){[BrowserPrivacy.Ads]="true"});
        } catch (ArgumentException) { invalid=true; }
        Check(invalid && space.Preferences[BrowserPrivacy.Ads]=="false","fixed-route write rejects unrelated settings edits");
        var external=routeStore.LoadSettings();
        external.SavedProxies.Add(new(Guid.NewGuid(),"External synthetic",b));
        routeStore.SaveSettings(external);
        bool conflict=false;
        try { routeStore.SaveFixedSpaceRoute(session,settings,space.Id,draft); } catch (BrowserStateConflictException) { conflict=true; }
        Check(conflict && space.Preferences[ProxyEndpoint.Preference]==a &&
            routeStore.LoadSession().Spaces.Single().Preferences[ProxyEndpoint.Preference]==a,
            "stale saved-proxy catalog revision leaves the live and durable binding unchanged");
        var stale=routeStore.LoadSession();
        settings=routeStore.LoadSettings();
        routeStore.SaveFixedSpaceRoute(session,settings,space.Id,draft);
        var persisted=routeStore.LoadSession().Spaces.Single();
        var restored=persisted.Tabs.Single();
        Check(space.Preferences[ProxyEndpoint.Preference]==b && persisted.Preferences[ProxyEndpoint.Preference]==b &&
            space.Tabs.Single()==original && persisted.SelectedTabId==original.Id && restored.Id==original.Id &&
            restored.Title==original.Title && restored.Url==original.Url && restored.SavedUrl==original.SavedUrl &&
            restored.Kind==original.Kind && persisted.Preferences[BrowserPrivacy.Ads]=="false",
            "route CAS publishes only the new binding and preserves the live tab and durable Space");
        conflict=false;
        try { routeStore.SaveFixedSpaceRoute(stale,settings,space.Id,draft); } catch (BrowserStateConflictException) { conflict=true; }
        Check(conflict && stale.Spaces.Single().Preferences[ProxyEndpoint.Preference]==a,
            "a stale browser-session revision cannot publish a new route");
    }

    string intentPath=Path.Combine(root,"managed-intent-cas.db");
    Guid intentId,unrelatedId,unknownId,tabId;
    const string markerPage="https://fixture.test/managed-intent";
    var route=new SavedProxyProfile(Guid.NewGuid(),"Owned synthetic route","http://127.0.0.1:19821");
    var otherRoute=new SavedProxyProfile(Guid.NewGuid(),"Different synthetic route","http://127.0.0.1:19822");
    using (var store = new BrowserStore(intentPath)) {
        var session=store.LoadSession();
        var chosen=session.Spaces.Single();
        chosen.Name="Named persistent fixture";
        chosen.Preferences[SavedProxyProfiles.Preference]=route.Id.ToString("D");
        chosen.Preferences[BrowserPrivacy.Ads]="false";
        var tab=new TabState { Url=markerPage, Title="Keep this tab", Kind=TabKind.Pinned, SavedUrl=markerPage };
        chosen.Tabs.Add(tab);chosen.SelectedTabId=tab.Id;
        intentId=chosen.Id;tabId=tab.Id;
        var other=new SpaceState { Name="Unrelated fixture",Preferences={ [SavedProxyProfiles.Preference]=otherRoute.Id.ToString() }};
        var unknown=new SpaceState { Name="Already reserved future fixture",
            Preferences={ [SavedProxyProfiles.Preference]=route.Id.ToString(), [ManagedSpaceIntent.Preference]="future-intent" }};
        unrelatedId=other.Id;unknownId=unknown.Id;
        var deleted=new SpaceState { Name="Deleted fixture",Preferences={ [SavedProxyProfiles.Preference]=route.Id.ToString() }};
        session.Spaces.AddRange([other,unknown,deleted]);
        store.SaveSession(session);
        store.RecordVisit(intentId,markerPage,"Retained history");
        var settings=store.LoadSettings();
        settings.SavedProxies.AddRange([route,otherRoute]);store.SaveSettings(settings);

        bool Rejects(Action attempt)
        {
            try { attempt();return false; }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or FormatException) { return true; }
        }
        bool Conflicts(Action attempt)
        {
            try { attempt();return false; }
            catch(BrowserStateConflictException) { return true; }
        }
        Check(Rejects(()=>store.ReserveManagedSpaceOnRestart(session,settings,intentId,otherRoute)) &&
            Rejects(()=>store.ReserveManagedSpaceOnRestart(session,settings,intentId,route with { Endpoint="https://127.0.0.1:19821" })) &&
            Rejects(()=>store.ReserveManagedSpaceOnRestart(session,settings,intentId,route with { Endpoint="http://fixture:dummy@127.0.0.1:19821" })),
            "reservation rejects the wrong bound ID, HTTPS, and even synthetic URL credentials");
        Check(Rejects(()=>store.ReserveManagedSpaceOnRestart(session,settings,unknownId,route)) &&
            store.LoadSession().Spaces.Single(space=>space.Id==unknownId).Preferences[ManagedSpaceIntent.Preference]=="future-intent",
            "an existing unknown marker stays reserved and is never overwritten");

        // A caller cannot fabricate an eligible live catalog if the durable
        // catalog at that same revision is absent or ambiguous.
        foreach (int count in new[]{0,2})
        {
            var durable=store.LoadSettings();
            durable.SavedProxies=Enumerable.Repeat(route,count).Append(otherRoute).ToList();
            store.SaveSettings(durable);
            durable.SavedProxies=[route,otherRoute];
            Check(Rejects(()=>store.ReserveManagedSpaceOnRestart(session,durable,intentId,route)) &&
                !ManagedSpaceIntent.ReservesOrdinaryRenderer(store.LoadSession().Spaces.Single(space=>space.Id==intentId).Preferences),
                $"reservation rejects {count} matching durable saved route records without writing intent");
        }
        settings=store.LoadSettings();settings.SavedProxies=[route,otherRoute];store.SaveSettings(settings);
        var staleCatalog=settings;
        settings=store.LoadSettings();
        settings.SavedProxies[0]=route with { Endpoint="http://127.0.0.1:19825" };
        store.SaveSettings(settings);
        Check(Conflicts(()=>store.ReserveManagedSpaceOnRestart(session,staleCatalog,intentId,route)),
            "reservation rejects a saved route changed by another settings revision");
        settings.SavedProxies[0]=route;store.SaveSettings(settings);

        var staleSession=store.LoadSession();
        session.Spaces.Remove(deleted);
        store.SaveSession(session);
        Check(Conflicts(()=>store.ReserveManagedSpaceOnRestart(staleSession,settings,deleted.Id,route)),
            "reservation rejects a Space deleted after the captured session revision");
        var oldBinding=store.LoadSession();
        chosen.Preferences[SavedProxyProfiles.Preference]=otherRoute.Id.ToString();
        store.SaveSession(session);
        Check(Conflicts(()=>store.ReserveManagedSpaceOnRestart(oldBinding,settings,intentId,route)),
            "reservation rejects a Space whose binding changed after the captured session revision");
        chosen.Preferences[SavedProxyProfiles.Preference]=route.Id.ToString("D");
        store.SaveSession(session);

        chosen.Preferences[FixedProxyExceptions.Preference]=FixedProxyExceptions.Bind(route.Endpoint,"owned.internal")!;
        Check(Rejects(()=>store.ReserveManagedSpaceOnRestart(session,settings,intentId,route)),
            "a Space with ordinary direct exceptions is not eligible for managed reserve");
        chosen.Preferences.Remove(FixedProxyExceptions.Preference);
        store.ReserveManagedSpaceOnRestart(session,settings,intentId,route);
        Check(!ManagedSpaceIntent.ReservesOrdinaryRenderer(chosen.Preferences) &&
            chosen.Tabs.Single()==tab && session.SelectedSpaceId==intentId &&
            Conflicts(()=>store.SaveSession(session)),
            "successful reservation leaves live objects untouched and their old CAS revision cannot erase it");
        var latest=store.LoadSession();
        Check(Rejects(()=>store.ReserveManagedSpaceOnRestart(latest,settings,intentId,route)),
            "a second reservation cannot overwrite the existing known marker");
    }
    using (var reopenedIntent=new BrowserStore(intentPath)) {
        var session=reopenedIntent.LoadSession();
        var chosen=session.Spaces.Single(space=>space.Id==intentId);
        var unrelated=session.Spaces.Single(space=>space.Id==unrelatedId);
        var unknown=session.Spaces.Single(space=>space.Id==unknownId);
        var persistedTab=chosen.Tabs.Single();
        string marker=chosen.Preferences[ManagedSpaceIntent.Preference];
        Check(marker==$"reserved-v2|{route.Id:N}|{route.Endpoint}" &&
            chosen.Preferences[SavedProxyProfiles.Preference]==route.Id.ToString("D") &&
            chosen.Preferences[BrowserPrivacy.Ads]=="false" && chosen.Preferences.Count==3 &&
            session.SelectedSpaceId==intentId && chosen.SelectedTabId==tabId && persistedTab.Id==tabId &&
            persistedTab.Url==markerPage && persistedTab.SavedUrl==markerPage && persistedTab.Kind==TabKind.Pinned &&
            reopenedIntent.GetHistory(intentId).Count==1 &&
            unrelated.Preferences.Single().Value==otherRoute.Id.ToString() &&
            unknown.Preferences[ManagedSpaceIntent.Preference]=="future-intent" &&
            reopenedIntent.LoadSettings().SavedProxies.SequenceEqual([route,otherRoute]),
            "restart loads only the frozen binding marker; route, tabs, history, other Spaces and settings remain unchanged");

        var reservedWithExceptions=new Dictionary<string,string>(chosen.Preferences)
        { [FixedProxyExceptions.Preference]=FixedProxyExceptions.Bind(route.Endpoint,"owned.internal")! };
        Check(ManagedSpaceIntent.ResolveExactSavedRoute(reservedWithExceptions,[route,otherRoute]) is null &&
            ManagedSpaceIntent.ReservesOrdinaryRenderer(reservedWithExceptions),
            "unexpected direct exceptions keep a durable managed binding held, never fall back");
        var liveCatalog=reopenedIntent.LoadSettings();
        Check(ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,liveCatalog.SavedProxies)==route &&
            ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,
                [route with { Name="Cosmetic rename",Endpoint="HTTP://127.0.0.1:19821" },otherRoute])?.Id==route.Id,
            "exact frozen canonical HTTP route resolves after reopen; cosmetic case/name changes do not alter its destination");
        Check(ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,[otherRoute])==null &&
            ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,[route,route,otherRoute])==null &&
            ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,
                [route with { Endpoint="http://fixture:dummy@127.0.0.1:19821" },otherRoute])==null,
            "missing, duplicated or invalid saved routes remain held without fallback");

        using (var external=new BrowserStore(intentPath)) {
            var expected=reopenedIntent.LoadSession();
            expected.SelectedSpaceId=unrelatedId;
            Check(reopenedIntent.ReadManagedStartupRoute(expected,liveCatalog,intentId)==route &&
                reopenedIntent.ReadManagedStartupRoute(expected,liveCatalog,intentId)==route &&
                expected.SelectedSpaceId==unrelatedId &&
                external.LoadSession().SelectedSpaceId==intentId &&
                reopenedIntent.ReadManagedStartupRoute(expected,liveCatalog,unknownId)==null &&
                reopenedIntent.ReadManagedStartupRoute(expected,liveCatalog,unrelatedId)==null,
                "coherent managed startup reads the requested exact route without changing either selection, and rejects unknown or absent intent");

            var externalSession=external.LoadSession();
            externalSession.Spaces.Single(space=>space.Id==unrelatedId).Icon="Changed externally";
            external.SaveSession(externalSession);
            Check(reopenedIntent.ReadManagedStartupRoute(expected,liveCatalog,intentId)==null &&
                reopenedIntent.ReadManagedStartupRoute(reopenedIntent.LoadSession(),liveCatalog,intentId)==route,
                "startup denies stale session revisions but a fresh read can still match the unaffected managed target");

            var externalSettings=external.LoadSettings();
            externalSettings.SavedProxies.Add(route);
            external.SaveSettings(externalSettings);
            var apparentlyUnique=reopenedIntent.LoadSettings();
            apparentlyUnique.SavedProxies.RemoveAt(apparentlyUnique.SavedProxies.Count-1);
            Check(reopenedIntent.ReadManagedStartupRoute(reopenedIntent.LoadSession(),apparentlyUnique,intentId)==null,
                "startup reads the real duplicate catalog and denies even a same-revision unique-looking snapshot");
            externalSettings.SavedProxies.RemoveAt(externalSettings.SavedProxies.Count-1);
            external.SaveSettings(externalSettings);
            liveCatalog=reopenedIntent.LoadSettings();
            externalSettings.SavedProxies[0]=route with { Endpoint="http://127.0.0.1:19829" };
            external.SaveSettings(externalSettings);
        }
        var durableCatalog=reopenedIntent.LoadSettings();
        var currentSession=reopenedIntent.LoadSession();
        var fabricatedCatalog=reopenedIntent.LoadSettings();
        fabricatedCatalog.SavedProxies[0]=route;
        Check(reopenedIntent.ReadManagedStartupRoute(currentSession,liveCatalog,intentId)==null &&
            reopenedIntent.ReadManagedStartupRoute(currentSession,durableCatalog,intentId)==null &&
            reopenedIntent.ReadManagedStartupRoute(currentSession,fabricatedCatalog,intentId)==null,
            "startup denies both stale and same-revision fabricated catalogs after the durable endpoint changes");
        Check(ManagedSpaceIntent.ResolveExactSavedRoute(chosen.Preferences,durableCatalog.SavedProxies)==null &&
            ManagedSpaceIntent.ReservesOrdinaryRenderer(chosen.Preferences) &&
            reopenedIntent.LoadSession().Spaces.Single(space=>space.Id==intentId).Preferences[ManagedSpaceIntent.Preference]==marker,
            "persisted replacement of the endpoint under the same ID fails closed and does not rewrite the frozen marker");

        var rebound=new Dictionary<string,string>(chosen.Preferences){[SavedProxyProfiles.Preference]=otherRoute.Id.ToString("N")};
        var inline=new Dictionary<string,string>(chosen.Preferences){[ProxyEndpoint.Preference]=route.Endpoint};
        Check(ManagedSpaceIntent.ResolveExactSavedRoute(rebound,[route,otherRoute])==null &&
            ManagedSpaceIntent.ResolveExactSavedRoute(inline,[route,otherRoute])==null &&
            ManagedSpaceIntent.ReservesOrdinaryRenderer(rebound) && ManagedSpaceIntent.ReservesOrdinaryRenderer(inline),
            "changed Space binding and an inline alternate are held, not accepted as managed");
        Check(new[] { ManagedSpaceIntent.ReservedV1,"future-intent","",marker+"|extra",
                    $"reserved-v2|{route.Id:N}|HTTP://127.0.0.1:19821" }.All(value=>
            {
                var prefs=new Dictionary<string,string>(chosen.Preferences){[ManagedSpaceIntent.Preference]=value};
                return ManagedSpaceIntent.ReservesOrdinaryRenderer(prefs) &&
                    ManagedSpaceIntent.ResolveExactSavedRoute(prefs,[route,otherRoute])==null;
            }),"legacy, unknown, empty and malformed marker values continue to block ordinary access without allowing managed startup");
    }

    using (var recovery=new BrowserStore(intentPath)) {
        var expected=recovery.LoadSession();
        var settings=recovery.LoadSettings();
        var known=expected.Spaces.Single(space=>space.Id==intentId);
        var unknown=expected.Spaces.Single(space=>space.Id==unknownId);
        string knownMarker=known.Preferences[ManagedSpaceIntent.Preference];

        bool Failure(Action action)
        {
            try { action();return false; }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or FormatException) { return true; }
        }
        bool Conflict(Action action)
        {
            try { action();return false; }
            catch(BrowserStateConflictException) { return true; }
        }
        Check(Failure(()=>recovery.DisableManagedSpaceOnRestart(expected,settings,unknownId,knownMarker,otherRoute)) &&
            Failure(()=>recovery.DisableManagedSpaceOnRestart(expected,settings,unrelatedId,null,otherRoute)) &&
            Failure(()=>recovery.DisableManagedSpaceOnRestart(expected,settings,intentId,knownMarker,otherRoute with { Endpoint="System" })),
            "disable rejects a mismatched capture, missing marker, and implicit System");
        unknown.Preferences[ManagedSpaceIntent.Preference]="fabricated-capture";
        Check(Failure(()=>recovery.DisableManagedSpaceOnRestart(expected,settings,unknownId,"fabricated-capture",otherRoute)) &&
            recovery.LoadSession().Spaces.Single(space=>space.Id==unknownId).Preferences[ManagedSpaceIntent.Preference]=="future-intent",
            "disable also checks exact raw marker on disk, not only a caller's live snapshot");
        unknown.Preferences[ManagedSpaceIntent.Preference]="future-intent";

        var newSettings=recovery.LoadSettings();newSettings.ShowSidebar=!newSettings.ShowSidebar;
        recovery.SaveSettings(newSettings);
        Check(Conflict(()=>recovery.DisableManagedSpaceOnRestart(expected,settings,intentId,knownMarker,otherRoute)),
            "disable requires the captured settings revision even if its chosen route still exists");
        var newSession=recovery.LoadSession();recovery.SaveSession(newSession);
        Check(Conflict(()=>recovery.DisableManagedSpaceOnRestart(expected,newSettings,intentId,knownMarker,otherRoute)),
            "disable requires the captured session revision");
        var ambiguous=recovery.LoadSettings();
        ambiguous.SavedProxies.Add(otherRoute);
        recovery.SaveSettings(ambiguous);
        Check(Failure(()=>recovery.DisableManagedSpaceOnRestart(newSession,ambiguous,intentId,knownMarker,otherRoute)),
            "disable refuses an ambiguous chosen saved fixed route");
        ambiguous.SavedProxies.RemoveAt(ambiguous.SavedProxies.Count-1);
        recovery.SaveSettings(ambiguous);

        var knownLive=newSession.Spaces.Single(space=>space.Id==intentId);
        recovery.DisableManagedSpaceOnRestart(newSession,ambiguous,intentId,knownMarker,otherRoute);
        Check(knownLive.Preferences[ManagedSpaceIntent.Preference]==knownMarker &&
            knownLive.Preferences[SavedProxyProfiles.Preference]==route.Id.ToString("D") &&
            Conflict(()=>recovery.SaveSession(newSession)),
            "disabling a known reservation does not publish a direct route into the current session");
        var unknownLive=recovery.LoadSession();
        var capturedUnknown=unknownLive.Spaces.Single(space=>space.Id==unknownId);
        var explicitOrdinary=ambiguous.SavedProxies.Single(record=>record.Id==route.Id);
        recovery.DisableManagedSpaceOnRestart(unknownLive,ambiguous,unknownId,capturedUnknown.Preferences[ManagedSpaceIntent.Preference],explicitOrdinary);
        Check(capturedUnknown.Preferences[ManagedSpaceIntent.Preference]=="future-intent" &&
            Conflict(()=>recovery.SaveSession(unknownLive)),
            "explicit exact clearance of an unknown marker also waits for restart");
    }
    using (var recovered=new BrowserStore(intentPath)) {
        var session=recovered.LoadSession();
        var settings=recovered.LoadSettings();
        var known=session.Spaces.Single(space=>space.Id==intentId);
        var unknown=session.Spaces.Single(space=>space.Id==unknownId);
        var unrelated=session.Spaces.Single(space=>space.Id==unrelatedId);
        Check(!ManagedSpaceIntent.ReservesOrdinaryRenderer(known.Preferences) &&
            !ManagedSpaceIntent.ReservesOrdinaryRenderer(unknown.Preferences) &&
            SavedProxyProfiles.Resolve(known.Preferences,settings.SavedProxies)==otherRoute.Endpoint &&
            SavedProxyProfiles.Resolve(unknown.Preferences,settings.SavedProxies)=="http://127.0.0.1:19829" &&
            known.Tabs.Single().Id==tabId && known.Preferences[BrowserPrivacy.Ads]=="false" &&
            recovered.GetHistory(intentId).Count==1 &&
            unrelated.Preferences.Single().Value==otherRoute.Id.ToString() &&
            session.SelectedSpaceId==intentId,
            "restart releases only the captured reservations onto their explicitly chosen fixed routes while retaining tabs and history");
    }

    string chainPath=Path.Combine(root,"Managed-v3.db");
    Guid chainSpace;
    var entry=new SavedProxyProfile(Guid.NewGuid(),"Entrypoint","http://127.0.0.1:20801");
    var exit=new SavedProxyProfile(Guid.NewGuid(),"Exit","http://127.0.0.1:20802");
    var chain=SavedHttpProxyChains.Create("Ordered fixture",entry,exit,[entry,exit],[]);
    bool RejectsV3(Action action)
    {
        try {action();return false;}
        catch(InvalidOperationException) {return true;}
    }
    bool ConflictsV3(Action action)
    {
        try {action();return false;}
        catch(BrowserStateConflictException) {return true;}
    }
    using(var v3=new BrowserStore(chainPath))
    {
        var session=v3.LoadSession();
        var settings=v3.LoadSettings();
        var chosen=session.Spaces.Single();
        chainSpace=chosen.Id;
        chosen.Preferences[SavedProxyProfiles.Preference]=exit.Id.ToString("D");
        v3.SaveSession(session);
        settings.SavedProxies=[entry,exit];
        settings.SavedHttpChains=[chain];
        v3.SaveSettings(settings);
        Check(RejectsV3(()=>v3.ReserveManagedHttpChainOnRestart(session,settings,chainSpace,chain)),
            "V3 only reserves a named pair whose entry is the exact ordinary saved binding");
        chosen.Preferences[SavedProxyProfiles.Preference]=entry.Id.ToString("D");
        chosen.Preferences[FixedProxyExceptions.Preference]="malformed still excluded";
        v3.SaveSession(session);
        Check(RejectsV3(()=>v3.ReserveManagedHttpChainOnRestart(session,settings,chainSpace,chain)),
            "ordinary direct exceptions are incompatible with V3");
        chosen.Preferences.Remove(FixedProxyExceptions.Preference);
        chosen.Preferences[BrowserTimeDisplay.Preference]="malformed still excluded";
        v3.SaveSession(session);
        Check(RejectsV3(()=>v3.ReserveManagedHttpChainOnRestart(session,settings,chainSpace,chain)),
            "ordinary explicit time zone state is incompatible with V3");
        chosen.Preferences.Remove(BrowserTimeDisplay.Preference);
        v3.SaveSession(session);

        var staleSession=v3.LoadSession();
        var staleSettings=v3.LoadSettings();
        using(var writer=new BrowserStore(chainPath))
        {
            var externalSettings=writer.LoadSettings();
            externalSettings.Theme="Dark";
            writer.SaveSettings(externalSettings);
            Check(ConflictsV3(()=>v3.ReserveManagedHttpChainOnRestart(session,staleSettings,chainSpace,chain)),
                "V3 reservation rejects a stale settings revision");
            var externalSession=writer.LoadSession();
            externalSession.Spaces.Single().Icon="new";
            writer.SaveSession(externalSession);
            Check(ConflictsV3(()=>v3.ReserveManagedHttpChainOnRestart(staleSession,writer.LoadSettings(),chainSpace,chain)),
                "V3 reservation rejects a stale session revision");
        }
        var live=v3.LoadSession();
        var catalog=v3.LoadSettings();
        v3.ReserveManagedHttpChainOnRestart(live,catalog,chainSpace,chain);
        Check(!ManagedSpaceIntent.ReservesOrdinaryRenderer(live.Spaces.Single().Preferences) &&
            ConflictsV3(()=>v3.SaveSession(live)),
            "V3 reservation remains restart-only and stale live state cannot erase it");
    }
    using(var v3=new BrowserStore(chainPath))
    {
        var session=v3.LoadSession();
        var settings=v3.LoadSettings();
        var prefs=session.Spaces.Single().Preferences;
        string marker=prefs[ManagedSpaceIntent.Preference];
        var plan=new ManagedStartupRoute(entry,exit);
        Check(marker==$"reserved-v3|{entry.Id:N}|{entry.Endpoint}|{exit.Id:N}|{exit.Endpoint}" &&
            v3.ReadManagedStartupRoute(session,settings,chainSpace) is null &&
            v3.ReadManagedStartupRoutePlan(session,settings,chainSpace) is null &&
            v3.ReadManagedStartupRoutePlan(session,settings,chainSpace,allowChain:true)==plan,
            "V3 freezes ordered IDs and canonical endpoints; existing V2 callers remain held");
        bool Held(IReadOnlyDictionary<string,string> changedPrefs,IReadOnlyList<SavedProxyProfile> nodes) =>
            ManagedSpaceIntent.ReservesOrdinaryRenderer(changedPrefs) &&
            ManagedSpaceIntent.ResolveExactStartupRoute(changedPrefs,nodes,allowChain:true) is null;
        Check(Held(prefs,[entry]) && Held(prefs,[exit]) &&
            Held(prefs,[entry,exit with { Id=Guid.NewGuid() }]) &&
            Held(prefs,[entry with { Id=Guid.NewGuid() },exit]) &&
            Held(prefs,[entry with {Endpoint="http://127.0.0.1:20803"},exit]) &&
            Held(prefs,[entry,exit with {Endpoint="http://127.0.0.1:20803"}]) &&
            Held(prefs,[entry,exit,exit]) &&
            Held(prefs,[entry,exit,exit with { Id=Guid.NewGuid() }]) &&
            Held(prefs,[entry,exit,entry with { Id=Guid.NewGuid() }]),
            "Deleting, duplicating, editing or recreating either hop leaves V3 held without dropping to a shorter route");
        Check(Held(new Dictionary<string,string>(prefs) { [SavedProxyProfiles.Preference]=exit.Id.ToString("D") },[entry,exit]) &&
            Held(new Dictionary<string,string>(prefs)
            { [ManagedSpaceIntent.Preference]=$"reserved-v3|{exit.Id:N}|{exit.Endpoint}|{entry.Id:N}|{entry.Endpoint}" },[entry,exit]) &&
            Held(new Dictionary<string,string>(prefs) { [FixedProxyExceptions.Preference]="damaged" },[entry,exit]) &&
            Held(new Dictionary<string,string>(prefs) { [BrowserTimeDisplay.Preference]="damaged" },[entry,exit]),
            "Swapped/unbound hops and ordinary route exceptions cannot activate a reserved V3 profile");
        using(var writer=new BrowserStore(chainPath))
        {
            var external=writer.LoadSettings();
            external.SavedHttpChains.Clear();
            writer.SaveSettings(external);
            Check(v3.ReadManagedStartupRoutePlan(session,settings,chainSpace,allowChain:true) is null &&
                v3.ReadManagedStartupRoutePlan(session,v3.LoadSettings(),chainSpace,allowChain:true)==plan,
                "Restarted V3 uses its frozen invocation, not the mutable named draft; stale revision still blocks");
            external.SavedProxies.Remove(exit);
            writer.SaveSettings(external);
            Check(v3.ReadManagedStartupRoutePlan(session,v3.LoadSettings(),chainSpace,allowChain:true) is null,
                "Durable missing second hop denies V3 after reload");
        }
        // Explicit recovery still binds the chosen ordinary route and cannot select System.
        v3.DisableManagedSpaceOnRestart(session,v3.LoadSettings(),chainSpace,marker,entry);
        var recovered=v3.LoadSession().Spaces.Single();
        Check(!ManagedSpaceIntent.ReservesOrdinaryRenderer(recovered.Preferences) &&
            SavedProxyProfiles.Resolve(recovered.Preferences,[entry])==entry.Endpoint,
            "V3 recovery preserves the Space and restores only the explicitly chosen fixed route");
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
