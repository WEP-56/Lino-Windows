using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lino.Windows.Extensions;

public sealed partial class ControlledExtensionStore
{
    static bool IsDigest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static bool IsNativeId(string? value) => value is { Length: 32 } && value.All(c => c is >= 'a' and <= 'p');
    static bool IsBuiltInId(string id) => id is "dgiklkfkllikcanfonkcabmbdfmgleag" or "mhjfbmdgcfjbbpaeojofohoefgiehjai" or Lino.Windows.Privacy.WebRtcProfileExtension.Id;
    static void RejectReservedNativeId(string id)
    {
        if (id == NativeId || IsBuiltInId(id)) throw new InvalidDataException("This extension identity is reserved.");
    }
    static string IdFromKey(string key)
    {
        if (key.Length == 0) return "";
        if (key.Length > 16384) throw new InvalidDataException("Extension public key is too large.");
        var bytes = Convert.FromBase64String(key);
        if (bytes.Length is < 1 or > 8192) throw new InvalidDataException("Invalid extension key.");
        var digest = SHA256.HashData(bytes);
        return new string(digest.Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) }).ToArray());
    }
    static byte[] ManifestWithKey(byte[] bytes, string key, string originalKey)
    {
        if (originalKey.Length != 0) return bytes;
        var node = JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException("Invalid manifest.");
        node["key"] = key;
        return Encoding.UTF8.GetBytes(node.ToJsonString());
    }
    static ManifestFacts DescribeManifest(string folder)
    {
        RejectReparse(folder);
        var bytes = ReadBounded(Path.Combine(folder, "manifest.json"), ManifestLimit);
        using var doc = JsonDocument.Parse(bytes);
        var m = doc.RootElement;
        CheckJsonProperties(m);
        if (m.ValueKind != JsonValueKind.Object || m.GetProperty("manifest_version").GetInt32() != 3)
            throw new InvalidDataException("Only Chromium Manifest V3 extensions are supported.");
        string name = m.GetProperty("name").GetString() ?? throw new InvalidDataException("Missing extension name.");
        string version = m.GetProperty("version").GetString() ?? throw new InvalidDataException("Missing extension version.");
        var parts = version.Split('.');
        if (version.Length > 24 || parts.Length is < 1 or > 4 ||
            parts.Any(p => p.Length == 0 || p.Any(c => !char.IsAsciiDigit(c)) || !ushort.TryParse(p, out _)))
            throw new InvalidDataException("Invalid extension version.");
        if (name.StartsWith("__MSG_", StringComparison.OrdinalIgnoreCase) && name.EndsWith("__", StringComparison.Ordinal) &&
            m.TryGetProperty("default_locale", out var locale) && locale.GetString() is { Length: > 0 } language)
        {
            var messagesPath = CheckedPath(folder, "_locales/" + language + "/messages.json");
            if (File.Exists(messagesPath))
            {
                using var messages = JsonDocument.Parse(ReadBounded(messagesPath, ManifestLimit));
                var keyName = name[6..^2];
                foreach (var item in messages.RootElement.EnumerateObject())
                    if (item.Name.Equals(keyName, StringComparison.OrdinalIgnoreCase) &&
                        item.Value.TryGetProperty("message", out var message) && message.GetString() is { Length: > 0 } localized)
                    { name = localized; break; }
            }
        }
        if (name.Length is < 1 or > 256 || name.Any(char.IsControl)) throw new InvalidDataException("Invalid extension name.");
        string key = m.TryGetProperty("key", out var keyProperty) ? keyProperty.GetString() ?? "" : "";
        string id = IdFromKey(key);
        var permissions = ReadStrings(m, "permissions").Concat(ReadStrings(m, "optional_permissions").Select(v => "optional: " + v)).Distinct(StringComparer.Ordinal).ToArray();
        var hostPermissions = ReadStrings(m, "host_permissions").Concat(ReadStrings(m, "optional_host_permissions").Select(v => "optional: " + v)).ToList();
        if (m.TryGetProperty("content_scripts", out var scripts))
            foreach (var script in scripts.EnumerateArray())
                hostPermissions.AddRange(ReadStrings(script, "matches").Select(v => "content script: " + v));
        string popup = "";
        string? icon = null;
        bool hasAction = m.TryGetProperty("action", out var action);
        if (hasAction)
        {
            if (action.TryGetProperty("default_popup", out var p)) popup = ValidateResource(folder, p.GetString()) ?? "";
            if (action.TryGetProperty("default_icon", out var i)) icon = ChooseIcon(folder, i);
        }
        if (icon == null && m.TryGetProperty("icons", out var icons)) icon = ChooseIcon(folder, icons);
        string? sidePanel = null;
        if (m.TryGetProperty("side_panel", out var panel))
        {
            if(panel.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid side panel declaration.");
            sidePanel=ValidateResource(folder,panel.GetProperty("default_path").GetString())
                ?? throw new InvalidDataException("A default side panel requires a local manifest path.");
            if(!permissions.Contains("sidePanel",StringComparer.Ordinal)) throw new InvalidDataException("A side panel requires the declared sidePanel permission.");
        }
        string? options = null;
        if (m.TryGetProperty("options_ui", out var o) && o.TryGetProperty("page", out var page)) options = ValidateResource(folder, page.GetString());
        else if (m.TryGetProperty("options_page", out var op)) options = ValidateResource(folder, op.GetString());
        if (m.TryGetProperty("background", out var b) && b.TryGetProperty("service_worker", out var sw))
            _ = ValidateResource(folder, sw.GetString()) ?? throw new InvalidDataException("Invalid manifest worker path.");
        int dnr = 0;
        if (m.TryGetProperty("declarative_net_request", out var d) && d.TryGetProperty("rule_resources", out var rules))
        {
            dnr = rules.GetArrayLength();
            if (dnr > 100) throw new InvalidDataException("Too many static extension rulesets.");
            foreach (var rule in rules.EnumerateArray())
                _ = ValidateResource(folder, rule.GetProperty("path").GetString()) ?? throw new InvalidDataException("Invalid static extension ruleset path.");
        }
        return new(name, version, id, key, permissions, hostPermissions.Distinct(StringComparer.Ordinal).ToArray(), icon, options, popup, dnr, bytes, sidePanel, hasAction);
    }

    static void CheckJsonProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject())
            {
                if (!fields.Add(p.Name)) throw new InvalidDataException("Duplicate manifest property.");
                CheckJsonProperties(p.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var p in value.EnumerateArray()) CheckJsonProperties(p);
    }
    static IEnumerable<string> ReadStrings(JsonElement m, string name)
    {
        if (!m.TryGetProperty(name, out var values)) yield break;
        if (values.GetArrayLength() > 512) throw new InvalidDataException("Too many declared extension permissions.");
        foreach (var v in values.EnumerateArray())
        {
            var s = v.GetString() ?? throw new InvalidDataException("Invalid extension permission.");
            if (s.Length is < 1 or > 2048 || s.Any(char.IsControl)) throw new InvalidDataException("Invalid extension permission.");
            yield return s;
        }
    }
    static string? ValidateResource(string folder, string? resource)
    {
        if (string.IsNullOrEmpty(resource)) return null;
        if (resource.Length > 240 || resource.Contains('%') || resource.Contains('#') || resource.Contains('?'))
            throw new InvalidDataException("Extension resource must use a local relative path.");
        var path = CheckedPath(folder, resource);
        if (!File.Exists(path)) throw new InvalidDataException("An extension manifest resource is missing: " + resource);
        RejectReparse(path);
        return resource;
    }
    static string? ChooseIcon(string folder, JsonElement icons)
    {
        if (icons.ValueKind == JsonValueKind.String) return ValidateResource(folder, icons.GetString());
        var candidates = icons.EnumerateObject().Select(p => (p, size: int.TryParse(p.Name, out int n) ? n : 0))
            .Where(x => x.size is >= 1 and <= 1024).OrderBy(x => Math.Abs(x.size - 48)).ToArray();
        return candidates.Length == 0 ? null : ValidateResource(folder, candidates[0].p.Value.GetString());
    }

    static byte[] ReadBounded(string path, int limit)
    {
        RejectReparse(path);
        using var file = File.OpenRead(path);
        if (file.Length < 1 || file.Length > limit) throw new InvalidDataException("Extension metadata exceeds size limit.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Extension metadata changed while reading.");
        return bytes;
    }
    static byte[] FileDigest(string path)
    {
        RejectReparse(path);
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    static string StageSource(string source, string stage, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        RejectReparse(source);
        var input = Path.Combine(stage, "input");
        MakeDirectory(input);
        if (Directory.Exists(source))
        {
            if (input.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose an unpacked extension, not its managed storage ancestor.");
            CopyTree(source, input, token);
        }
        else
        {
            if (!Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Choose a ZIP or unpacked directory.");
            if (new FileInfo(source).Length > GenericMaxBytes) throw new InvalidDataException("Extension ZIP exceeds size limit.");
            ExtractChecked(source, input, token, GenericMaxEntries, GenericMaxBytes);
        }
        if (File.Exists(Path.Combine(input, "manifest.json"))) return input;
        var entries = Directory.GetFileSystemEntries(input);
        if (entries.Length == 1 && Directory.Exists(entries[0]) && File.Exists(Path.Combine(entries[0], "manifest.json")))
        {
            var normalized = Path.Combine(stage, "normalized");
            Directory.Move(entries[0], normalized);
            Directory.Delete(input);
            return normalized;
        }
        throw new InvalidDataException("An MV3 extension requires a root manifest.json.");
    }

    sealed record TreeMember(string Relative, string Path, bool Directory, long Length);
    static IReadOnlyList<TreeMember> ReadTree(string rootFolder, int dnrRules = 0)
    {
        var entries = new List<TreeMember>();
        var folders = new Stack<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        folders.Push(rootFolder);
        long total = 0;
        while (folders.TryPop(out var folder))
        {
            RejectReparse(folder);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                RejectReparse(path);
                string relative = Path.GetRelativePath(rootFolder, path).Replace('\\', '/');
                CheckedPath(rootFolder, relative);
                if (relative.Length > 512 || relative.Count(c => c == '/') > 32 || !names.Add(relative))
                    throw new InvalidDataException("Invalid extension directory structure.");
                bool directory = Directory.Exists(path);
                if (relative.Equals("_metadata", StringComparison.OrdinalIgnoreCase))
                {
                    if (relative != "_metadata" || !directory || dnrRules == 0)
                        throw new InvalidDataException("Extension source contains reserved Chromium metadata.");
                    VerifyGenericMetadata(path, dnrRules);
                    continue;
                }
                var length = directory ? 0 : new FileInfo(path).Length;
                total = checked(total + length);
                if (entries.Count >= GenericMaxEntries || total > GenericMaxBytes) throw new InvalidDataException("Extension exceeds local package quota.");
                entries.Add(new(relative, path, directory, length));
                if (directory) folders.Push(path);
            }
        }
        return entries;
    }
    static string TreeFingerprint(string folder, CancellationToken token, int dnrRules = 0)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var member in ReadTree(folder, dnrRules).OrderBy(x => x.Relative, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            digest.AppendData(Encoding.UTF8.GetBytes(member.Relative + "\n" + (member.Directory ? "D" : member.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)) + "\n"));
            if (!member.Directory) digest.AppendData(FileDigest(member.Path));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }
    static void CopyTree(string source, string destination, CancellationToken token)
    {
        foreach (var item in ReadTree(source).OrderBy(x => x.Relative, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var target = CheckedPath(destination, item.Relative);
            if (item.Directory) { MakeDirectory(target); continue; }
            MakeDirectory(Path.GetDirectoryName(target)!);
            using var input = File.OpenRead(item.Path);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (input.Length != item.Length) throw new InvalidDataException("Extension source changed while importing.");
            var buffer = new byte[64 * 1024];
            long remaining = item.Length;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (count == 0) throw new InvalidDataException("Extension source was truncated.");
                output.Write(buffer, 0, count);
                remaining -= count;
            }
            if (input.ReadByte() != -1) throw new InvalidDataException("Extension source grew during import.");
        }
    }

    // Exclude only reserved, structurally checked Chromium DNR indexes. Original JSON remains hash-verified.
    static void VerifyGenericMetadata(string metadata, int declaredRules)
    {
        RejectReparse(metadata);
        var entries = Directory.GetFileSystemEntries(metadata);
        if (entries.Length != 1 || Path.GetFileName(entries[0]) != "generated_indexed_rulesets" || !Directory.Exists(entries[0]))
            throw new InvalidDataException("Unknown native extension metadata.");
        RejectReparse(entries[0]);
        var files = Directory.GetFileSystemEntries(entries[0]);
        if (files.Length > declaredRules) throw new InvalidDataException("Unexpected static extension ruleset count.");
        long total = 0;
        var header = new byte[32];
        foreach (var path in files)
        {
            RejectReparse(path);
            var name = Path.GetFileName(path);
            if (!File.Exists(path) || !name.StartsWith("_ruleset", StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan(8), out int n) || n < 1 || n > declaredRules ||
                name != "_ruleset" + n.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidDataException("Unexpected native extension index path.");
            using var stream = File.OpenRead(path);
            total = checked(total + stream.Length);
            if (stream.Length < 32 || total > GenericMaxBytes) throw new InvalidDataException("Unexpected native extension index size.");
            stream.ReadExactly(header);
            var prefix = "---------Version="u8;
            bool valid = false;
            if (header.AsSpan().StartsWith(prefix))
                for (int digits = 1; digits <= 6; digits++)
                {
                    var version = header.AsSpan(prefix.Length, digits);
                    bool numeric = version[0] != (byte)'0';
                    foreach (var b in version) numeric &= b >= (byte)'0' && b <= (byte)'9';
                    if (!numeric) break;
                    int flat = prefix.Length + digits;
                    if (!header.AsSpan(flat + 4, 4).SequenceEqual("EXTR"u8)) continue;
                    uint offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(flat, 4));
                    if (offset >= 8 && offset % 4 == 0 && offset <= stream.Length - flat - 4) { valid = true; break; }
                }
            if (!valid) throw new InvalidDataException("Unknown native extension index format.");
        }
    }
}
