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
               row[username].Any(char.IsControl) || row[password].Length==0 || row[password].Contains('\0'))
                throw Invalid();
            result.Add(new(origin!,row[username],row[password]));
        }
        if(result.Count==0)throw Invalid();
        return result;
    }

    static bool TryOrigin(string value,out string? origin)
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

    static FormatException Invalid() =>new("Select a supported UTF-8 password CSV with URL, username and password columns. Invalid or oversized records were not imported.");
}
