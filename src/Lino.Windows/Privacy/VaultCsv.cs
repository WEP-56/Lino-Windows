using System.IO;
using System.Text;

namespace Lino.Windows.Privacy;

// Only an explicitly selected browser-export CSV is accepted. No profile scan,
// network fetch, formula interpretation or silent file migration.
internal sealed class VaultImportEntry(string origin,string username,string password)
{
    internal string Origin { get; }=origin;
    internal string Username { get; }=username;
    internal string Password { get; }=password;
    public override string ToString() => "(credential)";
}

internal static class VaultCsv
{
    internal const int MaxFileBytes=2*1024*1024;
    internal const int MaxRows=5000;
    const int MaxFieldChars=4096, MaxColumns=32;

    internal static List<VaultImportEntry> Read(string path)
    {
        path=OrdinaryCsvPath(path);
        if(!IsOrdinaryPathPart(File.GetAttributes(path),directory:false))
            throw new IOException("Select an ordinary local CSV file.");
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <=0 or >MaxFileBytes)
            throw Invalid();
        using var reader=new StreamReader(file,new UTF8Encoding(false,true),false,4096,leaveOpen:false);
        return Read(reader);
    }

    internal static List<VaultImportEntry> Read(TextReader reader)
    {
        using var rows=Rows(reader).GetEnumerator();
        if(!rows.MoveNext())throw Invalid();
        var headers=rows.Current;
        headers[0]=headers[0].TrimStart('\uFEFF');
        if(headers.Length>MaxColumns || headers.Any(h=>h.Length>64) ||
           headers.Select(h=>h.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=headers.Length)throw Invalid();
        int Find(string name)=>Array.FindIndex(headers,h=>h.Trim().Equals(name,StringComparison.OrdinalIgnoreCase));
        int url=Find("url"), username=Find("username"), password=Find("password");
        if(url<0 || username<0 || password<0)throw Invalid();

        List<VaultImportEntry> result=[];
        while(rows.MoveNext())
        {
            var row=rows.Current;
            if(row.Length==1 && row[0].Length==0)continue;
            if(result.Count>=MaxRows || row.Length!=headers.Length || !TryOrigin(row[url],out var origin) ||
               !ValidUsername(row[username]) || !ValidPassword(row[password]))
                throw Invalid();
            result.Add(new(origin!,row[username],row[password]));
        }
        if(result.Count==0)throw Invalid();
        return result;
    }

    internal static bool ValidUsername(string username) =>username.Length<=MaxFieldChars && !username.Any(char.IsControl);
    internal static bool ValidPassword(string password) =>password.Length is >0 and <=MaxFieldChars && !password.Contains('\0');
    internal static bool TryOrigin(string value,out string? origin)
    {
        origin=null;
        if(value.Length is <=0 or >2048 || value.Any(char.IsControl) ||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            string.IsNullOrEmpty(uri.Host)) return false;
        // This local vault uses web origins; queries, fragments and login paths
        // are not necessary for user lookup and may themselves contain secrets.
        string host=uri.HostNameType==UriHostNameType.IPv6
            ?"["+uri.IdnHost.Trim('[',']')+"]":uri.IdnHost.ToLowerInvariant();
        origin=uri.Scheme+"://"+host+(uri.IsDefaultPort?"":":"+uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return origin.Length<=2048;
    }

    static IEnumerable<string[]> Rows(TextReader reader)
    {
        var field=new StringBuilder();
        List<string> row=[];
        bool quoted=false, closedQuote=false;
        int total=0;
        if(reader.Peek()==0xFEFF){reader.Read();total++;}
        void Append(char c)
        {
            if(field.Length>=MaxFieldChars)throw Invalid();
            field.Append(c);
        }
        void AddField()
        {
            if(row.Count>=MaxColumns)throw Invalid();
            row.Add(field.ToString());field.Clear();closedQuote=false;
        }
        while(reader.Read() is var code && code>=0)
        {
            // Keep TextReader tests and any callers bounded independently of file metadata.
            if(++total>MaxFileBytes)throw Invalid();
            char c=(char)code;
            if(quoted)
            {
                if(c=='"')
                {
                    if(reader.Peek()=='"') {reader.Read();total++;Append('"');}
                    else {quoted=false;closedQuote=true;}
                }
                else Append(c);
                continue;
            }
            if(c==','){AddField();continue;}
            if(c is '\r' or '\n')
            {
                if(c=='\r' && reader.Peek()=='\n'){reader.Read();total++;}
                AddField();yield return row.ToArray();row.Clear();continue;
            }
            if(closedQuote)throw Invalid();
            if(c=='"')
            {
                if(field.Length!=0)throw Invalid();
                quoted=true;
            }
            else Append(c);
        }
        if(quoted)throw Invalid();
        if(row.Count!=0 || field.Length!=0 || closedQuote)
        {
            AddField();yield return row.ToArray();
        }
    }

    // Only called after the vault UI has explicitly confirmed plaintext export.
    // Keep the exact field contents for password-manager round trips. Quoting
    // does not prevent spreadsheet formulas; the UI warns not to open in a sheet.
    internal static int WriteAtomic(string path,IEnumerable<VaultImportEntry> records)
    {
        path=OrdinaryCsvPath(path);
        string folder=Path.GetDirectoryName(path)??throw new IOException("Select a local folder.");
        // Reject existing files, directories and even dangling reparse leaves
        // without following them through File.Exists.
        try
        {
            _=File.GetAttributes(path);
            throw new IOException("Select a new local CSV file.");
        }
        catch(FileNotFoundException) { }
        string temporary=Path.Combine(folder,$".lino-vault-export-{Guid.NewGuid():N}.tmp");
        bool created=false;
        try
        {
            int count;
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {
                created=true;
                using(var writer=new StreamWriter(output,new UTF8Encoding(false,true),4096,leaveOpen:true){NewLine="\r\n"})
                    count=Write(writer,records);
                output.Flush(flushToDisk:true);
            }
            File.Move(temporary,path,overwrite:false);
            created=false;
            return count;
        }
        finally
        {
            if(created)
            {
                try {File.Delete(temporary);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                {throw new IncompleteVaultExportException();}
            }
        }
    }

    static string OrdinaryCsvPath(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("Select an ordinary local CSV file.");
        path=Path.GetFullPath(path);
        if(Path.GetPathRoot(path) is not {Length:3} root || root[1]!=':' ||
            new DriveInfo(root).DriveType!=DriveType.Fixed ||
            !Path.GetExtension(path).Equals(".csv",StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':'))
            throw new IOException("Select an ordinary local CSV file.");

        string folder=Path.GetDirectoryName(path)??throw new IOException("Select a local folder.");
        // Walk root-to-leaf: don't inspect files below a junction/reparse
        // directory which might redirect to a remote or unexpected location.
        Stack<string> parents=new();
        for(DirectoryInfo? part=new(folder);part!=null;part=part.Parent)
            parents.Push(part.FullName);
        foreach(string parent in parents)
            if(!IsOrdinaryPathPart(File.GetAttributes(parent),directory:true))
                throw new IOException("Redirected local directory is not supported.");
        return path;
    }

    internal static bool IsOrdinaryPathPart(FileAttributes attributes,bool directory) =>
        (attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device))==0 &&
        ((attributes&FileAttributes.Directory)!=0)==directory;
    static int Write(TextWriter writer,IEnumerable<VaultImportEntry> records)
    {
        const string header="url,username,password";
        writer.WriteLine(header);
        var utf8=new UTF8Encoding(false,true);
        long bytes=header.Length+2;
        int count=0;
        foreach(var record in records)
        {
            string[] fields=[record.Origin,record.Username,record.Password];
            // Include double quotes, separators, escaping and CRLF in the
            // bound before writing this row. Our own importer accepts the result.
            bytes+=fields.Sum(field=>utf8.GetByteCount(field)+field.Count(c=>c=='"')+2)+4;
            if(++count>MaxRows || bytes>MaxFileBytes || fields.Any(field=>field.Length>MaxFieldChars))
                throw new InvalidDataException("Vault CSV exceeds the supported round-trip size limit.");
            for(int i=0;i<fields.Length;i++)
            {
                if(i!=0)writer.Write(',');
                writer.Write('"');
                foreach(char c in fields[i])
                {
                    if(c=='"')writer.Write('"');
                    writer.Write(c);
                }
                writer.Write('"');
            }
            writer.WriteLine();
        }
        if(count==0)throw new InvalidDataException("Nothing to export.");
        return count;
    }
    static FormatException Invalid() =>new("Select a supported UTF-8 password CSV with URL, username and password columns. Invalid or oversized records were not imported.");
}

internal sealed class IncompleteVaultExportException() : IOException("An incomplete export may remain in the chosen folder.");
