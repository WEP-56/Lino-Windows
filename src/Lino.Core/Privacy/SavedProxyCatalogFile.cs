using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lino.Core.Privacy;

/// <summary>Versioned, display-only interchange for explicitly selected local node files.</summary>
public static class SavedProxyCatalogFile
{
    public const int MaxBytes=128*1024;
    private const string Format="lino.saved-proxies";
    private const int Version=1, MaxProfiles=100;
    private static readonly JsonSerializerOptions WriteOptions=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
        WriteIndented=true
    };

    public static byte[] Write(IReadOnlyList<SavedProxyProfile> profiles,bool includeNames=false,
        IReadOnlyList<SavedHttpProxyChain>? pairs=null)
    {
        // Reuse canonical endpoint, label and duplicate validation. IDs, Space
        // bindings and any non-endpoint profile settings are deliberately absent.
        _=SavedProxyProfiles.ExportText(profiles,includeNames);
        var rows=profiles.Select(profile=>new Row(ProxyEndpoint.Normalize(profile.Endpoint),
            includeNames?profile.Name.Trim():null)).ToArray();
        Pair[]? routes=null;
        if(pairs is {Count:>0})
        {
            if(pairs.Count>SavedHttpProxyChains.Limit) throw Invalid();
            routes=pairs.Select(pair=>pair is not null &&
                SavedHttpProxyChains.TryResolve(pair,profiles,pairs,out _,out _)
                ?new Pair(pair.Name,pair.First.Endpoint,pair.Second.Endpoint)
                :throw Invalid()).ToArray();
        }
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(new Bundle(Format,routes is null?Version:2,rows,routes),WriteOptions);
        return data.Length<=MaxBytes?data:throw new FormatException("The local proxy catalog is too large.");
    }

    public static (IReadOnlyList<SavedProxyProfile> Profiles,int Unsupported,int Duplicates,
        IReadOnlyList<SavedHttpProxyChain> Pairs,int SkippedPairs) Read(Stream input,
        IReadOnlyList<SavedProxyProfile> existing,IReadOnlyList<SavedHttpProxyChain>? existingPairs=null)
    {
        byte[] bytes=new byte[MaxBytes+1];
        int read=input.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        if(read>MaxBytes) throw Invalid();
        int start=bytes.AsSpan(0,read).StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
        try
        {
            using var doc=JsonDocument.Parse(bytes.AsMemory(start,read-start),new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object ||
                !root.TryGetProperty("format",out var format) || format.ValueKind!=JsonValueKind.String ||
                format.GetString()!=Format ||
                !root.TryGetProperty("version",out var version) || version.ValueKind!=JsonValueKind.Number ||
                !version.TryGetInt32(out int number) || number is not (Version or 2) ||
                root.EnumerateObject().Count()!=(number==Version?3:4) ||
                !root.TryGetProperty("proxies",out var rows) || rows.ValueKind!=JsonValueKind.Array ||
                rows.GetArrayLength()>MaxProfiles)
                throw Invalid();

            var lines=new List<string>();
            int unsupported=0;
            var sourceCounts=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var row in rows.EnumerateArray())
            {
                if(TryReadLine(row,out var line,out var endpoint))
                {
                    lines.Add(line);
                    sourceCounts[endpoint]=sourceCounts.GetValueOrDefault(endpoint)+1;
                }
                else unsupported++;
            }
            var profiles=SavedProxyProfiles.ParseImport(string.Concat(lines),existing);
            if(number==Version) return (profiles,unsupported,lines.Count-profiles.Count,[],0);
            if(!root.TryGetProperty("pairs",out var rawPairs) || rawPairs.ValueKind!=JsonValueKind.Array ||
                rawPairs.GetArrayLength()>SavedHttpProxyChains.Limit) throw Invalid();
            var catalog=existing.Concat(profiles).ToArray();
            var accepted=new List<SavedHttpProxyChain>();
            if(existingPairs is not null)
            {
                // Duplicate/missing identities in the destination invalidate mapping in Create.
                accepted.AddRange(existingPairs);
            }
            var added=new List<SavedHttpProxyChain>();
            int skipped=0;
            foreach(var row in rawPairs.EnumerateArray())
            {
                if(TryReadPair(row,catalog,sourceCounts,accepted,out var pair))
                {
                    accepted.Add(pair);
                    added.Add(pair);
                }
                else skipped++;
            }
            return (profiles,unsupported,lines.Count-profiles.Count,added,skipped);
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or FormatException)
        {
            // Parser errors and ignored source records never echo untrusted data.
            throw Invalid();
        }
    }

    private static bool TryReadPair(JsonElement row,IReadOnlyList<SavedProxyProfile> catalog,
        IReadOnlyDictionary<string,int> sourceCounts,IReadOnlyList<SavedHttpProxyChain> accepted,out SavedHttpProxyChain pair)
    {
        pair=null!;
        if(row.ValueKind!=JsonValueKind.Object || row.EnumerateObject().Count()!=3 ||
            !ReadString(row,"name",out var name) || !ReadString(row,"first",out var a) ||
            !ReadString(row,"second",out var b)) return false;
        try
        {
            a=ProxyEndpoint.Normalize(a);
            b=ProxyEndpoint.Normalize(b);
            if(sourceCounts.GetValueOrDefault(a)!=1 || sourceCounts.GetValueOrDefault(b)!=1) return false;
            SavedProxyProfile? Find(string endpoint)
            {
                foreach(var candidate in catalog)
                {
                    if(candidate is null) continue;
                    try {if(ProxyEndpoint.Normalize(candidate.Endpoint)==endpoint) return candidate;}
                    catch(FormatException) { }
                }
                return null;
            }
            if(Find(a) is not {} first || Find(b) is not {} second) return false;
            pair=SavedHttpProxyChains.Create(name,first,second,catalog,accepted);
            return true;
        }
        catch(FormatException) {return false;}
    }

    private static bool ReadString(JsonElement row,string key,out string value)
    {
        value="";
        if(!row.TryGetProperty(key,out var field) || field.ValueKind!=JsonValueKind.String) return false;
        value=field.GetString()!;
        return true;
    }

    private static bool TryReadLine(JsonElement row,out string line,out string canonical)
    {
        line=canonical="";
        if(row.ValueKind!=JsonValueKind.Object) return false;
        int fields=row.EnumerateObject().Count();
        bool hasName=row.TryGetProperty("name",out var name);
        if(fields!=(hasName?2:1) || !row.TryGetProperty("endpoint",out var endpoint) ||
            endpoint.ValueKind!=JsonValueKind.String || (hasName && name.ValueKind!=JsonValueKind.String))
            return false;
        try
        {
            canonical=ProxyEndpoint.Normalize(endpoint.GetString()!);
            line=SavedProxyProfiles.ExportText(
                [new SavedProxyProfile(Guid.Empty,hasName?name.GetString()!:"",canonical)],hasName);
            return true;
        }
        catch(Exception error) when(error is FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static FormatException Invalid()=>new("Expected a supported local Lino proxy catalog (v1/v2, up to 100 proxies and 50 pairs).");
    private sealed record Bundle(string Format,int Version,Row[] Proxies,Pair[]? Pairs);
    private sealed record Pair(string Name,string First,string Second);
    private sealed record Row(string Endpoint,string? Name);
}
