using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Lino.Core;

// A bookmark interchange reader, not a general-purpose HTML renderer.
// Exports consist of <DT><A HREF=...>Title</A> under one or more folder lists.
// Preserves folder hierarchy when present. Never load icons, links or scripts.
internal sealed record ImportedBookmark(string Url,string Title)
{
    public string[]? FolderPath { get; init; }
}
internal static class BookmarkFile
{
    private const int MaxChars = 16 * 1024 * 1024;
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking;
    private static readonly Regex HtmlToken = new(
        """<dt\s*>\s*<a\s+(?<attrs>(?:"[^"]*"|'[^']*'|[^>"'])*)>(?<title>.*?)</a\s*>|<h3(?:\s+(?:"[^"]*"|'[^']*'|[^>"'])*)?>(?<folder>.*?)</h3\s*>|<dl(?:\s+(?:"[^"]*"|'[^']*'|[^>"'])*)?>|</dl\s*>""",
        Options);
    private static readonly Regex Attribute = new("""(?<name>[^\s=]+)\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s>]+))""", Options);

    private const string FileFormats = "Choose a Netscape HTML export, Chromium Bookmarks JSON, or a copy of Firefox places.sqlite.";

    public static List<ImportedBookmark> Read(string selectedPath)
    {
        var path = Path.GetFullPath(selectedPath);
        // A checkpointed copy is required: do not open/mutate any writer's journal or shared-memory files.
        if (new FileInfo(path + "-wal") is { Exists: true, Length: > 0 })
            throw new InvalidDataException("Close Firefox and choose a fresh copy of places.sqlite without an active write log.");

        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        if (file.ReadAtLeast(header, header.Length, false) == header.Length &&
            header.SequenceEqual("SQLite format 3\0"u8))
            return ReadFirefoxPlaces(path);

        file.Position = 0;
        return Read(file);
    }

    private static List<ImportedBookmark> ReadFirefoxPlaces(string path)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(path, UriKind.Absolute).AbsoluteUri + "?immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString();
        try
        {
            using var source = new SqliteConnection(connectionString);
            source.Open();
            using var command = source.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
            command.ExecuteNonQuery();
            command.CommandText = """
                SELECT count(*) FROM pragma_table_list
                WHERE schema='main' AND type='table' AND name IN ('moz_bookmarks','moz_places')
                """;
            if (command.ExecuteScalar() is not 2L) throw new InvalidDataException(FileFormats);

            command.CommandText = """
                SELECT p.url, coalesce(nullif(trim(b.title),''),nullif(trim(p.title),''),'')
                FROM main.moz_bookmarks AS b
                JOIN main.moz_places AS p ON p.id=b.fk
                WHERE b.type=1 AND typeof(p.url)='text'
                ORDER BY b.parent,b.position,b.id
                """;
            using var rows = command.ExecuteReader();
            List<ImportedBookmark> entries = [];
            int chars=0;
            while (rows.Read())
            {
                if (AddressBar.WebUrl(rows.GetString(0)) is not { } url) continue;
                var title = rows.GetString(1);
                if (title.Length == 0) title = url.Host;
                chars = checked(chars + url.AbsoluteUri.Length + title.Length);
                if (chars > MaxChars) throw TooLarge();
                entries.Add(new(url.AbsoluteUri,title));
            }
            return entries;
        }
        catch (SqliteException e)
        {
            throw new InvalidDataException("Could not read Firefox bookmarks from this places.sqlite copy.", e);
        }
    }

    public static List<ImportedBookmark> Read(Stream html)
    {
        if (html.CanSeek && html.Length - html.Position > MaxChars * 2L) throw TooLarge();
        using var reader = new StreamReader(html, Encoding.UTF8, true, leaveOpen:true);
        var text = new StringBuilder();
        char[] buffer = new char[8192];
        int n;
        while ((n = reader.Read(buffer)) > 0)
        {
            if (text.Length + n > MaxChars) throw TooLarge();
            text.Append(buffer,0,n);
        }
        var source = text.ToString();
        if (source.AsSpan().TrimStart().StartsWith("{",StringComparison.Ordinal))
            return ReadChromium(source);
        if (!source.AsSpan(0, Math.Min(source.Length,2048)).Contains("<!DOCTYPE NETSCAPE-Bookmark-file-1>", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(FileFormats);
        List<ImportedBookmark> entries = [];
        var folders = new Stack<string?>();
        string? pendingFolder = null;
        foreach (Match token in HtmlToken.Matches(source))
        {
            if (token.Groups["folder"].Success)
            {
                var name = WebUtility.HtmlDecode(token.Groups["folder"].Value).Trim();
                pendingFolder = name.Length > 0 ? name : null;
                continue;
            }
            if (token.Value.StartsWith("</dl", StringComparison.OrdinalIgnoreCase))
            {
                if (folders.Count > 0) folders.Pop();
                pendingFolder = null;
                continue;
            }
            if (token.Value.StartsWith("<dl", StringComparison.OrdinalIgnoreCase))
            {
                folders.Push(pendingFolder);
                pendingFolder = null;
                continue;
            }
            pendingFolder = null;
            var attrs = token.Groups["attrs"].Value;
            foreach (Match attr in Attribute.Matches(attrs))
            {
                if (!attr.Groups["name"].Value.Equals("href",StringComparison.OrdinalIgnoreCase)) continue;
                var url = AddressBar.WebUrl(WebUtility.HtmlDecode(attr.Groups["v"].Value));
                if (url != null)
                {
                    var path = folders.Count == 0 ? null : folders.Reverse().Where(f => !string.IsNullOrEmpty(f)).Cast<string>().ToArray();
                    entries.Add(new(url.AbsoluteUri,WebUtility.HtmlDecode(token.Groups["title"].Value).Trim())
                    {
                        FolderPath = path is { Length: > 0 } ? path : null
                    });
                }
                break;
            }
        }
        return entries;
    }

    private static List<ImportedBookmark> ReadChromium(string text)
    {
        try
        {
            using var json=JsonDocument.Parse(text,new JsonDocumentOptions { MaxDepth=128 });
            if (!json.RootElement.TryGetProperty("roots",out var roots) || roots.ValueKind!=JsonValueKind.Object)
                throw new InvalidDataException("This file is not a Chromium bookmarks library.");
            var entries=new List<ImportedBookmark>();
            var path=new List<string>();
            foreach(var section in new[]{"bookmark_bar","other","synced"})
                if(roots.TryGetProperty(section,out var root))ReadNode(root,isRoot:true);
            foreach(var root in roots.EnumerateObject())
                if(root.Name is not ("bookmark_bar" or "other" or "synced"))ReadNode(root.Value,isRoot:true);
            return entries;

            void ReadNode(JsonElement node,bool isRoot)
            {
                if (node.ValueKind!=JsonValueKind.Object || !node.TryGetProperty("type",out var type) || type.ValueKind!=JsonValueKind.String) return;
                if (type.ValueEquals("folder") && node.TryGetProperty("children",out var children) && children.ValueKind==JsonValueKind.Array)
                {
                    bool pushed=false;
                    if (!isRoot && node.TryGetProperty("name",out var folderName) && folderName.ValueKind==JsonValueKind.String)
                    {
                        var trimmed=folderName.GetString()!.Trim();
                        if (trimmed.Length>0) { path.Add(trimmed); pushed=true; }
                    }
                    foreach(var child in children.EnumerateArray()) ReadNode(child,isRoot:false);
                    if (pushed) path.RemoveAt(path.Count-1);
                }
                if (type.ValueEquals("url") && node.TryGetProperty("url",out var raw) && raw.ValueKind==JsonValueKind.String &&
                    AddressBar.WebUrl(raw.GetString()!) is { } url)
                {
                    entries.Add(new(url.AbsoluteUri,node.TryGetProperty("name",out var name) && name.ValueKind==JsonValueKind.String ? name.GetString()! : url.Host)
                    {
                        FolderPath = path.Count > 0 ? path.ToArray() : null
                    });
                }
            }
        }
        catch(JsonException e) { throw new InvalidDataException("Invalid Chromium bookmarks JSON.",e); }
    }

    private static InvalidDataException TooLarge() => new("This bookmark export is too large (16 million characters maximum).");
}
