using System.Text.Json;
using Lino.Core.Privacy;

namespace Lino.Core;

public sealed partial class BrowserStore
{
    private const string ManagedProxyNodesKey="managedProxyNodes",ManagedProxyNodesRevision="managedProxyNodesRevision";

    public ManagedProxyNodeSnapshot LoadManagedProxyNodes()
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction(deferred:true);
            var json=(string?)Scalar("SELECT value FROM app WHERE key=$key",tx,("$key",ManagedProxyNodesKey));
            if(json is {Length:>9_000_000}) throw new InvalidDataException("Protected managed proxy catalog is too large.");
            List<SavedManagedProxyNode> nodes=json is null?[]:
                JsonSerializer.Deserialize<List<SavedManagedProxyNode>>(json)??throw new InvalidDataException("Invalid protected managed proxy catalog.");
            SavedManagedProxyNodes.Validate(nodes);
            var revision=ReadRevision(ManagedProxyNodesRevision,tx);
            if(revision<0) throw new InvalidDataException("Invalid managed proxy catalog revision.");
            tx.Commit();
            return new(revision,nodes.AsReadOnly());
        }
    }

    // Independent scope: never alters ordinary fixed endpoints, Space intent
    // or a live managed session. A stale protected-node draft is rejected.
    public ManagedProxyNodeSnapshot SaveManagedProxyNodes(ManagedProxyNodeSnapshot expected,
        IReadOnlyList<SavedManagedProxyNode> proposed)
    {
        var snapshot=proposed.ToArray();
        SavedManagedProxyNodes.Validate(snapshot);
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            long revision=NextRevision(ManagedProxyNodesRevision,expected.Revision,tx);
            Put(ManagedProxyNodesKey,JsonSerializer.Serialize(snapshot),tx);
            tx.Commit();
            return new(revision,Array.AsReadOnly(snapshot));
        }
    }
}
