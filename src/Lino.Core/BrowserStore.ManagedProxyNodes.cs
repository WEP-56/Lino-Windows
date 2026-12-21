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
            var result=ReadManagedProxyNodeRows(tx);
            tx.Commit();
            return result;
        }
    }

    private ManagedProxyNodeSnapshot ReadManagedProxyNodeRows(Microsoft.Data.Sqlite.SqliteTransaction tx)
    {
        var json=(string?)Scalar("SELECT value FROM app WHERE key=$key",tx,("$key",ManagedProxyNodesKey));
        if(json is {Length:>9_000_000}) throw new InvalidDataException("Protected managed proxy catalog is too large.");
        List<SavedManagedProxyNode> nodes=json is null?[]:
            JsonSerializer.Deserialize<List<SavedManagedProxyNode>>(json)??throw new InvalidDataException("Invalid protected managed proxy catalog.");
        SavedManagedProxyNodes.Validate(nodes);
        var revision=ReadRevision(ManagedProxyNodesRevision,tx);
        if(revision<0) throw new InvalidDataException("Invalid managed proxy catalog revision.");
        return new(revision,nodes.AsReadOnly());
    }

    public void ReserveManagedAdvancedOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,
        Guid spaceId,ManagedProxyNodeSnapshot expectedCatalog,SavedManagedProxyNode selected)
    {
        string marker=ManagedSpaceIntent.EncodeAdvanced(selected);
        if(spaceId==Guid.Empty || !expectedCatalog.Nodes.Contains(selected)) throw new InvalidOperationException("An exact advanced node is required.");
        var expected=expectedSession.Spaces.SingleOrDefault(space=>space.Id==spaceId);
        if(expected is null || string.IsNullOrWhiteSpace(expected.Name) ||
           !ManagedSpaceIntent.CanReserveAdvanced(expected.Preferences,expectedSettings.SavedProxies))
            throw new InvalidOperationException("The Space is not eligible for an advanced reservation.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            if(!ManagedRevisionsMatch(expectedSession,expectedSettings,tx)) throw new BrowserStateConflictException();
            var current=ReadSpaceRow(spaceId,tx)??throw new BrowserStateConflictException();
            var settings=ReadSettingsRow(tx)??throw new BrowserStateConflictException();
            var catalog=ReadManagedProxyNodeRows(tx);
            if(current.Id!=spaceId || current.Name!=expected.Name ||
               !ManagedSpaceIntent.CanReserveAdvanced(current.Preferences,settings.SavedProxies) ||
               catalog.Revision!=expectedCatalog.Revision || !catalog.Nodes.Contains(selected)) throw new BrowserStateConflictException();
            current.Preferences.Add(ManagedSpaceIntent.Preference,marker);
            NextRevision(SessionRevision,expectedSession.Revision,tx);
            Exec("UPDATE spaces SET value=$value WHERE key=$id",tx,
                ("$value",JsonSerializer.Serialize(current)),("$id",Key(spaceId)));
            tx.Commit();
        }
    }

    public void ReserveManagedMixedOnRestart(BrowserSession expectedSession,BrowserSettings expectedSettings,Guid spaceId,
        HttpAdvancedChainSnapshot expectedChains,ManagedProxyNodeSnapshot expectedNodes,SavedHttpAdvancedChain chain)
    {
        if(!expectedChains.Chains.Contains(chain) || !SavedHttpAdvancedChains.TryResolve(chain,expectedSettings.SavedProxies,expectedNodes.Nodes,out var entry,out var exit))
            throw new InvalidOperationException("An exact named HTTP/VLESS pair is required.");
        string marker=ManagedSpaceIntent.EncodeMixed(chain,entry,exit);
        var expected=expectedSession.Spaces.SingleOrDefault(space=>space.Id==spaceId);
        if(expected is null || string.IsNullOrWhiteSpace(expected.Name)|| !ManagedSpaceIntent.CanReserveAdvanced(expected.Preferences,expectedSettings.SavedProxies))
            throw new InvalidOperationException("The Space is not eligible for the mixed reservation.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();if(!ManagedRevisionsMatch(expectedSession,expectedSettings,tx))throw new BrowserStateConflictException();
            var current=ReadSpaceRow(spaceId,tx)??throw new BrowserStateConflictException();var settings=ReadSettingsRow(tx)??throw new BrowserStateConflictException();
            var nodes=ReadManagedProxyNodeRows(tx);var chains=ReadHttpAdvancedChainRows(tx);
            if(current.Id!=spaceId || current.Name!=expected.Name || !ManagedSpaceIntent.CanReserveAdvanced(current.Preferences,settings.SavedProxies) ||
                nodes.Revision!=expectedNodes.Revision || chains.Revision!=expectedChains.Revision || !chains.Chains.Contains(chain) ||
                !SavedHttpAdvancedChains.TryResolve(chain,settings.SavedProxies,nodes.Nodes,out var first,out var second) || first!=entry || second!=exit)
                throw new BrowserStateConflictException();
            current.Preferences.Add(ManagedSpaceIntent.Preference,marker);NextRevision(SessionRevision,expectedSession.Revision,tx);
            Exec("UPDATE spaces SET value=$value WHERE key=$id",tx,("$value",JsonSerializer.Serialize(current)),("$id",Key(spaceId)));tx.Commit();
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
