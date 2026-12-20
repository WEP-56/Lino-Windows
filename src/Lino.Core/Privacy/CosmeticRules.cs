using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Lino.Core.Privacy;

internal sealed partial class CosmeticRules(FrozenDictionary<string,CosmeticRules.Rule[]> sites)
{
    internal sealed record Rule(byte Category, string Selector, byte Action);
    // Keep in sync with import-domain-baseline.py; accepts ordinary selectors only.
    private const string Tag = @"[A-Za-z][A-Za-z0-9-]*";
    private const string Value = @"[-A-Za-z0-9_./:?&%=+#~@ ]+";
    private const string Qualifier = @"(?:[.#][A-Za-z_][A-Za-z0-9_-]*|\[[A-Za-z_][A-Za-z0-9_-]*[~|^$*]?=""" + Value + @"""\])";
    private const string Ancestor = "(?:" + Tag + Qualifier + "*|" + Qualifier + "+)";
    [GeneratedRegex(@"\A(?:" + Ancestor + "[ >])*(?:" + Tag + ")?" + Qualifier + @"+\z", RegexOptions.NonBacktracking)]
    private static partial Regex OrdinarySelector();

    internal static CosmeticRules ReadBundled()
    {
        using var stream = typeof(CosmeticRules).Assembly.GetManifestResourceStream("Lino.Core.Privacy.CosmeticRules")
            ?? throw new InvalidDataException("Cosmetic baseline was not packaged.");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        return Read(reader);
    }

    internal static CosmeticRules Read(TextReader reader)
    {
        var data = new Dictionary<string,List<Rule>>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line) {
            var cols = line.Split('\t');
            var action = byte.Parse(cols[2],CultureInfo.InvariantCulture);
            var selector = cols[3];
            if (action > 2 || (action < 2 && (selector.Length > 120 || !OrdinarySelector().IsMatch(selector)))) continue;
            if (!data.TryGetValue(cols[1],out var list)) data.Add(cols[1],list=[]);
            list.Add(new(byte.Parse(cols[0],CultureInfo.InvariantCulture),selector,action));
        }
        return new(data.ToFrozenDictionary(x=>x.Key,x=>x.Value.ToArray(),StringComparer.OrdinalIgnoreCase));
    }

    internal string? Style(int mask, string host)
    {
        HashSet<string>? hide = null, allow = null;
        while (host.Contains('.')) {
            if (sites.TryGetValue(host,out var rules)) foreach (var rule in rules) {
                if ((rule.Category & mask)==0) continue;
                if (rule.Action == 2) return null; // site-wide elemhide exception
                if (rule.Action == 1) (allow ??= new(StringComparer.Ordinal)).Add(rule.Selector);
                else (hide ??= new(StringComparer.Ordinal)).Add(rule.Selector);
            }
            host = host[(host.IndexOf('.')+1)..];
        }
        if (hide == null) return null;
        if (allow != null) hide.ExceptWith(allow);
        // One static property, browser never receives a remotely supplied stylesheet.
        return hide.Count == 0 ? null : string.Join(',',hide.Order(StringComparer.Ordinal))+"{display:none!important}";
    }
}
