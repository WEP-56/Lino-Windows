using Lino.Core.Privacy;

namespace Lino.Core;

/// <summary>One durable catalog, with a separate selection in each live window.
/// Call on the profile's dispatcher; this type does not hold a database or a renderer.</summary>
public sealed class WindowSessions(BrowserSession session)
{
    private readonly HashSet<View> views = [];
    private readonly Dictionary<Guid,View> writers = [];
    private View? heldOwner;
    private Guid heldSpaceId;
    public View? Foreground { get; private set; }

    public sealed class View
    {
        internal View(BrowserSession snapshot)
        {
            SpaceId=snapshot.SelectedSpaceId;
            Tabs=snapshot.Spaces.ToDictionary(s=>s.Id,s=>s.SelectedTabId);
        }
        public Guid SpaceId { get; internal set; }
        internal Dictionary<Guid,Guid?> Tabs { get; }
        public Guid? SelectedTab(Guid spaceId)=>Tabs.GetValueOrDefault(spaceId);
    }

    public View Open()
    {
        var view=new View(session);
        views.Add(view);
        return view;
    }

    // In-memory ownership only. The host must have independently verified
    // the managed renderer before calling this method.
    public bool TryOwnHeldSpace(View view,Guid spaceId)
    {
        if (heldOwner!=null || !views.Contains(view) || view.SpaceId!=spaceId ||
            !session.Spaces.Any(space=>space.Id==spaceId && IsHeld(space))) return false;
        heldOwner=view;
        heldSpaceId=spaceId;
        ClaimCurrent(view);
        return true;
    }

    public bool OwnsHeldSpace(View view,Guid spaceId) =>
        heldOwner==view && heldSpaceId==spaceId &&
        session.Spaces.Any(space=>space.Id==spaceId && IsHeld(space));

    public void ReleaseHeldSpace(View view)
    {
        if (heldOwner!=view) return;
        heldOwner=null;
        heldSpaceId=Guid.Empty;
    }

    public void Focus(View view)
    {
        if(!views.Contains(view))return;
        Foreground=view;
        ProjectSelection(view);
        ClaimCurrent(view);
    }

    public void Select(View view, Guid spaceId, Guid? tabId)
    {
        if(!views.Contains(view) || (heldOwner==view && heldSpaceId!=spaceId))return;
        var space=session.Spaces.Single(s=>s.Id==spaceId);
        if(tabId is { } id && !space.Tabs.Any(t=>t.Id==id))
            throw new ArgumentException("The selected tab does not belong to this Space.",nameof(tabId));
        view.SpaceId=spaceId;
        view.Tabs[spaceId]=tabId;
        if(ReferenceEquals(Foreground,view)){ ProjectSelection(view);ClaimCurrent(view); }
        else if(tabId is { } newId && (!IsHeld(space) || OwnsHeldSpace(view,spaceId)) &&
            !writers.ContainsKey(newId)) writers[newId]=view;
    }

    // A renderer can report its own title/URL to its local window, but only this
    // lease may change the durable tab metadata used by other windows or restart.
    public bool CanWrite(View view, Guid tabId)
    {
        if (writers.GetValueOrDefault(tabId)!=view) return false;
        var space=session.Spaces.FirstOrDefault(item=>item.Tabs.Any(tab=>tab.Id==tabId));
        if (space is null) return false;
        if (heldOwner==view || IsHeld(space)) return OwnsHeldSpace(view,space.Id);
        return true;
    }

    public void Reconcile()
    {
        var current=session.Spaces.ToDictionary(s=>s.Id);
        var allTabs=current.Values.Where(space=>!IsHeld(space) ||
            (heldOwner is { } owner && OwnsHeldSpace(owner,space.Id))).SelectMany(s=>s.Tabs).Select(t=>t.Id).ToHashSet();
        foreach(var id in writers.Keys.Where(id=>!allTabs.Contains(id)).ToArray())writers.Remove(id);
        foreach(var view in views)
        {
            if(!current.ContainsKey(view.SpaceId))view.SpaceId=session.Spaces[0].Id;
            foreach(var id in view.Tabs.Keys.Where(id=>!current.ContainsKey(id)).ToArray())view.Tabs.Remove(id);
            foreach(var space in current.Values)
                if(view.Tabs.GetValueOrDefault(space.Id) is {} selected && !space.Tabs.Any(t=>t.Id==selected))
                    view.Tabs[space.Id]=space.Tabs.FirstOrDefault()?.Id;
        }
        if(Foreground is {} front){ProjectSelection(front);ClaimCurrent(front);}
        else
        {
            if(!current.ContainsKey(session.SelectedSpaceId))session.SelectedSpaceId=session.Spaces[0].Id;
            foreach(var s in session.Spaces)
                if(s.SelectedTabId is {} old && !s.Tabs.Any(t=>t.Id==old))s.SelectedTabId=s.Tabs.FirstOrDefault()?.Id;
        }
    }

    public void Close(View view)
    {
        if(!views.Remove(view))return;
        ReleaseHeldSpace(view);
        if(ReferenceEquals(Foreground,view))Foreground=null;
        foreach(var id in writers.Where(p=>ReferenceEquals(p.Value,view)).Select(p=>p.Key).ToArray())writers.Remove(id);
    }

    private void ClaimCurrent(View view)
    {
        if(view.SelectedTab(view.SpaceId) is {} id &&
            session.Spaces.Any(space=>space.Id==view.SpaceId && (!IsHeld(space) || OwnsHeldSpace(view,space.Id))))
            writers[id]=view;
    }

    private void ProjectSelection(View view)
    {
        session.SelectedSpaceId=view.SpaceId;
        // An ordinary window may still display a held Space's logical cursor,
        // but it must not replace the durable selection of that Space.
        foreach(var space in session.Spaces)
            if(heldOwner==view ? OwnsHeldSpace(view,space.Id) : !IsHeld(space))
                space.SelectedTabId=view.SelectedTab(space.Id);
    }

    private static bool IsHeld(SpaceState space)=>ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences);
}
