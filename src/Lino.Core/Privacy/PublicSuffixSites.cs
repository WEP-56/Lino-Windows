using System.Collections.Frozen;
using System.Globalization;

namespace Lino.Core.Privacy;

internal static class PublicSuffixSites
{
    private static readonly Lazy<FrozenSet<string>> Suffixes = new(Load);
    private static FrozenSet<string> Load()
    {
        using var stream = typeof(PublicSuffixSites).Assembly.GetManifestResourceStream("Lino.Core.Privacy.PublicSuffixList")
            ?? throw new InvalidDataException("Public Suffix List was not packaged.");
        using var reader = new StreamReader(stream);
        var idn = new IdnMapping();
        var rules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } raw) {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//",StringComparison.Ordinal)) continue;
            if (line.StartsWith('!')) rules.Add("!"+idn.GetAscii(line[1..]));
            else if (line.StartsWith("*.",StringComparison.Ordinal)) rules.Add("*."+idn.GetAscii(line[2..]));
            else rules.Add(idn.GetAscii(line));
        }
        return rules.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsPublicSuffix(string host)
    {
        var suffixes=Suffixes.Value;
        if(suffixes.Contains("!"+host))return false;
        int dot=host.IndexOf('.');
        return suffixes.Contains(host) || dot>=0 && suffixes.Contains("*."+host[(dot+1)..]);
    }

    // input is a DNS host from Uri.IdnHost, not a URL. Longest matching suffix
    // wins, except that an exception rule removes its own leftmost label.
    internal static string Site(string host)
    {
        var rules = Suffixes.Value;
        int parent = 0, offset = 0;
        while (true) {
            var tail = host[offset..];
            int dot = host.IndexOf('.',offset);
            if (rules.Contains("!"+tail)) return tail;
            if (rules.Contains(tail) || (dot >= 0 && rules.Contains("*."+host[(dot+1)..])))
                return host[parent..];
            if (dot < 0) return host[parent..]; // implicit * rule
            parent = offset;
            offset = dot+1;
        }
    }
}
