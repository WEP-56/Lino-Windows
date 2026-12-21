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

    List<VaultCipherMetadata> VaultMetadata(Guid space,SqliteTransaction? transaction)
    {
        var results=Rows("SELECT id,metadata FROM local_password_vault WHERE space=$space ORDER BY id LIMIT 5001",
            row=>new VaultCipherMetadata(Guid.Parse(row.GetString(0)),(byte[])row.GetValue(1)),transaction,("$space",Key(space)));
        if(results.Count>MaxVaultEntries)throw new InvalidDataException("Local vault exceeds its entry limit.");
        return results;
    }

    public List<VaultCipherMetadata> ReadVaultMetadata(Guid space)
    {
        lock(gate)
        {
            EnsureLocalVault();
            return VaultMetadata(space,null);
        }
    }

    static bool ValidVaultCipher(byte[] data) =>data.Length is >0 and <=MaxVaultCipherBytes;

    static void CheckVaultSnapshot(Guid space,IReadOnlyCollection<VaultCipherMetadata> snapshot)
    {
        if(space==Guid.Empty || snapshot.Count>MaxVaultEntries ||
            snapshot.Any(row=>row.Id==Guid.Empty || !ValidVaultCipher(row.Ciphertext)) ||
            snapshot.Select(row=>row.Id).Distinct().Count()!=snapshot.Count)
            throw new InvalidDataException("Invalid local vault snapshot.");
    }

    // Edits reseal the metadata even for password-only changes, so a full
    // encrypted-metadata comparison rejects stale plans, including edits with
    // unchanged IDs and duplicate identities introduced by another editor.
    void RequireVaultSnapshot(Guid space,IReadOnlyCollection<VaultCipherMetadata> expected,SqliteTransaction transaction)
    {
        if(Scalar("SELECT 1 FROM spaces WHERE key=$space",transaction,("$space",Key(space))) is null)
            throw new BrowserStateConflictException();
        var live=VaultMetadata(space,transaction);
        var prior=expected.ToDictionary(row=>row.Id,row=>row.Ciphertext);
        if(live.Count!=prior.Count || live.Any(row=>!prior.TryGetValue(row.Id,out var old) ||
            !row.Ciphertext.AsSpan().SequenceEqual(old)))
            throw new BrowserStateConflictException();
    }

    public void InsertVaultCiphertexts(Guid space,IReadOnlyCollection<VaultCipherMetadata> expected,IReadOnlyList<VaultCipherEntry> entries)
    {
        CheckVaultSnapshot(space,expected);
        if(entries.Count>MaxVaultEntries || expected.Count+entries.Count>MaxVaultEntries ||
            entries.Any(x=>x.Id==Guid.Empty || !ValidVaultCipher(x.Metadata) || !ValidVaultCipher(x.Secret)) ||
            expected.Select(row=>row.Id).Concat(entries.Select(x=>x.Id)).Distinct().Count()!=expected.Count+entries.Count)
            throw new InvalidDataException("Invalid or oversized local vault add/import.");

        lock(gate)
        {
            using var transaction=db.BeginTransaction();
            EnsureLocalVault(transaction);
            RequireVaultSnapshot(space,expected,transaction);
            foreach(var entry in entries)
                Exec("INSERT INTO local_password_vault(space,id,metadata,secret) VALUES($space,$id,$metadata,$secret)",
                    transaction,("$space",Key(space)),("$id",Key(entry.Id)),("$metadata",entry.Metadata),("$secret",entry.Secret));
            transaction.Commit();
        }
    }

    // Replaces one exact current record; null secret means retain the existing
    // encrypted password without reading it into this editor.
    public void ReplaceVaultCiphertext(Guid space,IReadOnlyCollection<VaultCipherMetadata> expected,
        Guid id,byte[] metadata,byte[]? secret)
    {
        CheckVaultSnapshot(space,expected);
        if(id==Guid.Empty || !expected.Any(row=>row.Id==id) || !ValidVaultCipher(metadata) ||
            expected.Any(row=>row.Id==id && row.Ciphertext.AsSpan().SequenceEqual(metadata)) ||
            secret!=null && !ValidVaultCipher(secret))
            throw new InvalidDataException("Invalid local vault edit.");
        lock(gate)
        {
            using var transaction=db.BeginTransaction();
            EnsureLocalVault(transaction);
            RequireVaultSnapshot(space,expected,transaction);
            using var update=Command("""
                UPDATE local_password_vault SET metadata=$metadata,secret=COALESCE($secret,secret)
                WHERE space=$space AND id=$id
                """,transaction,[("$space",Key(space)),("$id",Key(id)),("$metadata",metadata),("$secret",secret)]);
            if(update.ExecuteNonQuery()!=1)throw new BrowserStateConflictException();
            transaction.Commit();
        }
    }

    // Read the exact confirmed versions of this Space, under one SQLite read
    // transaction, for manually confirmed export. No cleartext is returned.
    public List<VaultCipherEntry> ReadVaultExportCiphertexts(Guid space,IReadOnlyCollection<VaultCipherMetadata> expected)
    {
        CheckVaultSnapshot(space,expected);
        lock(gate)
        {
            EnsureLocalVault();
            using var transaction=db.BeginTransaction(deferred:true);
            RequireVaultSnapshot(space,expected,transaction);
            var rows=Rows("SELECT id,metadata,secret FROM local_password_vault WHERE space=$space ORDER BY id",
                row=>new VaultCipherEntry(Guid.Parse(row.GetString(0)),(byte[])row.GetValue(1),(byte[])row.GetValue(2)),
                transaction,("$space",Key(space)));
            transaction.Commit();
            return rows;
        }
    }

    // A consent applies to one exact row version, not a reusable ID. The SQL
    // predicate compares the encrypted metadata atomically with read/delete.
    public byte[] ReadVaultSecret(Guid space,VaultCipherMetadata expected)
    {
        CheckVaultSnapshot(space,[expected]);
        lock(gate)
        {
            EnsureLocalVault();
            return Scalar("SELECT secret FROM local_password_vault WHERE space=$space AND id=$id AND metadata=$metadata",null,
                ("$space",Key(space)),("$id",Key(expected.Id)),("$metadata",expected.Ciphertext)) as byte[]
                ?? throw new BrowserStateConflictException();
        }
    }

    public bool RemoveVaultEntry(Guid space,VaultCipherMetadata expected)
    {
        CheckVaultSnapshot(space,[expected]);
        lock(gate)
        {
            EnsureLocalVault();
            using var command=Command("DELETE FROM local_password_vault WHERE space=$space AND id=$id AND metadata=$metadata",null,
                [("$space",Key(space)),("$id",Key(expected.Id)),("$metadata",expected.Ciphertext)]);
            if(command.ExecuteNonQuery()!=1)throw new BrowserStateConflictException();
            return true;
        }
    }
}
