namespace Lino.Core.Privacy;

public sealed record SavedHttpAdvancedChain(Guid Id,string Name,Guid EntryId,Guid ExitId);
public sealed record HttpAdvancedChainSnapshot(long Revision,IReadOnlyList<SavedHttpAdvancedChain> Chains);

public static class SavedHttpAdvancedChains
{
    public const int MaxChains=32;
    public static void Validate(IReadOnlyList<SavedHttpAdvancedChain> chains)
    {
        if(chains.Count>MaxChains)throw new FormatException("Too many mixed proxy chains.");
        var ids=new HashSet<Guid>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var chain in chains)
            if(chain is null || chain.Id==Guid.Empty || chain.EntryId==Guid.Empty || chain.ExitId==Guid.Empty || chain.EntryId==chain.ExitId ||
               chain.Name is null || ProxySubscriptionSources.NormalizeName(chain.Name)!=chain.Name || !ids.Add(chain.Id) || !names.Add(chain.Name))
                throw new FormatException("Invalid named mixed proxy chain.");
    }
    public static bool TryResolve(SavedHttpAdvancedChain chain,IReadOnlyList<SavedProxyProfile> ordinary,
        IReadOnlyList<SavedManagedProxyNode> protectedNodes,out SavedProxyProfile entry,out SavedManagedProxyNode exit)
    {
        entry=null!;exit=null!;
        if(chain is null || chain.Id==Guid.Empty || chain.EntryId==chain.ExitId)return false;
        var a=ordinary.Where(node=>node.Id==chain.EntryId).Take(2).ToArray();
        var b=protectedNodes.Where(node=>node.Id==chain.ExitId).Take(2).ToArray();
        if(a.Length!=1 || b.Length!=1 || a[0].Name is null || a[0].Endpoint is null || b[0].Protocol!="Vless")return false;
        try
        {
            if(SavedProxyProfiles.Create(a[0].Name,a[0].Endpoint,[],a[0].Id)!=a[0] || !a[0].Endpoint.StartsWith("http://",StringComparison.Ordinal))return false;
            SavedManagedProxyNodes.Validate([b[0]]);
            var first=new Uri(a[0].Endpoint);var second=new Uri(b[0].Endpoint);
            if(first.Port==second.Port && StringComparer.OrdinalIgnoreCase.Equals(first.IdnHost,second.IdnHost))return false;
            entry=a[0];exit=b[0];return true;
        }
        catch(Exception error) when(error is ArgumentException or FormatException){return false;}
    }
}
