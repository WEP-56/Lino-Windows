using Lino.Core;
using Lino.Core.Privacy;

internal static class ProxySourceCatalogChecks
{
    internal static int Run()
    {
        int count=0;
        void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);count++;}
        using var store=new BrowserStore(":memory:");
        var original=store.LoadProxySubscriptionSources();
        Need(original.Revision==0 && original.Sources.Count==0,"Older empty database does not initialize a clean source catalog.");
        var state=store.LoadSession();
        var space=state.Spaces.Single();
        var prefs=new Dictionary<string,string>(space.Preferences);
        var settings=store.LoadSettings();
        var route=SavedProxyProfiles.Create("Owned existing route","http://owned-existing.invalid:8080",[]);
        settings.SavedProxies.Add(route);
        store.SaveSettings(settings);
        var one=new ProxySubscriptionSource(Guid.NewGuid(),"Visible source",Convert.ToBase64String(new byte[]{1,2,3,4}));
        var saved=store.SaveProxySubscriptionSources(original,[one]);
        Need(saved.Revision==1 && store.LoadProxySubscriptionSources().Sources.SequenceEqual([one]),"Source catalog CAS roundtrip failed.");
        bool stale=false;
        try {store.SaveProxySubscriptionSources(original,[]);}catch(BrowserStateConflictException){stale=true;}
        Need(stale && store.LoadProxySubscriptionSources().Sources.SequenceEqual([one]),"A stale source draft erased a newer source.");
        foreach(var rows in new IReadOnlyList<ProxySubscriptionSource>[]
        {
            [one,one],[one,one with {Id=Guid.NewGuid()}],[one with {Name=" https://example.com "}],
            [one with {ProtectedUrl="not-base64"}],[one with {ProtectedUrl=""}],[one with {Id=Guid.Empty}]
        })
        {
            bool rejected=false;
            try {store.SaveProxySubscriptionSources(saved,rows);}
            catch(FormatException){rejected=true;}
            Need(rejected && store.LoadProxySubscriptionSources().Sources.SequenceEqual([one]),"Invalid source metadata changed the catalog.");
        }
        var removed=store.SaveProxySubscriptionSources(saved,[]);
        Need(removed.Revision==2 && removed.Sources.Count==0,"Explicit source removal failed.");
        Need(store.LoadSettings().SavedProxies.SequenceEqual([route]) &&
            store.LoadSession().Spaces.Single().Preferences.SequenceEqual(prefs),"Source CRUD changed normal proxy catalog or Space route.");
        Console.WriteLine($"PASS {count} saved subscription source catalog CAS/validation assertions; no fetch or plain URL");
        return count;
    }
}
