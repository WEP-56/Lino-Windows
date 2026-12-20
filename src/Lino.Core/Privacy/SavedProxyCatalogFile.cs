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

    public static byte[] Write(IReadOnlyList<SavedProxyProfile> profiles,bool includeNames=false)
    {
        // Reuse canonical endpoint, label and duplicate validation. IDs, Space
        // bindings and any non-endpoint profile settings are deliberately absent.
        _=SavedProxyProfiles.ExportText(profiles,includeNames);
        var rows=profiles.Select(profile=>new Row(ProxyEndpoint.Normalize(profile.Endpoint),
            includeNames?profile.Name.Trim():null)).ToArray();
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(new Bundle(Format,Version,rows),WriteOptions);
        return data.Length<=MaxBytes?data:throw new FormatException("The local proxy catalog is too large.");
    }

    public static (IReadOnlyList<SavedProxyProfile> Profiles,int Unsupported,int Duplicates) Read(Stream input,
        IReadOnlyList<SavedProxyProfile> existing)
    {
        byte[] bytes=new byte[MaxBytes+1];
        int read=input.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        if(read>MaxBytes) throw Invalid();
        int start=bytes.AsSpan(0,read).StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
        try
        {
            using var doc=JsonDocument.Parse(bytes.AsMemory(start,read-start),new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object || root.EnumerateObject().Count()!=3 ||
                !root.TryGetProperty("format",out var format) || format.ValueKind!=JsonValueKind.String ||
                format.GetString()!=Format ||
                !root.TryGetProperty("version",out var version) || version.ValueKind!=JsonValueKind.Number ||
                !version.TryGetInt32(out int number) || number!=Version ||
                !root.TryGetProperty("proxies",out var rows) || rows.ValueKind!=JsonValueKind.Array ||
                rows.GetArrayLength()>MaxProfiles)
                throw Invalid();

            var lines=new List<string>();
            int unsupported=0;
            foreach(var row in rows.EnumerateArray())
            {
                if(TryReadLine(row,out var line)) lines.Add(line);
                else unsupported++;
            }
            var profiles=SavedProxyProfiles.ParseImport(string.Concat(lines),existing);
            return (profiles,unsupported,lines.Count-profiles.Count);
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or FormatException)
        {
            // Parser errors and ignored source records never echo untrusted data.
            throw Invalid();
        }
    }

    private static bool TryReadLine(JsonElement row,out string line)
    {
        line="";
        if(row.ValueKind!=JsonValueKind.Object) return false;
        int fields=row.EnumerateObject().Count();
        bool hasName=row.TryGetProperty("name",out var name);
        if(fields!=(hasName?2:1) || !row.TryGetProperty("endpoint",out var endpoint) ||
            endpoint.ValueKind!=JsonValueKind.String || (hasName && name.ValueKind!=JsonValueKind.String))
            return false;
        try
        {
            line=SavedProxyProfiles.ExportText(
                [new SavedProxyProfile(Guid.Empty,hasName?name.GetString()!:"",endpoint.GetString()!)],hasName);
            return true;
        }
        catch(Exception error) when(error is FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static FormatException Invalid()=>new("Expected a supported local Lino proxy catalog (version 1, up to 100 entries).");
    private sealed record Bundle(string Format,int Version,Row[] Proxies);
    private sealed record Row(string Endpoint,string? Name);
}
