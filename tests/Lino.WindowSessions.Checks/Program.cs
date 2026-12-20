using Lino.Core;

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
    Console.WriteLine($"{tested} window session checks passed.");
} finally{Directory.Delete(root,true);}
