namespace Lino.Windows.Agent;

// Dispatcher-owned and intentionally volatile. IDs shown to the user are not credentials.
internal sealed class LocalAgentGrants(Func<long>? now = null)
{
    internal sealed record Connection(int Id, Guid SpaceId, long ApprovedAt);
    private const int MaxConnections=8;
    private const long Duration=60*60*1000;
    private readonly Dictionary<Guid,Connection> granted=[];
    private int sequence;
    private long Now => now?.Invoke() ?? Environment.TickCount64;
    internal bool HasCapacity { get { Prune(); return granted.Count<MaxConnections; } }

    internal IReadOnlyList<Connection> List()
    {
        Prune();
        return granted.Values.OrderBy(entry=>entry.Id).ToArray();
    }

    internal Connection? Find(Guid claim)
    {
        Prune();
        return granted.GetValueOrDefault(claim);
    }

    internal bool Approve(Guid claim,Guid space)
    {
        Prune();
        if(claim==Guid.Empty || space==Guid.Empty || granted.Count>=MaxConnections || granted.ContainsKey(claim))return false;
        granted.Add(claim,new(++sequence,space,Now));
        return true;
    }

    internal bool Revoke(int id)
    {
        foreach(var entry in granted)
            if(entry.Value.Id==id)return granted.Remove(entry.Key);
        return false;
    }

    internal void RevokeAll() => granted.Clear();

    private void Prune()
    {
        long current=Now;
        foreach(var entry in granted.Where(entry=>current-entry.Value.ApprovedAt>=Duration).ToArray())
            granted.Remove(entry.Key);
    }
}
