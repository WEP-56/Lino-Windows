using System.Globalization;
using System.Text;

namespace Lino.Core.Privacy;

public sealed record SavedProxyProfile(Guid Id, string Name, string Endpoint);

public static class SavedProxyProfiles
{
    public const string Preference = "network.savedProxy";
    public const int MaxImportCharacters = 32_768;

    private const int MaxEntries = 100;
    private static readonly UTF8Encoding StrictUtf8 = new(false,true);

    public static string ReadImportText(Stream input)
    {
        const int maxBytes = MaxImportCharacters * 4 + 3;
        byte[] bytes = new byte[maxBytes + 1];
        int read = input.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        if (read > maxBytes) throw new FormatException("Proxy list is too large.");
        int start = bytes.AsSpan(0,read).StartsWith(new byte[] {0xef,0xbb,0xbf}) ? 3 : 0;
        string text;
        try { text = StrictUtf8.GetString(bytes,start,read-start); }
        catch (DecoderFallbackException) { throw new FormatException("Proxy list must use UTF-8."); }
        return text.Length <= MaxImportCharacters ? text : throw new FormatException("Proxy list is too large.");
    }

    // Parse only user-provided endpoints. This never fetches a URL, selects a
    // route, or returns a partially imported batch after a malformed line.
    public static IReadOnlyList<SavedProxyProfile> ParseImport(string text,IReadOnlyList<SavedProxyProfile> existing)
    {
        if (text.Length > MaxImportCharacters) throw new FormatException("Paste at most 32,768 characters.");
        var endpoints = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(existing.Select(p=>p.Name),StringComparer.OrdinalIgnoreCase);
        foreach (var p in existing) {
            try { endpoints.Add(ProxyEndpoint.Normalize(p.Endpoint)); }
            catch (FormatException) { /* Keep older invalid entries untouched. */ }
        }
        var result = new List<SavedProxyProfile>();
        using var reader = new StringReader(text);
        int number=0, entries=0;
        while (reader.ReadLine() is { } raw) {
            number++;
            var line=raw.Trim();
            if (line.Length==0) continue;
            if (++entries>MaxEntries) throw new FormatException("Paste at most 100 proxy endpoints.");
            string endpoint,label;
            try {
                int fragment = line.IndexOf('#');
                var address = fragment < 0 ? line : line[..fragment];
                if (address.StartsWith("socks://",StringComparison.OrdinalIgnoreCase)) address = "socks5" + address[5..];
                endpoint = ProxyEndpoint.Normalize(address);
                label = fragment < 0 ? "" : DecodeImportLabel(line[(fragment+1)..]);
            } catch (FormatException) { throw new ProxyImportLineException(number); }
            if (!endpoints.Add(endpoint)) continue;
            if (label.Length == 0) label = endpoint.Length <= 54 ? endpoint : endpoint[..51] + "...";
            string name = label;
            for (int n = 2; !names.Add(name); n++) {
                string suffix = $" ({n})";
                int limit = Math.Min(label.Length,60-suffix.Length);
                if (char.IsHighSurrogate(label[limit-1])) limit--;
                name = label[..limit]+suffix;
            }
            result.Add(new SavedProxyProfile(Guid.NewGuid(),name,endpoint));
        }
        return result;
    }

    // Serialize a full reusable list or reject it; never publish a partial batch.
    // IDs are local to an installation, and labels are separate from endpoints.
    public static string ExportText(IReadOnlyList<SavedProxyProfile> catalog,bool includeNames=false)
    {
        if (catalog.Count is <1 or >MaxEntries) throw new FormatException("Export requires 1 to 100 proxy endpoints.");
        var endpoints=new HashSet<string>(StringComparer.Ordinal);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text=new StringBuilder();
        foreach(var row in catalog)
        {
            var endpoint=ProxyEndpoint.Normalize(row.Endpoint);
            if (!endpoints.Add(endpoint)) throw new FormatException("Duplicate endpoints would be merged on import.");
            text.Append(endpoint);
            if (includeNames)
            {
                string name=row.Name?.Trim()??"";
                if (name.Length is <1 or >60 || !names.Add(name))
                    throw new FormatException("Exported labels must contain 1 to 60 characters and be unique.");
                try { _=StrictUtf8.GetByteCount(name); }
                catch (EncoderFallbackException) { throw new FormatException("An exported label contains invalid text."); }
                var encoded=Uri.EscapeDataString(name);
                if (DecodeImportLabel(encoded)!=name) throw new FormatException("An exported label cannot be imported.");
                text.Append('#').Append(encoded);
            }
            text.Append('\n');
            if (text.Length>MaxImportCharacters) throw new FormatException("Proxy list is too large.");
        }
        return text.ToString();
    }

    private static string DecodeImportLabel(string raw)
    {
        if (raw.Length > 720 || raw.Contains('#')) throw new FormatException();
        try {
            byte[] bytes = StrictUtf8.GetBytes(raw);
            int count = 0;
            for (int i = 0; i < bytes.Length; i++) {
                if (bytes[i] != '%') { bytes[count++] = bytes[i]; continue; }
                if (i+2 >= bytes.Length || !Uri.IsHexDigit((char)bytes[i+1]) || !Uri.IsHexDigit((char)bytes[i+2]))
                    throw new FormatException();
                bytes[count++] = (byte)((Uri.FromHex((char)bytes[i+1]) << 4) | Uri.FromHex((char)bytes[i+2]));
                i += 2;
            }
            string name = StrictUtf8.GetString(bytes,0,count);
            if (name.Length > 60 || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                throw new FormatException();
            return name.Trim();
        } catch (Exception e) when (e is EncoderFallbackException or DecoderFallbackException) {
            throw new FormatException();
        }
    }

    public static SavedProxyProfile Create(string name,string endpoint,IReadOnlyList<SavedProxyProfile> existing,Guid? id = null)
    {
        name = name.Trim();
        if (name.Length is <1 or >60 || name.Any(char.IsControl)) throw new ArgumentException("Enter a proxy name between 1 and 60 characters.");
        if (existing.Any(p=>p.Id!=id && p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("This proxy name is already used.");
        if (id == Guid.Empty) throw new ArgumentException("A saved proxy needs a valid identity.");
        return new(id ?? Guid.NewGuid(),name,ProxyEndpoint.Normalize(endpoint.Trim()));
    }

    // A named reference is authoritative. An invalid/missing ID must not
    // resurrect an old inline value or fall through to the system route.
    public static string? Resolve(IReadOnlyDictionary<string,string> preferences,IReadOnlyList<SavedProxyProfile> profiles)
    {
        if (preferences.TryGetValue(Preference,out var key)) {
            if (!Guid.TryParse(key,out var id) || id==Guid.Empty) throw Missing();
            SavedProxyProfile? found = null;
            foreach (var p in profiles) {
                if (p.Id!=id) continue;
                if (found!=null) throw Missing();
                found = p;
            }
            return found != null ? ProxyEndpoint.Normalize(found.Endpoint) : throw Missing();
        }
        return preferences.TryGetValue(ProxyEndpoint.Preference,out var legacy) ? ProxyEndpoint.Normalize(legacy) : null;
    }

    // Compare endpoint effects without ever treating an invalid route as the system route.
    public static (string? Endpoint,bool Broken) EffectiveRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> catalog)
    {
        try { return (Resolve(preferences,catalog),false); }
        catch (FormatException) { return (null,true); }
    }

    public static bool IsFixedBindingChange(IReadOnlyDictionary<string,string> oldPreferences,
        IReadOnlyDictionary<string,string> draft, IReadOnlyList<SavedProxyProfile> catalog)
    {
        static bool IsOther(string key) => key!=Preference && key!=ProxyEndpoint.Preference;
        var before=EffectiveRoute(oldPreferences,catalog);
        var after=EffectiveRoute(draft,catalog);
        return !oldPreferences.ContainsKey(FixedProxyExceptions.Preference) &&
            !draft.ContainsKey(FixedProxyExceptions.Preference) && !before.Broken && !after.Broken &&
            before.Endpoint!=null && after.Endpoint!=null &&
            before.Endpoint!=after.Endpoint &&
            oldPreferences.Count(pair=>IsOther(pair.Key))==draft.Count(pair=>IsOther(pair.Key)) &&
            oldPreferences.All(pair=>!IsOther(pair.Key) || (draft.TryGetValue(pair.Key,out var value) && value==pair.Value));
    }

    public static bool IsReferenced(Guid id,IEnumerable<SpaceState> spaces) =>
        spaces.Any(s=>s.Preferences.TryGetValue(Preference,out var key) && Guid.TryParse(key,out var actual) && actual==id);

    private static FormatException Missing() => new("This Space refers to a missing or invalid saved proxy. Choose a new route in Space settings.");
}

public sealed class ProxyImportLineException(int line) : FormatException($"Invalid proxy endpoint on line {line}.")
{
    public int Line { get; } = line;
}
