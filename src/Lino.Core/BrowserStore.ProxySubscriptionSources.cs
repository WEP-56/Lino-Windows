using System.Text.Json;
using Lino.Core.Privacy;

namespace Lino.Core;

public sealed partial class BrowserStore
{
    private const string SubscriptionSourcesKey="proxySubscriptionSources",SubscriptionSourcesRevision="proxySubscriptionSourcesRevision";

    public ProxySubscriptionSnapshot LoadProxySubscriptionSources()
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction(deferred:true);
            var json=(string?)Scalar("SELECT value FROM app WHERE key=$key",tx,("$key",SubscriptionSourcesKey));
            if(json is {Length:>3_000_000}) throw new InvalidDataException("Protected proxy subscription catalog is too large.");
            List<ProxySubscriptionSource> sources=json is null?[]:
                JsonSerializer.Deserialize<List<ProxySubscriptionSource>>(json)??throw new InvalidDataException("Invalid protected subscription catalog.");
            ProxySubscriptionSources.Validate(sources);
            var revision=ReadRevision(SubscriptionSourcesRevision,tx);
            tx.Commit();
            return new(revision,sources.AsReadOnly());
        }
    }

    // Independent app-key revision: changing a subscription source can never
    // implicitly activate/replace a saved route, Space, or managed reservation.
    public ProxySubscriptionSnapshot SaveProxySubscriptionSources(ProxySubscriptionSnapshot expected,
        IReadOnlyList<ProxySubscriptionSource> proposed)
    {
        var snapshot=proposed.ToArray();
        ProxySubscriptionSources.Validate(snapshot);
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            long revision=NextRevision(SubscriptionSourcesRevision,expected.Revision,tx);
            Put(SubscriptionSourcesKey,JsonSerializer.Serialize(snapshot),tx);
            tx.Commit();
            return new(revision,Array.AsReadOnly(snapshot));
        }
    }
}
