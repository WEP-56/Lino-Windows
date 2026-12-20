namespace Lino.Core;

/// <summary>Local launcher history ordering over an already Space-scoped candidate set.</summary>
public static class LauncherHistoryRanker
{
    public const int CandidateLimit = 500;
    private static readonly HashSet<string> TrackingKeys = new(StringComparer.OrdinalIgnoreCase)
        { "fbclid", "gclid", "mc_cid", "mc_eid", "ref", "spm", "source" };
    private const string WordSeparators = " -_/.:·|—【[";

    public static IReadOnlyList<HistoryEntry> Rank(IEnumerable<HistoryEntry> candidates, string query, int limit,
        DateTimeOffset now)
    {
        if (limit <= 0) return [];
        var tokens = Words(query.ToLowerInvariant());
        if (tokens.Length == 0) return candidates.Take(limit).ToArray();

        var ranked = new List<(HistoryEntry Entry, Uri Url, string Host, bool IsRoot, double Score)>();
        foreach (var entry in candidates)
        {
            if (AddressBar.WebUrl(entry.Url) is not { } url) continue;
            var host = url.Host.ToLowerInvariant();
            if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
            string text = entry.Url.ToLowerInvariant(), title = entry.Title.ToLowerInvariant();
            if (tokens.Any(token => !text.Contains(token, StringComparison.Ordinal) &&
                                    !title.Contains(token, StringComparison.Ordinal))) continue;
            bool root = (url.AbsolutePath is "" or "/") && url.Query.Length == 0;
            ranked.Add((entry, url, host, root, Score(entry, url, host, text, title, root, tokens, now)));
        }

        var result = new List<HistoryEntry>();
        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        var seenTitles = new HashSet<(string, string)>();
        var subpages = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in ranked.OrderByDescending(item => item.Score).ThenByDescending(item => item.Entry.LastVisited))
        {
            int count = subpages.GetValueOrDefault(item.Host);
            if (!item.IsRoot && count >= 2) continue;
            if (!seenUrls.Add(CanonicalKey(item.Url, item.Host))) continue;
            string title = string.Join(" ", Words(item.Entry.Title.ToLowerInvariant()));
            if (title.Length > 0 && !seenTitles.Add((item.Host, title))) continue;
            if (!item.IsRoot) subpages[item.Host] = count + 1;
            result.Add(item.Entry);
            if (result.Count == limit) break;
        }
        return result;
    }

    private static string[] Words(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    private static bool Starts(string text, string token) => text.StartsWith(token, StringComparison.Ordinal);
    private static bool Contains(string text, string token) => text.Contains(token, StringComparison.Ordinal);

    private static bool WordPrefix(string text, string token)
    {
        for (int i = text.IndexOf(token, StringComparison.Ordinal); i >= 0;
            i = text.IndexOf(token, i + 1, StringComparison.Ordinal))
            if (i > 0 && WordSeparators.Contains(text[i - 1])) return true;
        return false;
    }

    private static double Score(HistoryEntry entry, Uri url, string host, string text, string title, bool root,
        string[] tokens, DateTimeOffset now)
    {
        double score = 0;
        bool hostMatched = false;
        if (tokens.Length == 1)
        {
            string token = tokens[0];
            int hostScore = host == token || Starts(host, token + ".") ? 700 : Starts(host, token) ? 500 :
                Starts(host + url.AbsolutePath.ToLowerInvariant(), token) ? 450 : Contains(host, token) ? 180 : 0;
            hostMatched = hostScore != 0;
            score += hostScore + (Starts(title, token) ? 150 : WordPrefix(title, token) ? 110 : Contains(title, token) ? 55 : 0);
            if (!hostMatched && Contains(text, token)) score += 45;
        }
        else
        {
            bool allTitle = true, allUrl = true;
            foreach (var token in tokens)
            {
                int hostScore = Starts(host, token) ? 130 : Contains(host, token) ? 75 : 0;
                if (hostScore != 0) { score += hostScore; hostMatched = true; }
                else if (Contains(text, token)) score += 40;
                else allUrl = false;
                if (Starts(title, token) || WordPrefix(title, token)) score += 90;
                else if (Contains(title, token)) score += 45;
                else allTitle = false;
            }
            if (allTitle) score += 60;
            if (allUrl) score += 50;
        }
        if (root) score += hostMatched ? 180 : 60;
        double hours = Math.Max(0, (now - entry.LastVisited).TotalHours);
        return score + Math.Log2(Math.Max(1, entry.VisitCount) + 1.0) * 55 +
            (hours < 1 ? 120 : hours < 24 ? 90 : hours < 168 ? 55 : hours < 720 ? 25 : 5);
    }

    private static string CanonicalKey(Uri url, string host)
    {
        var path = url.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith('/')) path = path[..^1];
        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Select(parts => (Name: Uri.UnescapeDataString(parts[0]).ToLowerInvariant(),
                Value: parts.Length > 1 ? Uri.UnescapeDataString(parts[1]).ToLowerInvariant() : ""))
            .Where(part => !Starts(part.Name, "utm_") && !TrackingKeys.Contains(part.Name))
            .OrderBy(part => part.Name, StringComparer.Ordinal)
            .Select(part => Uri.EscapeDataString(part.Name) + "=" + Uri.EscapeDataString(part.Value));
        var tail = string.Join("&", query);
        return host + (url.IsDefaultPort ? "" : ":" + url.Port) + path + (tail.Length == 0 ? "" : "?" + tail);
    }
}
