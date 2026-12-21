using Microsoft.Data.Sqlite;

namespace Lino.Core;

// SQLite knows only GUID scopes and opaque DPAPI-protected envelopes. The
// Windows UI layer owns encryption, input validation and consent.
public sealed record VaultCipherMetadata(Guid Id,byte[] Ciphertext);
public sealed record VaultCipherEntry(Guid Id,byte[] Metadata,byte[] Secret);

public sealed partial class BrowserStore
{
    const int MaxVaultEntries=5000, MaxVaultCipherBytes=96*1024;

    // Additive table so older v2 ports can still open the profile; their
    // existing Space deletion transaction will also cascade these records.
    void EnsureLocalVault(SqliteTransaction? transaction=null) => Exec("""
        CREATE TABLE IF NOT EXISTS local_password_vault (
            space TEXT NOT NULL REFERENCES spaces(key) ON DELETE CASCADE,
            id TEXT NOT NULL,
            metadata BLOB NOT NULL CHECK (length(metadata) BETWEEN 1 AND 98304),
            secret BLOB NOT NULL CHECK (length(secret) BETWEEN 1 AND 98304),
            PRIMARY KEY(space,id)
        );
        """,transaction);

    public List<VaultCipherMetadata> ReadVaultMetadata(Guid space)
    {
        lock(gate)
        {
            EnsureLocalVault();
            var results=Rows("SELECT id,metadata FROM local_password_vault WHERE space=$space ORDER BY id LIMIT 5001",
                row=>new VaultCipherMetadata(Guid.Parse(row.GetString(0)),(byte[])row.GetValue(1)),null,("$space",Key(space)));
            if(results.Count>MaxVaultEntries)throw new InvalidDataException("Local vault exceeds its entry limit.");
            return results;
        }
    }

    // All entries and the observed ID set must still belong to the exact
    // selected Space. No partial imports or overwriting existing credentials.
    public void InsertVaultCiphertexts(Guid space,IReadOnlyCollection<Guid> expectedIds,IReadOnlyList<VaultCipherEntry> entries)
    {
        if(space==Guid.Empty || expectedIds.Count>MaxVaultEntries || entries.Count>MaxVaultEntries ||
            expectedIds.Count+entries.Count>MaxVaultEntries || entries.Any(x=>x.Id==Guid.Empty ||
                x.Metadata.Length is <=0 or >MaxVaultCipherBytes || x.Secret.Length is <=0 or >MaxVaultCipherBytes) ||
            expectedIds.Concat(entries.Select(x=>x.Id)).Distinct().Count()!=expectedIds.Count+entries.Count)
            throw new InvalidDataException("Invalid or oversized local vault import.");

        lock(gate)
        {
            using var transaction=db.BeginTransaction();
            EnsureLocalVault(transaction);
            if(Scalar("SELECT 1 FROM spaces WHERE key=$space",transaction,("$space",Key(space))) is null)
                throw new BrowserStateConflictException();
            var liveIds=Rows("SELECT id FROM local_password_vault WHERE space=$space",
                row=>Guid.Parse(row.GetString(0)),transaction,("$space",Key(space))).ToHashSet();
            if(!liveIds.SetEquals(expectedIds))throw new BrowserStateConflictException();
            foreach (var entry in entries)
                Exec("INSERT INTO local_password_vault(space,id,metadata,secret) VALUES($space,$id,$metadata,$secret)",
                    transaction,("$space",Key(space)),("$id",Key(entry.Id)),("$metadata",entry.Metadata),("$secret",entry.Secret));
            transaction.Commit();
        }
    }

    public byte[]? ReadVaultSecret(Guid space,Guid id)
    {
        lock(gate)
        {
            EnsureLocalVault();
            return Scalar("SELECT secret FROM local_password_vault WHERE space=$space AND id=$id",null,
                ("$space",Key(space)),("$id",Key(id))) as byte[];
        }
    }

    public bool RemoveVaultEntry(Guid space,Guid id)
    {
        lock(gate)
        {
            EnsureLocalVault();
            using var command=Command("DELETE FROM local_password_vault WHERE space=$space AND id=$id",null,
                [("$space",Key(space)),("$id",Key(id))]);
            return command.ExecuteNonQuery()==1;
        }
    }
}
