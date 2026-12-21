using System.Buffers.Binary;
using System.IO;
using System.Globalization;
using System.Text;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lino.Windows.Agent;

public sealed record AgentSpace(string Id, string Name, string Emoji, bool Active, IReadOnlyList<AgentTab> Tabs);
public sealed record AgentFocusRequest(Guid SpaceId, Guid TabId, string? FindQuery = null, bool Close = false);
public sealed record AgentTab(string Id, string Title, string Url, bool Active, bool Loading = false);

internal static class AgentContract
{
    internal static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };
    internal const int RequestLimit = 4096, ReplyLimit = 1024 * 1024;
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static string PipeName(SecurityIdentifier user) => "LinoBrowser.Agent.v1." + user.Value;
    internal static JsonObject Error(string code, string message) => new() {
        ["ok"] = false, ["code"] = code, ["message"] = message };

    internal static JsonObject PrepareFocus(JsonObject req, Func<AgentFocusRequest, Action<bool>?>? prepare,
        out Action<bool>? finish)
    {
        finish = null;
        var method = req["method"] is JsonValue v && v.TryGetValue<string>(out var name) ? name : null;
        bool find = method == "tab.request_find", close = method == "tab.request_close";
        if (!IsFocusRequest(req) || req.Count != (find ? 4 : 3) ||
            !ReadId(req["space"], out var space) || !ReadId(req["tab"], out var tab))
            return Error("INVALID_PARAMS", "Provide full Space and tab IDs from the tab list.");
        string? query = null;
        if (find && !ReadFindQuery(req["query"], out query))
            return Error("INVALID_PARAMS", "Provide a short visible single-line find query.");
        finish = prepare?.Invoke(new(space, tab, query, close));
        return finish == null
            ? Error(find ? "FIND_UNAVAILABLE" : close ? "CLOSE_UNAVAILABLE" : "FOCUS_UNAVAILABLE",
                "Request unavailable. Check the permission in Settings → Agent and keep the target Space in the active browser window.")
            : new() { ["ok"] = true, ["status"] = "confirmation_requested",
                ["text"] = find ? "Confirmation requested in Lino. No find was performed by this command."
                              : close ? "Confirmation requested in Lino. No tab was closed by this command."
                              : "Confirmation requested in Lino. The tab has not been switched by this command." };
    }

    internal static bool IsFocusRequest(JsonObject req) =>
        req["method"] is JsonValue v && v.TryGetValue<string>(out var method) && method is "tab.request_focus" or "tab.request_find" or "tab.request_close";


    internal const int MaxPageValue=240, PageScrollPixels=400;
    internal sealed record PageRequest(string Method,Guid Space,Guid Tab,Guid? Target,string? Value,string? Direction=null,Guid? Choice=null,bool? Checked=null,string? Address=null);
    internal static bool IsPageRequest(string method) => method is "page.request_read" or "page.request_click" or "page.request_fill" or "page.request_scroll" or "page.request_select" or "page.request_check" or "page.request_goto" or "page.result";
    internal static bool ReadPageRequest(JsonObject req,out PageRequest? proposal)
    {
        proposal=null;
        if (req["method"] is not JsonValue m || !m.TryGetValue<string>(out var method) ||
            !IsPageRequest(method) || method=="page.result") return false;
        bool read=method=="page.request_read",fill=method=="page.request_fill",scroll=method=="page.request_scroll",select=method=="page.request_select",check=method=="page.request_check",go=method=="page.request_goto";
        if (req.Count!=(read?3:fill||select||check?5:4) || !ReadId(req["space"],out var space) || !ReadId(req["tab"],out var tab))return false;
        Guid? target=null;
        if(!read&&!scroll&&!go)
        {
            if(!ReadId(req["target"],out var id))return false;
            target=id;
        }
        string? value=null;
        if(fill)
        {
            try
            {
                if(req["value"] is not JsonValue v || !v.TryGetValue<string>(out value)||value is null||
                    value.Length>MaxPageValue || PageLabel(value,MaxPageValue)!=value) return false;
            }
            catch(InvalidOperationException){return false;}
        }
        string? direction=null;
        if(scroll)
        {
            try
            {
                if(req["direction"] is not JsonValue d || !d.TryGetValue<string>(out direction) ||
                    direction is not ("up" or "down"))return false;
            }
            catch(InvalidOperationException){return false;}
        }
        Guid? choice=null;
        bool? desired=null;
        if(select)
        {
            if(!ReadId(req["choice"],out var option))return false;
            choice=option;
        }
        if(check)
        {
            if(req["checked"] is not JsonValue checkedValue || !checkedValue.TryGetValue<bool>(out bool state))return false;
            desired=state;
        }
        string? address=null;
        if(go)
        {
            if(!ReadPageAddress(req["url"],out var destination))return false;
            address=destination;
        }
        proposal=new(method,space,tab,target,value,direction,choice,desired,address);
        return true;
    }

    // No terminal escapes or bidi controls in any text supplied by the page.
    internal static string PageLabel(string text,int max,bool multiline=false)
    {
        var result=new StringBuilder(Math.Min(text.Length,max));
        for(int offset=0;offset<text.Length && result.Length<max;)
        {
            if(Rune.DecodeFromUtf16(text.AsSpan(offset),out var rune,out int width)!=System.Buffers.OperationStatus.Done)
            {offset++;continue;}
            offset+=width;
            if(multiline&&rune.Value=='\n'){result.Append('\n');continue;}
            if(Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)continue;
            if(result.Length+width>max)break;
            result.Append(rune.ToString());
        }
        return result.ToString();
    }
    internal const int MaxFindQuery = 80;
    internal static bool ReadFindQuery(JsonNode? node, out string? query)
    {
        query = null;
        string? text;
        try {
            if (node is not JsonValue value || !value.TryGetValue<string>(out text)) return false;
        } catch (InvalidOperationException) { return false; }
        if (text is null || text.Length is 0 or > MaxFindQuery || text.Trim() != text) return false;
        bool visible = false;
        for (int offset = 0; offset < text.Length;) {
            if (Rune.DecodeFromUtf16(text.AsSpan(offset), out var rune, out int width) != System.Buffers.OperationStatus.Done)
                return false;
            offset += width;
            if (rune.Value == ' ') continue;
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or
                UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or
                UnicodeCategory.OtherNotAssigned) return false;
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                UnicodeCategory.EnclosingMark)) visible = true;
        }
        if (!visible) return false;
        query = text;
        return true;
    }

    // A narrowly scoped direct GET navigation target, not an arbitrary URI.
    // Queries/fragments and encoded paths are refused because those can contain
    // credentials, OAuth responses or ambiguous hidden content. Canonical ASCII
    // is shown verbatim in the consent UI; no URL from a read is substituted.
    internal static bool ReadPageAddress(JsonNode? node,out string address)
    {
        address="";
        if(node is not JsonValue v || !v.TryGetValue<string>(out var text) || text is null ||
            text.Length>MaxAddressDraft || !Uri.TryCreate(text,UriKind.Absolute,out var uri) ||
            uri.AbsoluteUri!=text || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length!=0 ||
            text.Any(c=>c is < '!' or > '~' or '\\' or '%' or '?' or '#') ||
            uri.AbsolutePath.Contains("//",StringComparison.Ordinal) ||
            uri.AbsolutePath.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('/' or '-' or '_' or '.' or '~')))
            return false;
        var parts=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Any(part=>part.Length>96 || System.Text.RegularExpressions.Regex.IsMatch(part,
            @"passw|secret|token|credential|one.time|oauth|session|reset.password|api.key|private.key",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
            return false;
        // Same-origin loopback is additionally checked against the current
        // document by the browser, so a client cannot probe another local port.
        if(uri.Scheme=="http" && uri.Host=="127.0.0.1" && uri.IsLoopback)
        {address=text;return true;}
        if(!uri.IsDefaultPort || uri.HostNameType!=UriHostNameType.Dns)return false;
        // Reuse the strict public-DNS-shaped address grammar. This is a
        // syntactic restriction, not a guarantee about DNS or HTTP redirects.
        string https=uri.Scheme=="https"?text:"https://"+text["http://".Length..];
        if(!ReadAddressDraft(JsonValue.Create(https),out _))return false;
        address=text;return true;
    }

    internal static bool PageAddressAllowedFrom(string source,string destination)
    {
        if(!ReadPageAddress(JsonValue.Create(destination),out _) ||
           !Uri.TryCreate(source,UriKind.Absolute,out var from) ||
           !Uri.TryCreate(destination,UriKind.Absolute,out var to))return false;
        return !to.IsLoopback || (from.Scheme==to.Scheme && from.Host==to.Host && from.Port==to.Port);
    }

    internal const int MaxAddressDraft = 384;
    internal static bool ReadAddressDraft(JsonNode? node,out string address)
    {
        address="";
        string? text;
        try
        {
            if(node is not JsonValue value || !value.TryGetValue<string>(out text))return false;
        }
        catch(InvalidOperationException){return false;}
        if(text is null || text.Length>MaxAddressDraft || !text.StartsWith("https://",StringComparison.Ordinal) ||
            text.Any(c=>c is < '!' or > '~' or '\\') ||
            !Uri.TryCreate(text,UriKind.Absolute,out var uri) || uri.AbsoluteUri!=text ||
            uri.UserInfo.Length!=0 || !uri.IsDefaultPort || uri.HostNameType!=UriHostNameType.Dns) return false;
        // This is a display/input restriction, not a claim about actual DNS or network reachability.
        int authorityEnd=text.IndexOf('/',8);
        if(authorityEnd<0 || text.AsSpan(8,authorityEnd-8).Contains('@'))return false;
        var labels=uri.IdnHost.Split('.');
        if(labels.Length<2 || labels.Any(label=>label.Length==0 || label.StartsWith('-') ||
            label.EndsWith('-') || !label.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-')) ||
            labels[^1] is "localhost" or "local" or "localdomain" or "lan" or "home" or "internal" or "intranet" or "arpa" or "onion" ||
            labels[0]=="localhost") return false;
        address=text;
        return true;
    }

    internal static bool ReadId(JsonNode? node, out Guid id)
    {
        id = Guid.Empty;
        return node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length == 36 &&
            Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    }

    internal static JsonObject Query(JsonObject req, IReadOnlyList<AgentSpace> spaces)
    {
        if (req.Any(k => k.Key is not ("method" or "space")) ||
            req["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
            return Error("INVALID_PARAMS", "Invalid request.");
        string? space = null;
        if (req.ContainsKey("space") && (req["space"] is not JsonValue sv || !sv.TryGetValue<string>(out space) || string.IsNullOrWhiteSpace(space)))
            return Error("INVALID_PARAMS", "Invalid Space.");
        var active = spaces.FirstOrDefault(s => s.Active);
        if (method != "tab.list" && space != null) return Error("INVALID_PARAMS", "Unexpected Space filter.");
        switch (method) {
            case "health":
            case "browser.status":
                int count = spaces.Sum(s => s.Tabs.Count);
                return new() { ["ok"] = true, ["status"] = "ready", ["spaces"] = spaces.Count, ["tabs"] = count,
                    ["text"] = $"Lino is running ({spaces.Count} Spaces; {count} tabs)." };
            case "space.list":
                return new() { ["ok"] = true, ["spaces"] = JsonSerializer.SerializeToNode(spaces.Select(s =>
                    new { id = s.Id, name = Label(s.Name), emoji = Label(s.Emoji), tabs = s.Tabs.Count, active = s.Active })),
                    ["bound_space_id"] = active?.Id, ["selected_space_id"] = active?.Id, ["text"] = string.Join("\n", spaces.Select(s => $"{(s.Active ? "*" : " ")}{Label(s.Emoji)} {Label(s.Name)} | {s.Id} | {s.Tabs.Count} tabs")) };
            case "tab.list":
                var match = space is null ? active : spaces.FirstOrDefault(s => s.Id.Equals(space, StringComparison.OrdinalIgnoreCase));
                if (match == null && space != null) {
                    var named = spaces.Where(s => s.Name.Equals(space, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (named.Length == 2) return Error("INVALID_PARAMS", "Ambiguous Space name; specify its ID.");
                    match = named.FirstOrDefault();
                }
                if (match == null) return Error("SPACE_NOT_FOUND", "No matching Space.");
                var tabs = match.Tabs.Select(t => new { id = t.Id, short_id = "t_" + t.Id[..Math.Min(4, t.Id.Length)],
                    space_id = match.Id, title = DisplayTitle(t.Title, t.Url), url = Origin(t.Url), active = t.Active,
                    loading = t.Loading }).ToArray();
                return new() { ["ok"] = true, ["space_id"] = match.Id, ["tabs"] = JsonSerializer.SerializeToNode(tabs),
                    ["text"] = tabs.Length == 0 ? "(no tabs)" : string.Join("\n", tabs.Select(t => $"{(t.active ? "*" : " ")}{t.id} | {t.title} | {t.url}")) };
            default: return Error("UNKNOWN_METHOD", "Unsupported command.");
        }
    }

    // Titles are page-controlled. Do not send terminal/bidi control bytes or raw URL fallback titles.
    private static string Label(string text) => new string(text.Take(512).Where(c => !char.IsControl(c) &&
        char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());
    private static string DisplayTitle(string title, string url) => title == url || Uri.TryCreate(title, UriKind.Absolute, out _)
        ? Origin(url) : Label(title);

    internal static string ApprovalTitle(string title, string url)
    {
        var safe = DisplayTitle(title,url).Trim();
        if (safe.Length <= 96) return safe;
        int cut = char.IsHighSurrogate(safe[95]) ? 95 : 96;
        return safe[..cut] + "…";
    }

    // Never return credentials, paths, queries, fragments, or local file names.
    internal static string Origin(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return "(local page)";
        string host;
        try { host = uri.IdnHost; }
        catch (UriFormatException) { return "(unknown site)"; }
        if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host.Trim('[',']') + "]";
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"{uri.Scheme}://{host}{port}";
    }

    internal static async Task<JsonObject> ReadAsync(Stream stream, int limit, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size <= 0 || size > limit) throw new InvalidDataException("Invalid Lino frame length.");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, ct);
        return JsonNode.Parse(body, documentOptions: StrictJson) as JsonObject ?? throw new InvalidDataException("Expected a JSON object.");
    }

    internal static async Task WriteAsync(Stream stream, JsonObject message, int limit, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        if (body.Length > limit) throw new InvalidDataException("Response exceeds the local bridge size limit.");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }
}
