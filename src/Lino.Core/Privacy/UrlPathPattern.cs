namespace Lino.Core.Privacy;

/// <summary>Host-anchored path/query subset: literal spans, '*' and an optional final '^' or '|'.</summary>
internal sealed class UrlPathPattern
{
    private const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;
    private readonly string prefix;
    private readonly string[] parts;
    private readonly char end;

    public UrlPathPattern(string pattern)
    {
        end = pattern.Length > 0 && pattern[^1] is '^' or '|' ? pattern[^1] : '\0';
        string stem = end == '\0' ? pattern : pattern[..^1];
        // A trailing wildcard can always consume through the end of the URL,
        // satisfying both end and separator markers with no extra condition.
        if (stem.EndsWith('*')) end = '\0';
        int firstStar = stem.IndexOf('*');
        prefix = firstStar < 0 ? stem : stem[..firstStar];
        parts = firstStar < 0 ? [] : stem[(firstStar+1)..].Split('*',StringSplitOptions.RemoveEmptyEntries);
    }

    public bool Matches(ReadOnlySpan<char> path)
    {
        if (!path.StartsWith(prefix,Comparison)) return false;
        path = path[prefix.Length..];
        if (parts.Length == 0) return HasEnd(path);
        for (int i=0; i<parts.Length; i++) {
            var part = parts[i].AsSpan();
            // End-anchored last fragments must match the actual last occurrence,
            // e.g. /a*b| also matches /abbb, not only /ab.
            if (i == parts.Length-1 && end == '|') return path.EndsWith(part,Comparison);
            while (true) {
                int at = path.IndexOf(part,Comparison);
                if (at < 0) return false;
                var after = path[(at+part.Length)..];
                if (i < parts.Length-1) { path = after; break; }
                if (HasEnd(after)) return true;
                // The final fragment may occur again or overlap. Always advance;
                // earlier fragments never backtrack, so work is bounded by URL
                // length times the small maximum literal-fragment size.
                path = path[(at+1)..];
            }
        }
        return HasEnd(path);
    }

    private bool HasEnd(ReadOnlySpan<char> rest) => rest.IsEmpty || end switch {
        '^' => !char.IsAsciiLetterOrDigit(rest[0]) && rest[0] is not '_' and not '-' and not '.' and not '%',
        '|' => false,
        _ => true
    };
}
