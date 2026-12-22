namespace Lino.Core.Privacy;

// Call on a single profile dispatcher. Store no IP, credentials or provider
// body: only one bounded attempt/result per Space and currently used route.
// Switching to another route replaces the entry, including a failed attempt.
internal sealed class ProxyTimeZoneSessionCache
{
    private readonly Dictionary<Guid,(string Endpoint,Task<string> Attempt)> entries=[];
    internal string? TryGet(Guid spaceId,string endpoint) =>
        entries.TryGetValue(spaceId,out var value)&&value.Endpoint==endpoint&&value.Attempt.IsCompletedSuccessfully
            ?value.Attempt.Result:null;
    internal Task<string> Resolve(Guid spaceId,string endpoint,Func<string,Task<string>> probe)
    {
        if(entries.TryGetValue(spaceId,out var prior)&&prior.Endpoint==endpoint)return prior.Attempt;
        var attempt=probe(endpoint);
        entries[spaceId]=(endpoint,attempt);
        return attempt;
    }
}
