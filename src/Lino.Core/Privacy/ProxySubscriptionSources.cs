namespace Lino.Core.Privacy;

// Metadata is safe to list. The URL itself may include an opaque subscription
// token and is stored only as Windows CurrentUser DPAPI ciphertext.
public sealed record ProxySubscriptionSource(Guid Id,string Name,string ProtectedUrl);
public sealed record ProxySubscriptionSnapshot(long Revision,IReadOnlyList<ProxySubscriptionSource> Sources);

public static class ProxySubscriptionSources
{
    public const int MaxSources=64;
    public static string NormalizeName(string name)
    {
        name=name.Trim();
        if(name.Length is <1 or >60 || name.Contains("://",StringComparison.Ordinal) ||
            name.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))
            throw new FormatException("Enter a visible source name, not a URL or credential.");
        return name;
    }

    public static void Validate(IReadOnlyList<ProxySubscriptionSource> sources)
    {
        if(sources.Count>MaxSources) throw new FormatException("Too many saved subscription sources.");
        var ids=new HashSet<Guid>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var source in sources)
        {
            if(source is null || source.Id==Guid.Empty || !ids.Add(source.Id) ||
                source.Name is null || NormalizeName(source.Name)!=source.Name || !names.Add(source.Name) ||
                source.ProtectedUrl is null || source.ProtectedUrl.Length is <4 or >44_000)
                throw new FormatException("Invalid saved subscription source metadata.");
            // Reject malformed or whitespace-mangled input before it ever
            // reaches platform DPAPI. This does not decrypt or validate URLs.
            byte[] cipher=new byte[33_000];
            if(!Convert.TryFromBase64String(source.ProtectedUrl,cipher,out int n) || n is <1 or >32_768 ||
                !Convert.ToBase64String(cipher,0,n).Equals(source.ProtectedUrl,StringComparison.Ordinal))
                throw new FormatException("Invalid protected subscription source.");
        }
    }
}
