using System.Globalization;
using System.Text.Json;

namespace Lino.Core.Privacy;

/// <summary>Imports listener endpoints of an already configured local sing-box instance, never its rules or credentials.</summary>
public static class SingBoxListenerImport
{
    public const int MaxFileBytes = 1_048_576;

    public static (IReadOnlyList<SavedProxyProfile> Profiles,int Skipped) Read(Stream input,
        IReadOnlyList<SavedProxyProfile> existing)
    {
        byte[] bytes = new byte[MaxFileBytes+1];
        int size=input.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        if (size>MaxFileBytes) throw new FormatException("The sing-box configuration is too large.");
        int start=bytes.AsSpan(0,size).StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
        try
        {
            using var doc=JsonDocument.Parse(bytes.AsMemory(start,size-start),new JsonDocumentOptions{MaxDepth=32});
            var root=doc.RootElement;
            if (root.ValueKind!=JsonValueKind.Object || !UniqueNames(root) ||
                !root.TryGetProperty("inbounds",out var inbounds) || inbounds.ValueKind!=JsonValueKind.Array ||
                inbounds.GetArrayLength()>100)
                throw Invalid();
            var lines=new List<string>();
            int skipped=0;
            foreach(var item in inbounds.EnumerateArray())
            {
                if(item.ValueKind!=JsonValueKind.Object || !UniqueNames(item)) throw Invalid();
                string? kind=String(item,"type");
                string? host=String(item,"listen") switch { "127.0.0.1"=>"127.0.0.1", "::1"=>"[::1]", _=>null };
                if(kind is not ("http" or "mixed" or "socks") || host is null ||
                    !item.TryGetProperty("listen_port",out var port) || port.ValueKind!=JsonValueKind.Number ||
                    !port.TryGetInt32(out int number) || number is <1 or >65535 ||
                    !NoUsers(item) || !NoTls(item) || (kind=="http" && !SupportsHttp1(item)))
                {
                    skipped++;
                    continue;
                }
                string endpoint=(kind=="socks"?"socks5":"http")+"://"+host+":"+
                    number.ToString(CultureInfo.InvariantCulture);
                lines.Add(endpoint+"#"+Uri.EscapeDataString("sing-box "+kind+" "+number.ToString(CultureInfo.InvariantCulture)));
            }
            return (SavedProxyProfiles.ParseImport(string.Join('\n',lines),existing),skipped);
        }
        // The exception shown in the UI must never contain the source data.
        catch (JsonException) { throw Invalid(); }
    }

    private static string? String(JsonElement value,string name) =>
        value.TryGetProperty(name,out var property)&&property.ValueKind==JsonValueKind.String ? property.GetString() : null;
    private static bool NoUsers(JsonElement value) => !value.TryGetProperty("users",out var users) ||
        users.ValueKind==JsonValueKind.Array && users.GetArrayLength()==0;
    private static bool SupportsHttp1(JsonElement value) => !value.TryGetProperty("version",out var versions) ||
        versions.ValueKind==JsonValueKind.Array && (versions.GetArrayLength()==0 ||
            versions.EnumerateArray().Any(version=>version.ValueKind==JsonValueKind.String && version.GetString()=="1"));
    private static bool NoTls(JsonElement value) => !value.TryGetProperty("tls",out var tls) ||
        tls.ValueKind==JsonValueKind.Object && UniqueNames(tls) &&
        tls.EnumerateObject().Count()==1 && tls.TryGetProperty("enabled",out var enabled) &&
        enabled.ValueKind==JsonValueKind.False;
    private static bool UniqueNames(JsonElement value)
    {
        var names=new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(field=>names.Add(field.Name));
    }

    private static FormatException Invalid() => new("Expected a UTF-8 sing-box JSON object with at most 100 inbounds.");
}
