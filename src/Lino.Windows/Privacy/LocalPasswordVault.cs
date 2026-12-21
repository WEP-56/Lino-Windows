using System.IO;
using System.Text.Json;
using Lino.Core;

namespace Lino.Windows.Privacy;

internal sealed record VaultListing(Guid Id,string Origin,string Username,Guid Space,VaultCipherMetadata Version)
{
    public override string ToString() => "(local vault entry)";
}

// Prepared import and export plans contain only protected envelopes, not
// clear credentials. Edit drafts contain visible metadata only, never passwords.
internal sealed record VaultImportPlan(Guid Space,VaultCipherMetadata[] PreviousMetadata,VaultCipherEntry[] SealedEntries,int Skipped)
{
    public override string ToString() => "(protected import plan)";
}
internal sealed record VaultExportPlan(Guid Space,VaultCipherMetadata[] PreviousMetadata)
{
    public override string ToString() => "(protected export plan)";
}
internal sealed record VaultRecordDraft(Guid Space,VaultListing? Original,VaultCipherMetadata[] PreviousMetadata)
{
    public override string ToString() => "(credential editor draft)";
}
internal sealed class VaultDuplicateException() : InvalidOperationException("An entry already exists for this website and username.");

internal sealed class LocalPasswordVault(BrowserStore store,Guid space)
{
    sealed record Metadata(string Origin,string Username)
    {
        public override string ToString() => "(credential metadata)";
    }

    internal List<VaultListing> List() => Decode(store.ReadVaultMetadata(space));

    List<VaultListing> Decode(IEnumerable<VaultCipherMetadata> rows) =>
        rows.Select(ReadMetadata).OrderBy(row=>row.Origin,StringComparer.Ordinal)
            .ThenBy(row=>row.Username,StringComparer.Ordinal).ToList();

    VaultListing ReadMetadata(VaultCipherMetadata cipher)
    {
        var metadata=JsonSerializer.Deserialize<Metadata>(VaultDpapi.Open(cipher.Ciphertext,space,cipher.Id,secret:false))
            ?? throw new InvalidDataException("Invalid protected credential metadata.");
        if(string.IsNullOrEmpty(metadata.Origin) || metadata.Origin.Length>2048 ||
            metadata.Username is null || !VaultCsv.ValidUsername(metadata.Username))
            throw new InvalidDataException("Invalid protected credential metadata.");
        return new(cipher.Id,metadata.Origin,metadata.Username,space,cipher);
    }

    byte[] SealMetadata(Guid id,string origin,string username) =>
        VaultDpapi.Protect(JsonSerializer.Serialize(new Metadata(origin,username)),space,id,secret:false);

    internal VaultImportPlan PrepareImport(string filename)
    {
        var snapshot=store.ReadVaultMetadata(space).ToArray();
        var existing=Decode(snapshot);
        var identities=existing.Select(row=>(row.Origin,row.Username)).ToHashSet();
        var entries=VaultCsv.Read(filename);
        List<VaultCipherEntry> pending=[];
        int skipped=0;
        foreach(var row in entries)
        {
            if(!identities.Add((row.Origin,row.Username))){skipped++;continue;}
            if(existing.Count+pending.Count>=VaultCsv.MaxRows)throw new InvalidDataException("Local vault entry limit exceeded.");
            Guid id=Guid.NewGuid();
            pending.Add(new(id,SealMetadata(id,row.Origin,row.Username),
                VaultDpapi.Protect(row.Password,space,id,secret:true)));
        }
        // The source CSV remains user-owned; no automatic deletion or copy.
        entries.Clear();
        return new(space,snapshot,pending.ToArray(),skipped);
    }

    internal int ApplyImport(VaultImportPlan plan)
    {
        if(plan.Space!=space)throw new InvalidOperationException("The import belongs to a different Space.");
        store.InsertVaultCiphertexts(space,plan.PreviousMetadata,plan.SealedEntries);
        return plan.SealedEntries.Length;
    }

    // The editor receives only the exact selected record's origin and username;
    // the password remains an unopened ciphertext in SQLite.
    internal VaultRecordDraft BeginRecordEdit(Guid? id,VaultListing? selected=null)
    {
        var snapshot=store.ReadVaultMetadata(space).ToArray();
        VaultListing? original=id==null?null:(Decode(snapshot).SingleOrDefault(row=>row.Id==id)
            ??throw new InvalidOperationException("This credential is not in the selected Space."));
        if(selected!=null && (original==null || selected.Space!=space || selected.Id!=id ||
            !selected.Version.Ciphertext.AsSpan().SequenceEqual(original.Version.Ciphertext)))
            throw new BrowserStateConflictException();
        return new(space,original,snapshot);
    }

    internal Guid SaveRecord(VaultRecordDraft draft,string address,string username,string password)
    {
        if(draft.Space!=space)throw new InvalidOperationException("The editor belongs to a different Space.");
        if(!VaultCsv.TryOrigin(address,out string? origin) || !VaultCsv.ValidUsername(username) ||
            (draft.Original==null || password.Length!=0) && !VaultCsv.ValidPassword(password))
            throw new FormatException("Enter a valid HTTP(S) website, username and password.");

        var existing=Decode(draft.PreviousMetadata);
        if(existing.Any(row=>row.Id!=draft.Original?.Id && row.Origin==origin && row.Username==username))
            throw new VaultDuplicateException();
        Guid id=draft.Original?.Id??Guid.NewGuid();
        byte[] metadata=SealMetadata(id,origin!,username);
        if(draft.Original==null)
            store.InsertVaultCiphertexts(space,draft.PreviousMetadata,
                [new(id,metadata,VaultDpapi.Protect(password,space,id,secret:true))]);
        else
            store.ReplaceVaultCiphertext(space,draft.PreviousMetadata,id,metadata,
                password.Length==0?null:VaultDpapi.Protect(password,space,id,secret:true));
        return id;
    }

    internal string Reveal(VaultListing selected)
    {
        if(selected.Space!=space || selected.Id!=selected.Version.Id)throw new BrowserStateConflictException();
        byte[] ciphertext=store.ReadVaultSecret(space,selected.Version);
        return VaultDpapi.Open(ciphertext,space,selected.Id,secret:true);
    }

    internal VaultExportPlan PrepareExport() =>new(space,store.ReadVaultMetadata(space).ToArray());

    internal int ExportPlainCsv(string path,VaultExportPlan confirmed)
    {
        if(confirmed.Space!=space || confirmed.PreviousMetadata.Length==0)
            throw new BrowserStateConflictException();
        var protectedEntries=store.ReadVaultExportCiphertexts(space,confirmed.PreviousMetadata);
        // One password at a time, only after explicit plaintext confirmation.
        // The read transaction captures the exact confirmed record versions.
        return VaultCsv.WriteAtomic(path,protectedEntries.Select(entry=>
        {
            var metadata=ReadMetadata(new(entry.Id,entry.Metadata));
            return new VaultImportEntry(metadata.Origin,metadata.Username,VaultDpapi.Open(entry.Secret,space,entry.Id,secret:true));
        }));
    }

    internal bool Remove(VaultListing selected)
    {
        if(selected.Space!=space || selected.Id!=selected.Version.Id)throw new BrowserStateConflictException();
        return store.RemoveVaultEntry(space,selected.Version);
    }
}
