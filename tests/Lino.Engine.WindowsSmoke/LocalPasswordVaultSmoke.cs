using System.IO;
using System.Security.Cryptography;
using System.Text;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Privacy;
using Microsoft.Data.Sqlite;

namespace Lino.Engine.WindowsSmoke;

// Entirely synthetic records, no credentials from the Windows/Chromium profile.
internal static class LocalPasswordVaultSmoke
{
    internal const string Switch="--local-password-vault";
    internal static int Run()
    {
        try
        {
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
               Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
                throw new InvalidOperationException("Requires disposable hosted Windows.");
            CheckCsv();
            CheckCsvPaths();
            CheckDpapi();
            CheckManualEdit();
            CheckStore();
            return LocalPasswordVaultUiSmoke.Run();
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    static void Check(bool okay,string label)
    {
        if(!okay)throw new InvalidOperationException("FAIL "+label);
        Console.WriteLine("PASS "+label);
    }

    static void Reject(Action action,string label)
    {
        bool rejected=false;
        try {action();}
        catch(Exception error) when(error is FormatException or CryptographicException or IOException or InvalidOperationException)
        {rejected=true;}
        Check(rejected,label);
    }

    static void Expect<T>(Action action,string label) where T:Exception
    {
        bool rejected=false;
        try{action();}
        catch(T){rejected=true;}
        Check(rejected,label);
    }
    static void CheckCsv()
    {
        using var csv=new StringReader("\uFEFF\"name\",\"url\",\"username\",\"password\"\r\n"+
            "Example,https://example.invalid/login?session=not-retained,user,\"pass,with \"\"quote\"\"\nline\"\r\n"+
            "Other,http://localhost:8080/u,other,second\r\n");
        var rows=VaultCsv.Read(csv);
        Check(rows.Count==2 && rows[0].Origin=="https://example.invalid" && rows[0].Username=="user" &&
            rows[0].Password=="pass,with \"quote\"\nline" && rows[1].Origin=="http://localhost:8080",
            "CSV BOM, RFC-style quotes and multiline, origin and port normalization");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password\nfile:///a,user,secret")), "non-web scheme rejected");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password\nhttps://user@example.invalid,user,secret")), "URL userinfo rejected");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password\nhttps://example.invalid,user,\"invalid")), "unclosed quote rejected");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password\nhttps://example.invalid,user,\"a\"b")), "text after closing quote rejected");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password,password\nhttps://example.invalid,user,a,b")), "ambiguous headers rejected");
        Reject(()=>VaultCsv.Read(new StringReader("url,username,password\nhttps://example.invalid,user,"+new string('a',4097))), "oversized field rejected");
    }

    static void CheckCsvPaths()
    {
        Check(VaultCsv.IsOrdinaryPathPart(FileAttributes.Directory,directory:true) &&
            VaultCsv.IsOrdinaryPathPart(FileAttributes.Archive,directory:false) &&
            !VaultCsv.IsOrdinaryPathPart(FileAttributes.Directory|FileAttributes.ReparsePoint,directory:true) &&
            !VaultCsv.IsOrdinaryPathPart(FileAttributes.ReparsePoint,directory:false) &&
            !VaultCsv.IsOrdinaryPathPart(FileAttributes.Offline,directory:false),
            "ordinary path gate rejects directory junction, file link and offline data");
        var folder=Directory.CreateTempSubdirectory("Lino-vault-path-fixture-");
        try
        {
            string source=Path.Combine(folder.FullName,"source.csv"),link=Path.Combine(folder.FullName,"linked.csv");
            File.WriteAllText(source,"url,username,password\nhttps://path-fixture.invalid,user,pwd");
            Check(VaultCsv.Read(source).Count==1,"ordinary local CSV can be read");
            bool linked=false;
            try {File.CreateSymbolicLink(link,source);linked=true;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {Console.WriteLine("Hosted symlink creation unavailable; pure reparse attribute gate verified.");}
            if(linked)
            {
                try {Reject(()=>VaultCsv.Read(link),"actual synthetic file reparse point refused before CSV read");}
                finally {File.Delete(link);}
            }
        }
        finally {folder.Delete(recursive:true);}
    }
    static void CheckDpapi()
    {
        Guid space=Guid.NewGuid(),entry=Guid.NewGuid();
        string plain="fixture-only-credential-"+Guid.NewGuid().ToString("N")+"-漢字";
        byte[] bytes=VaultDpapi.Protect(plain,space,entry,secret:true);
        Check(VaultDpapi.Open(bytes,space,entry,secret:true)==plain,"actual Windows DPAPI CurrentUser roundtrip");
        Check(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(plain))<0 &&
              bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(plain))<0,"ciphertext contains no literal secret");
        Reject(()=>VaultDpapi.Open(bytes,Guid.NewGuid(),entry,secret:true),"cross-Space entropy rejected");
        Reject(()=>VaultDpapi.Open(bytes,space,Guid.NewGuid(),secret:true),"cross-entry entropy rejected");
        Reject(()=>VaultDpapi.Open(bytes,space,entry,secret:false),"cross-purpose entropy rejected");
        bytes[bytes.Length/2]^=0x01;
        Reject(()=>VaultDpapi.Open(bytes,space,entry,secret:true),"tampered DPAPI envelope rejected");
    }
    static void CheckManualEdit()
    {
        using var store=new BrowserStore(":memory:");
        var session=store.LoadSession();
        Guid first=session.Spaces[0].Id;
        var other=new SpaceState {Name="Separate manual fixture"};
        session.Spaces.Add(other);store.SaveSession(session);
        var a=new LocalPasswordVault(store,first);
        var b=new LocalPasswordVault(store,other.Id);
        var empty=a.BeginRecordEdit(null);
        Check(empty.Original==null && a.List().Count==0,"manual new-entry draft does not write");
        Expect<FormatException>(()=>a.SaveRecord(empty,"https://manual.invalid","user",""),"blank add-password rejected");
        Guid id=a.SaveRecord(empty,"https://manual.invalid/login?secret=discard","user","fixture-original");
        Check(a.List().Single().Origin=="https://manual.invalid" && a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-original",
            "manual add seals normalized origin and typed password");
        Expect<VaultDuplicateException>(()=>a.SaveRecord(a.BeginRecordEdit(null),"https://manual.invalid/other","user","different"),
            "manual duplicate rejects rather than replacing");
        Check(a.List().Count==1 && a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-original","duplicate leaves existing record untouched");
        Reject(()=>b.SaveRecord(a.BeginRecordEdit(id),"https://manual.invalid","user","wrong-space"),
            "manual edit cannot be retargeted to another Space");

        var old=a.BeginRecordEdit(id);
        byte[] oldSecret=store.ReadVaultSecret(first,a.List().Single(row=>row.Id==id).Version)!;
        var staleExport=a.PrepareExport();
        var folder=Directory.CreateTempSubdirectory("Lino-vault-edit-fixture-");
        try
        {
            string csv=Path.Combine(folder.FullName,"new.csv");
            File.WriteAllText(csv,"url,username,password\nhttps://new-fixture.invalid,new-user,new-secret");
            var staleImport=a.PrepareImport(csv);
            var staleAdd=a.BeginRecordEdit(null);
            Check(a.SaveRecord(old,"https://manual.invalid","renamed","")==id &&
                  store.ReadVaultSecret(first,a.List().Single(row=>row.Id==id).Version)!.AsSpan().SequenceEqual(oldSecret) &&
                  a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-original","metadata-only edit preserves exact old password ciphertext");
            Expect<BrowserStateConflictException>(()=>a.SaveRecord(old,"https://manual.invalid","stale-user","wrong"),
                "stale exact-record editor rejected even with same GUID");
            Expect<BrowserStateConflictException>(()=>a.ApplyImport(staleImport),"stale import refuses changed encrypted metadata with same IDs");
            string staleCsv=Path.Combine(folder.FullName,"stale.csv");
            Expect<BrowserStateConflictException>(()=>a.ExportPlainCsv(staleCsv,staleExport),"stale export refuses changed encrypted metadata");
            Check(!File.Exists(staleCsv),"stale export publishes nothing");
            Expect<BrowserStateConflictException>(()=>a.SaveRecord(staleAdd,"https://manual.invalid","renamed","duplicate"),
                "stale add cannot introduce another edited record identity");
            Guid second=a.SaveRecord(a.BeginRecordEdit(null),"https://another.invalid","another","fixture-second");
            Expect<VaultDuplicateException>(()=>a.SaveRecord(a.BeginRecordEdit(id),"https://another.invalid","another","wrong"),
                "edit rejects selecting another existing identity");
            Check(a.Reveal(a.List().Single(row=>row.Id==second))=="fixture-second" && a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-original",
                "duplicate edit preserves both records");

            var exact=a.BeginRecordEdit(id);
            var consent=a.List().Single(row=>row.Id==id);
            Expect<InvalidDataException>(()=>store.ReplaceVaultCiphertext(first,exact.PreviousMetadata,id,
                consent.Version.Ciphertext,VaultDpapi.Protect("changed-without-new-version",first,id,secret:true)),
                "store rejects replacing secret without resealing its metadata version");
            Check(a.SaveRecord(exact,"https://manual.invalid","renamed","fixture-replacement")==id &&
                a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-replacement" && !store.ReadVaultSecret(first,a.List().Single(row=>row.Id==id).Version)!.AsSpan().SequenceEqual(oldSecret),
                "explicit replacement updates selected protected password only");
            Expect<BrowserStateConflictException>(()=>a.Reveal(consent),"stale reveal rejects same-ID password-only edit");
            Expect<BrowserStateConflictException>(()=>a.Remove(consent),"stale delete rejects same-ID password-only edit");
            Expect<BrowserStateConflictException>(()=>a.BeginRecordEdit(id,consent),"stale visible row rejects opening an editor");
            Check(a.Reveal(a.List().Single(row=>row.Id==id))=="fixture-replacement",
                "rejected stale consent preserves current exact record");
            Check(b.List().Count==0 && a.Reveal(a.List().Single(row=>row.Id==second))=="fixture-second","another entry and Space remain untouched");
        }
        finally{folder.Delete(recursive:true);}
    }
    static void CheckStore()
    {
        var folder=Directory.CreateTempSubdirectory("Lino-local-vault-fixture-");
        try
        {
            string file=Path.Combine(folder.FullName,"store.db"), csv=Path.Combine(folder.FullName,"fixture.csv");
            string suffix=Guid.NewGuid().ToString("N");
            string secret="fixture-secret-"+suffix+",\"quoted\"\nline", username="fixture-user-"+suffix, origin="https://"+suffix+".invalid";
            string quoted="\""+secret.Replace("\"","\"\"")+"\"";
            File.WriteAllText(csv,"url,username,password\n"+origin+"/path,"+username+","+quoted+"\n"+
                origin+"/other,"+username+",duplicate\nhttps://other.invalid,second,another");
            Guid first,second,id;
            using (var store=new BrowserStore(file))
            {
                var session=store.LoadSession();
                first=session.Spaces[0].Id;
                var other=new SpaceState {Name="Another synthetic Space"};
                second=other.Id;
                session.Spaces.Add(other);store.SaveSession(session);
                var settings=store.LoadSettings();
                settings.RestoreSession=false;store.SaveSettings(settings);
                var a=new LocalPasswordVault(store,first);
                var b=new LocalPasswordVault(store,second);
                var plan=a.PrepareImport(csv);
                var stale=a.PrepareImport(csv);
                Check(plan.SealedEntries.Length==2 && plan.Skipped==1 && a.List().Count==0,
                    "preview creates encrypted plan only, duplicate target skipped");
                Check(a.ApplyImport(plan)==2 && a.List().Count==2 && b.List().Count==0,"atomic import into selected Space only");
                id=a.List().Single(row=>row.Origin==origin).Id;
                Check(a.Reveal(a.List().Single(row=>row.Id==id))==secret,"selected password revealed from protected store");
                Reject(()=>b.Reveal(a.List().Single(row=>row.Id==id)),"selected credential cannot be revealed in another Space");
                Reject(()=>a.ApplyImport(stale),"stale import plan does not overwrite existing credentials");
                Check(a.List().Count==2 && b.PrepareImport(csv).SealedEntries.Length==2,"duplicate detection is Space-local");
                Reject(()=>b.ApplyImport(plan),"prepared import cannot be retargeted");
                Expect<BrowserStateConflictException>(()=>store.RemoveVaultEntry(second,a.List().Single(row=>row.Id==id).Version),"another Space cannot delete selected credential");
                var duplicate=a.PrepareImport(csv);
                Check(duplicate.SealedEntries.Length==0 && duplicate.Skipped==3,"existing credentials are not overwritten");
                string otherCsv=Path.Combine(folder.FullName,"other.csv");
                File.WriteAllText(otherCsv,"url,username,password\nhttps://isolated-space.invalid,isolated-user,isolated-password");
                b.ApplyImport(b.PrepareImport(otherCsv));
                string export=Path.Combine(folder.FullName,"export.csv");
                var exportPlan=a.PrepareExport();
                Check(a.ExportPlainCsv(export,exportPlan)==2,"explicit export writes exactly the current Space");
                var imported=VaultCsv.Read(export);
                Check(imported.Count==2 && imported.Single(row=>row.Origin==origin).Password==secret &&
                    imported.All(row=>row.Origin!="https://isolated-space.invalid"),
                    "export round-trips quotes and newline exactly and excludes other Space");
                byte[] original=File.ReadAllBytes(export);
                Reject(()=>a.ExportPlainCsv(export,exportPlan),"existing CSV cannot be overwritten");
                Check(File.ReadAllBytes(export).AsSpan().SequenceEqual(original),"existing export unchanged");
                string wrong=Path.Combine(folder.FullName,"wrong.csv");
                Reject(()=>b.ExportPlainCsv(wrong,exportPlan),"confirmed export snapshot cannot be retargeted");
                Check(!File.Exists(wrong) && Directory.GetFiles(folder.FullName,".lino-vault-export-*.tmp").Length==0,
                    "rejected export does not publish a file or leave plaintext temp");
                string incomplete=Path.Combine(folder.FullName,"failed.csv");
                IEnumerable<VaultImportEntry> Broken()
                {
                    yield return new("https://synthetic.invalid","fake-user","fake-password");
                    throw new InvalidDataException("Synthetic export failure.");
                }
                bool lateRejected=false;
                try {VaultCsv.WriteAtomic(incomplete,Broken());}
                catch(InvalidDataException error) when(error.Message=="Synthetic export failure.") {lateRejected=true;}
                Check(lateRejected,"late export failure rejected after writing a row");
                Check(!File.Exists(incomplete) && Directory.GetFiles(folder.FullName,".lino-vault-export-*.tmp").Length==0,
                    "late export failure publishes no partial file and cleans temporary plaintext");
                string competing=Path.Combine(folder.FullName,"competing.csv");
                IEnumerable<VaultImportEntry> Competing()
                {
                    yield return new("https://synthetic.invalid","fake-user","fake-password");
                    File.WriteAllText(competing,"another writer's file");
                }
                Reject(()=>VaultCsv.WriteAtomic(competing,Competing()),"late competing destination refused");
                Check(File.ReadAllText(competing)=="another writer's file" &&
                    Directory.GetFiles(folder.FullName,".lino-vault-export-*.tmp").Length==0,
                    "atomic non-overwrite keeps late existing file untouched and cleans temp");
                foreach(string path in new[]{file,file+"-wal",file+"-shm"}.Where(File.Exists))
                {
                    using var raw=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var memory=new MemoryStream();raw.CopyTo(memory);byte[] bytes=memory.ToArray();
                    foreach(var text in new[]{secret,username,origin})
                    {
                        if(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text))>=0 ||
                           bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text))>=0)
                            throw new InvalidOperationException("Plain credential data in SQLite files.");
                    }
                }
                Console.WriteLine("PASS no literal username/origin/password in database, WAL or SHM");
            }
            using(var restored=new BrowserProfile(file))
            {
                Check(restored.Session.Spaces.Any(item=>item.Id==first) && restored.Session.Spaces.Any(item=>item.Id==second) &&
                    new LocalPasswordVault(restored.Store,first).Reveal(new LocalPasswordVault(restored.Store,first).List().Single(row=>row.Id==id))==secret,
                    "actual app profile restore with tab restore disabled preserves the exact Space vault");
            }
            using (var store=new BrowserStore(file))
            {
                var a=new LocalPasswordVault(store,first);
                Check(a.Reveal(a.List().Single(row=>row.Id==id))==secret,"restart keeps DPAPI-encrypted credential usable");
                var newSpace=new LocalPasswordVault(store,second);
                Check(newSpace.List().Count==1 && newSpace.List().Single().Origin=="https://isolated-space.invalid",
                    "separate Space retains only its own credential");
                Guid otherId=a.List().Single(row=>row.Id!=id).Id;
                Check(a.Remove(a.List().Single(row=>row.Id==otherId)) && a.List().Count==1,"explicit per-record deletion");
                var session=store.LoadSession();
                session.Spaces.RemoveAll(item=>item.Id==first);
                session.SelectedSpaceId=second;
                store.SaveSession(session);
                Check(store.ReadVaultMetadata(first).Count==0,
                    "durable Space deletion cascades its encrypted records");
            }
            using var rawDb=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            rawDb.Open();
            using var version=rawDb.CreateCommand();version.CommandText="PRAGMA user_version";
            Check(Convert.ToInt32(version.ExecuteScalar())==2,"optional vault table preserves profile schema version");
        }
        finally {folder.Delete(recursive:true);}
    }
}
