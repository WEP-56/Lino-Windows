using Lino.Core;
using Lino.Core.Privacy;

var root = Path.Combine(Path.GetTempPath(),"Lino-WindowSessions-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int tested=0;
void Check(bool value,string description){
    if(!value)throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {++tested}: {description}");
}
try {
    var path=Path.Combine(root,"browser.db");
    using(var store=new BrowserStore(path)){
        var model=store.LoadSession();
        var work=model.Spaces[0];
        var personal=new SpaceState{Name="Personal"};
        model.Spaces.Add(personal);
        var first=new TabState{Title="Mail",Url="https://example.org/mail"};
        var second=new TabState{Title="Docs",Url="https://example.org/docs"};
        var third=new TabState{Title="Read",Url="https://example.net/"};
        work.Tabs.AddRange([first,second]);work.SelectedTabId=first.Id;
        personal.Tabs.Add(third);
        var windows=new WindowSessions(model);
        var a=windows.Open(); windows.Focus(a);
        Check(windows.CanWrite(a,first.Id),"first focused renderer owns its tab content metadata");
        var b=windows.Open();
        Check(a!=b&&b.SpaceId==work.Id&&b.SelectedTab(work.Id)==first.Id,"new window starts from the last active catalog cursor");
        windows.Select(a,work.Id,second.Id);
        Check(b.SelectedTab(work.Id)==first.Id,"selecting a tab in A cannot change the visible tab in B");
        windows.Focus(b);
        windows.Select(b,personal.Id,third.Id);
        Check(a.SpaceId==work.Id&&b.SpaceId==personal.Id,"normal windows have independent active Spaces");
        Check(model.SelectedSpaceId==personal.Id&&personal.SelectedTabId==third.Id,"last focused selection is projected for next launch");
        windows.Select(a,work.Id,first.Id);
        Check(model.SelectedSpaceId==personal.Id,"background selection never takes over startup projection");
        Check(windows.CanWrite(b,first.Id)&&!windows.CanWrite(a,first.Id),"background A cannot steal the old tab lease from B");
        windows.Select(b,work.Id,first.Id);
        Check(windows.CanWrite(b,first.Id)&&!windows.CanWrite(a,first.Id),"second browser can view the same tab and reject stale writeback by the first");
        windows.Close(b);
        Check(!windows.CanWrite(b,first.Id)&&windows.Foreground==null,"closing B releases only its renderer leases");
        Check(work.Tabs.Count==2&&personal.Tabs.Count==1,"closing a window never deletes shared tabs");
        windows.Focus(a);
        Check(windows.CanWrite(a,first.Id),"remaining window reacquires durable writeback only when focused");
        var c=windows.Open();
        Check(c.SelectedTab(work.Id)==first.Id,"new third window represents the exact same catalog tab ID");
        work.Tabs.Remove(first); windows.Reconcile();
        Check(a.SelectedTab(work.Id)==second.Id&&c.SelectedTab(work.Id)==second.Id,
            "removed shared tab reconciles in both live windows");
        Check(!windows.CanWrite(a,first.Id)&&!windows.CanWrite(c,first.Id),"revoked renderer cannot resurrect a removed tab");
        windows.Close(c);
        model.Spaces.Remove(work); windows.Reconcile();
        Check(a.SpaceId==personal.Id&&model.SelectedSpaceId==personal.Id,"removed Space selects an existing catalog Space");
        windows.Select(a,personal.Id,third.Id);
        store.SaveSession(model);
    }
    using(var store=new BrowserStore(path)){
        var reload=store.LoadSession();
        Check(reload.Spaces.Count==1&&reload.Spaces[0].Name=="Personal"&&reload.Spaces[0].Tabs.Count==1,"reload restores the durable catalog without duplicate rows");
        var w=new WindowSessions(reload).Open();
        Check(w.SelectedTab(w.SpaceId)==reload.Spaces[0].Tabs[0].Id,"reload restores last focused surviving tab");
        using var transient=new BrowserStore(":memory:");
        var ephemeral=transient.LoadSession();
        ephemeral.Spaces[0].Tabs.Add(new TabState{Url="https://ephemeral.example/"});
        transient.SaveSession(ephemeral);
        Check(store.LoadSession().Spaces[0].Tabs.Count==1,"a private memory store cannot alter normal profile data");
    }
    string heldPath=Path.Combine(root,"held.db");
    Guid heldId,savedId,alternateId;
    using (var store=new BrowserStore(heldPath)) {
        var model=store.LoadSession();
        var held=model.Spaces.Single();
        var saved=new TabState { Title="Held original",Url="https://fixture.test/held" };
        var alternate=new TabState { Title="Held alternate",Url="https://fixture.test/alternate" };
        held.Tabs.AddRange([saved,alternate]);held.SelectedTabId=saved.Id;
        heldId=held.Id;savedId=saved.Id;alternateId=alternate.Id;
        var normal=new SpaceState{Name="Ordinary"};
        var ordinary=new TabState { Title="Ordinary",Url="https://fixture.test/allowed" };
        normal.Tabs.Add(ordinary);
        model.Spaces.Add(normal);
        store.SaveSession(model);
        store.RecordVisit(heldId,saved.Url,saved.Title);

        var windows=new WindowSessions(model);
        var a=windows.Open();windows.Focus(a);
        Check(windows.CanWrite(a,savedId),"control: an ordinary tab's metadata writer is acquired before reservation");
        held.Preferences[ManagedSpaceIntent.Preference]="future-unknown-marker";
        Check(!windows.CanWrite(a,savedId),"a held Space immediately denies previously granted ordinary writeback");
        var b=windows.Open();
        windows.Select(a,heldId,alternateId);
        Check(a.SelectedTab(heldId)==alternateId && held.SelectedTabId==savedId && !windows.CanWrite(a,alternateId),
            "ordinary foreground selection stays local in a held Space and cannot claim its metadata writer");
        windows.Select(b,heldId,alternateId);
        windows.Focus(b);
        Check(held.SelectedTabId==savedId && !windows.CanWrite(b,alternateId),
            "a second ordinary window cannot claim or project a held tab after background selection and focus");
        windows.Select(b,normal.Id,ordinary.Id);
        windows.Reconcile();
        Check(held.SelectedTabId==savedId && normal.SelectedTabId==ordinary.Id && windows.CanWrite(b,ordinary.Id),
            "ordinary projection leaves all held selection intact while updating the unrelated Space");
        windows.Close(b);windows.Close(a);
        store.SaveSession(model);
    }
    using (var reopened=new BrowserStore(heldPath)) {
        var model=reopened.LoadSession();
        var held=model.Spaces.Single(space=>space.Id==heldId);
        Check(held.SelectedTabId==savedId && held.Tabs.Select(tab=>tab.Id).SequenceEqual([savedId,alternateId]) &&
            held.Tabs[0].Title=="Held original" && reopened.GetHistory(heldId).Count==1,
            "closing and restarting ordinary windows preserves held Space tabs, metadata, history, and the original durable selection");
    }
    var ownerModel=new BrowserSession();
    var ownedSpace=new SpaceState { Name="Synthetic managed owner",Preferences={ [ManagedSpaceIntent.Preference]="held-for-owner" }};
    var ownedFirst=new TabState { Title="First" };
    var ownedSecond=new TabState { Title="Second" };
    ownedSpace.Tabs.AddRange([ownedFirst,ownedSecond]);
    ownedSpace.SelectedTabId=ownedFirst.Id;
    var adjacentSpace=new SpaceState { Name="Unrelated",Tabs={ new TabState() }};
    ownerModel.Spaces.AddRange([ownedSpace,adjacentSpace]);
    ownerModel.SelectedSpaceId=ownedSpace.Id;
    var owners=new WindowSessions(ownerModel);
    var managed=owners.Open();var ordinaryPeer=owners.Open();
    Check(owners.TryOwnHeldSpace(managed,ownedSpace.Id) && !owners.TryOwnHeldSpace(ordinaryPeer,ownedSpace.Id),
        "only one cursor may own the exact held Space, without granting renderer admission by itself");
    owners.Focus(managed);
    owners.Select(managed,ownedSpace.Id,ownedSecond.Id);
    owners.Select(managed,adjacentSpace.Id,adjacentSpace.Tabs[0].Id);
    Check(managed.SpaceId==ownedSpace.Id && ownedSpace.SelectedTabId==ownedSecond.Id &&
        adjacentSpace.SelectedTabId==null && owners.CanWrite(managed,ownedSecond.Id) &&
        !owners.CanWrite(managed,adjacentSpace.Tabs[0].Id),
        "managed owner may project and write only its exact held Space");
    owners.Focus(ordinaryPeer);
    owners.Select(ordinaryPeer,ownedSpace.Id,ownedFirst.Id);
    Check(!owners.CanWrite(ordinaryPeer,ownedFirst.Id) && ownedSpace.SelectedTabId==ownedSecond.Id,
        "an ordinary cursor cannot replace a live managed owner's saved selection or gain its writer");
    owners.Close(managed);
    Check(!owners.OwnsHeldSpace(managed,ownedSpace.Id) &&
        !owners.CanWrite(ordinaryPeer,ownedFirst.Id) && ownedSpace.SelectedTabId==ownedSecond.Id,
        "closing the owner releases in-memory ownership and leaves the ordinary Space held");
    Console.WriteLine($"{tested} window session checks passed.");
} finally{Directory.Delete(root,true);}
