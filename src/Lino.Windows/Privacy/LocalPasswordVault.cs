using System.IO;
using System.Text.Json;
using Lino.Core;

namespace Lino.Windows.Privacy;

internal sealed record VaultListing(Guid Id,string Origin,string Username)
{
    public override string ToString() => "(local vault entry)";
}

// The UI may keep this prepared plan across an explicit confirmation: it
// contains no plaintext passwords or usernames, only the sealed envelopes.
internal sealed record VaultImportPlan(Guid Space,Guid[] PreviousIds,VaultCipherEntry[] SealedEntries,int Skipped)
{
    public override string ToString() => "(protected import plan)";
}

internal sealed class LocalPasswordVault(BrowserStore store,Guid space)
{
    sealed record Metadata(string Origin,string Username)
    {
        public override string ToString() => "(credential metadata)";
    }

    internal List<VaultListing> List()
    {
        var rows=store.ReadVaultMetadata(space);
        return rows.Select(ReadMetadata).OrderBy(row=>row.Origin,StringComparer.Ordinal)
            .ThenBy(row=>row.Username,StringComparer.Ordinal).ToList();
    }

    VaultListing ReadMetadata(VaultCipherMetadata cipher)
    {
        var metadata=JsonSerializer.Deserialize<Metadata>(VaultDpapi.Open(cipher.Ciphertext,space,cipher.Id,secret:false))
            ?? throw new InvalidDataException("Invalid protected credential metadata.");
        if(string.IsNullOrEmpty(metadata.Origin) || metadata.Origin.Length>2048 ||
            metadata.Username is null || metadata.Username.Length>4096)
            throw new InvalidDataException("Invalid protected credential metadata.");
        return new(cipher.Id,metadata.Origin,metadata.Username);
    }

    internal VaultImportPlan PrepareImport(string filename)
    {
        List<VaultListing> existing=List();
        var identities=existing.Select(row=>(row.Origin,row.Username)).ToHashSet();
        var entries=VaultCsv.Read(filename);
        List<VaultCipherEntry> pending=[];
        int skipped=0;
        foreach(var row in entries)
        {
            if(!identities.Add((row.Origin,row.Username))){skipped++;continue;}
            if(existing.Count+pending.Count>=VaultCsv.MaxRows)throw new InvalidDataException("Local vault entry limit exceeded.");
            Guid id=Guid.NewGuid();
            pending.Add(new(id,VaultDpapi.Protect(JsonSerializer.Serialize(new Metadata(row.Origin,row.Username)),space,id,secret:false),
                VaultDpapi.Protect(row.Password,space,id,secret:true)));
        }
        // The source CSV remains user-owned; no automatic deletion or copy.
        entries.Clear();
        return new(space,existing.Select(row=>row.Id).ToArray(),pending.ToArray(),skipped);
    }

    internal int ApplyImport(VaultImportPlan plan)
    {
        if(plan.Space!=space)throw new InvalidOperationException("The import belongs to a different Space.");
        store.InsertVaultCiphertexts(space,plan.PreviousIds,plan.SealedEntries);
        return plan.SealedEntries.Length;
    }

    internal string Reveal(Guid id)
    {
        byte[] ciphertext=store.ReadVaultSecret(space,id)
            ?? throw new InvalidOperationException("This credential is not in the selected Space.");
        return VaultDpapi.Open(ciphertext,space,id,secret:true);
    }

    internal int ExportPlainCsv(string path,IReadOnlyCollection<Guid> confirmedIds)
    {
        var entries=List();
        if(entries.Count==0 || !entries.Select(row=>row.Id).ToHashSet().SetEquals(confirmedIds) ||
            entries.Count!=confirmedIds.Count)
            throw new BrowserStateConflictException();
        // One password at a time, only after the UI's explicit plaintext
        // export confirmation. No browser-profile scraping or clipboard use.
        return VaultCsv.WriteAtomic(path,entries.Select(entry=>
            new VaultImportEntry(entry.Origin,entry.Username,Reveal(entry.Id))));
    }

    internal bool Remove(Guid id) =>store.RemoveVaultEntry(space,id);
}
