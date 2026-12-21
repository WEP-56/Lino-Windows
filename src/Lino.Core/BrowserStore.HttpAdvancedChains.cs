using System.Text.Json;
using Lino.Core.Privacy;
using Microsoft.Data.Sqlite;

namespace Lino.Core;

public sealed partial class BrowserStore
{
    private const string HttpAdvancedChainsKey="httpAdvancedChains",HttpAdvancedChainsRevision="httpAdvancedChainsRevision";
    private HttpAdvancedChainSnapshot ReadHttpAdvancedChainRows(SqliteTransaction tx)
    {
        var json=(string?)Scalar("SELECT value FROM app WHERE key=$key",tx,("$key",HttpAdvancedChainsKey));
        if(json is {Length:>65_536})throw new InvalidDataException("Mixed chain catalog too large.");
        List<SavedHttpAdvancedChain> chains=json is null?[]:JsonSerializer.Deserialize<List<SavedHttpAdvancedChain>>(json)??throw new InvalidDataException("Invalid mixed chain catalog.");
        SavedHttpAdvancedChains.Validate(chains);
        return new(ReadRevision(HttpAdvancedChainsRevision,tx),chains.AsReadOnly());
    }
    public HttpAdvancedChainSnapshot LoadHttpAdvancedChains()
    {
        lock(gate){using var tx=db.BeginTransaction(deferred:true);var result=ReadHttpAdvancedChainRows(tx);tx.Commit();return result;}
    }
    public HttpAdvancedChainSnapshot SaveHttpAdvancedChains(HttpAdvancedChainSnapshot expected,IReadOnlyList<SavedHttpAdvancedChain> proposed)
    {
        var rows=proposed.ToArray();SavedHttpAdvancedChains.Validate(rows);
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            var settings=ReadSettingsRow(tx)??throw new BrowserStateConflictException();var nodes=ReadManagedProxyNodeRows(tx);
            if(rows.Any(chain=>!SavedHttpAdvancedChains.TryResolve(chain,settings.SavedProxies,nodes.Nodes,out _,out _)))
                throw new InvalidOperationException("A mixed proxy pair no longer resolves.");
            long revision=NextRevision(HttpAdvancedChainsRevision,expected.Revision,tx);
            Put(HttpAdvancedChainsKey,JsonSerializer.Serialize(rows),tx);tx.Commit();return new(revision,Array.AsReadOnly(rows));
        }
    }
}
