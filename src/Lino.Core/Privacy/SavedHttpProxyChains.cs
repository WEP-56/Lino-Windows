using System.Globalization;
using System.Net;
namespace Lino.Core.Privacy;

public sealed record SavedHttpProxyHop(Guid Id,string Endpoint);
public sealed record SavedHttpProxyChain(Guid Id,string Name,SavedHttpProxyHop First,SavedHttpProxyHop Second);

public static class SavedHttpProxyChains
{
    public const int Limit=50;

    public static SavedHttpProxyChain Create(string name,SavedProxyProfile first,SavedProxyProfile second,
        IReadOnlyList<SavedProxyProfile> catalog,IReadOnlyList<SavedHttpProxyChain> chains)
    {
        var chain=new SavedHttpProxyChain(Guid.NewGuid(),name.Trim(),
            new(first.Id,ProxyEndpoint.Normalize(first.Endpoint)),new(second.Id,ProxyEndpoint.Normalize(second.Endpoint)));
        if(chains.Count>=Limit || !TryResolve(chain,catalog,[..chains,chain],out _,out _))
            throw new FormatException("A unique name and two distinct, unambiguous saved HTTP proxies are required.");
        return chain;
    }

    public static bool TryResolve(SavedHttpProxyChain chain,IReadOnlyList<SavedProxyProfile> catalog,
        IReadOnlyList<SavedHttpProxyChain> chains,out SavedProxyProfile first,out SavedProxyProfile second)
    {
        first=second=null!;
        if(chain.Id==Guid.Empty || chain.Name is not {Length:>=1 and <=60} name || name!=name.Trim() ||
            name.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) ||
            chains.Count(c=>c is not null && c.Id==chain.Id)!=1 || !chains.Contains(chain) ||
            chains.Count(c=>c is not null && string.Equals(c.Name,name,StringComparison.OrdinalIgnoreCase))!=1 ||
            chains.Count(c=>c is not null && c.First==chain.First && c.Second==chain.Second)!=1) return false;
        return TryResolveFrozenHops(chain.First,chain.Second,catalog,out first,out second);
    }

    internal static bool TryResolveFrozenHops(SavedHttpProxyHop? entry,SavedHttpProxyHop? exit,
        IReadOnlyList<SavedProxyProfile> catalog,out SavedProxyProfile first,out SavedProxyProfile second)
    {
        first=second=null!;
        if(entry is null || exit is null || entry.Id==exit.Id || entry.Endpoint==exit.Endpoint) return false;
        var a=Find(entry,catalog);
        var b=Find(exit,catalog);
        if(a is null || b is null) return false;
        var firstAuthority=Authority(entry.Endpoint);
        var secondAuthority=Authority(exit.Endpoint);
        if(firstAuthority is null || secondAuthority is null || firstAuthority==secondAuthority) return false;
        first=a; second=b; return true;
    }

    private static (string Host,int Port)? Authority(string endpoint)
    {
        var uri=new Uri(endpoint,UriKind.Absolute);
        string host=uri.IdnHost.Trim('[',']');
        if(IPAddress.TryParse(host,out var ip))
        {
            if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
            if(ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return null;
            host=ip.ToString();
        }
        return (host,uri.Port);
    }

    private static SavedProxyProfile? Find(SavedHttpProxyHop hop,IReadOnlyList<SavedProxyProfile> catalog)
    {
        if(hop.Id==Guid.Empty || hop.Endpoint?.StartsWith("http://",StringComparison.Ordinal)!=true) return null;
        SavedProxyProfile? found=null;
        int endpoints=0;
        foreach(var row in catalog)
        {
            if(row is null) continue;
            string? endpoint=null;
            try {endpoint=ProxyEndpoint.Normalize(row.Endpoint);}
            catch(FormatException) { }
            if(endpoint==hop.Endpoint) endpoints++;
            if(row.Id!=hop.Id) continue;
            if(found is not null || endpoint!=hop.Endpoint) return null;
            found=row;
        }
        return endpoints==1?found:null;
    }
}
