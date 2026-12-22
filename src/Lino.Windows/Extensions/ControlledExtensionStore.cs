using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Lino.Windows.Engine;

namespace Lino.Windows.Extensions;

/// <summary>One explicitly installed local extension and its verified native manifest.</summary>
public sealed record InstalledControlledExtension(string PackageId, string Version, string Sha256,
    string AdaptedSha256, string AdaptedFolder, string ExpectedExtensionId, string PopupPath)
{
    internal string WorkerHash { get; init; } = "";
    public string Name { get; init; } = "";
    public IReadOnlyList<string> Permissions { get; init; } = [];
    public IReadOnlyList<string> HostPermissions { get; init; } = [];
    public IReadOnlyList<string> AdapterPermissions { get; init; } = [];
    public string? IconPath { get; init; }
    public string? OptionsPath { get; init; }
    public string? SidePanelPath { get; init; }
    public bool HasAction { get; init; }
    public int ManifestVersion { get; init; } = 3;
    public bool UsesActionReceipt { get; init; }
    public IReadOnlyDictionary<string, string> Commands { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Local package catalog and exact per-profile native registrations.
/// Legacy Immersive Translate retains its publisher-pinned verified asset.
/// Generic local MV3 packages use a separately consented source fingerprint, not publisher authentication.
/// </summary>
public sealed partial class ControlledExtensionStore
{
    public const string PackageId = "immersive-translate";
    public const string OfficialVersion = "1.36.5";
    public const string OfficialSha256 = "d4fa6d943de8f37895e52e453e4b389ed27488e7c28f2825838858da3cfb4060";
    public const string NativeId = "bpoadfkcbjbfhfodiogcnhhhpibjhbnh";
    public const string OfficialZipName = "chrome-immersive-translate-1.36.5.zip";
    const long OfficialZipBytes = 17016710;
    const long MaxExtractedBytes = 80 * 1024 * 1024;
    const int MaxEntries = 512;
    static readonly SemaphoreSlim PackageGate = new(1, 1);
    static readonly SemaphoreSlim ProfileGate = new(1, 1);
    readonly string root;
    string PackageFolder => Path.Combine(root, PackageId + "-" + OfficialVersion);
    string BindingsFolder => Path.Combine(root, "bindings");
    sealed record PackageRecord(string Version, string Sha256, string AdaptedSha256, string NativeId);
    sealed record ProfileBinding(string ProfilePath, string NativeId, string OriginalSha256, string AdaptedSha256, string? WorkerHash = null);

    public ControlledExtensionStore(string rootDirectory)
    {
        root = Path.GetFullPath(rootDirectory);
    }

    /// <summary>Pure explicit import. Never edits the selected ZIP or an existing package.</summary>
    public async Task<InstalledControlledExtension> InstallImmersiveTranslateAsync(string zipPath,
        CancellationToken cancellationToken = default)
    {
        await PackageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => CheckedUntrustedInput(() => Import(zipPath, cancellationToken)), cancellationToken).ConfigureAwait(false);
        }
        finally { PackageGate.Release(); }
    }

    InstalledControlledExtension Import(string source, CancellationToken token)
    {
        // Check selected bytes even if the official package already exists (avoid silent name-only acceptance).
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckOriginal(input);
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(PackageFolder))
            return VerifyPackage() ?? throw new InvalidDataException("Extension package disappeared.");

        MakeDirectory(root);
        var stage = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N"));
        MakeDirectory(stage);
        try
        {
            var original = Path.Combine(stage, OfficialZipName);
            input.Position = 0;
            using (var output = new FileStream(original, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            using (var saved = File.OpenRead(original)) CheckOriginal(saved);
            var adapted = Path.Combine(stage, "adapted");
            MakeDirectory(adapted);
            ExtractChecked(original, adapted, token);
            ValidateManifest(adapted);
            ControlledExtensionShim.Prepare(adapted);
            ValidateManifest(adapted);
            token.ThrowIfCancellationRequested();
            var record = new PackageRecord(OfficialVersion, OfficialSha256, HashDirectory(adapted), NativeId);
            File.WriteAllText(Path.Combine(stage, "package.json"), JsonSerializer.Serialize(record), new UTF8Encoding(false));
            Directory.Move(stage, PackageFolder);
            return VerifyPackage()!;
        }
        finally
        {
            // Stage is a new app-owned, random directory, never a selected source path.
            if (Directory.Exists(stage)) DeleteStage(stage, root);
        }
    }

    public InstalledControlledExtension? GetInstalledImmersiveTranslate() => VerifyPackage();

    private readonly object verificationLock = new();
    InstalledControlledExtension? VerifyPackage()
    {
        lock (verificationLock) return CheckedUntrustedInput(VerifyPackageCore);
    }

    InstalledControlledExtension? VerifyPackageCore()
    {
        if (!Directory.Exists(PackageFolder)) return null;
        RejectReparse(root);
        RejectReparse(PackageFolder);
        var metadata = Path.Combine(PackageFolder, "package.json");
        RejectReparse(metadata);
        var rec = JsonSerializer.Deserialize<PackageRecord>(File.ReadAllText(metadata))
            ?? throw new InvalidDataException("Missing extension metadata.");
        if (rec.Version != OfficialVersion || rec.Sha256 != OfficialSha256 || rec.NativeId != NativeId)
            throw new InvalidDataException("Extension metadata is not for the pinned publisher release.");
        var original = Path.Combine(PackageFolder, OfficialZipName);
        RejectReparse(original);
        using var file = File.OpenRead(original);
        CheckOriginal(file);
        var adapted = Path.Combine(PackageFolder, "adapted");
        ValidateManifest(adapted);
        if (!StringComparer.Ordinal.Equals(VerifyAdaptedTree(adapted, file, out var upgrade, out var commands, out var workerHash), rec.AdaptedSha256))
            throw new InvalidDataException("The adapted extension content changed after installation.");
        // Upgrade only the exact verified app-owned script, before profile
        // startup. Keep the original ZIP and existing profile bindings intact.
        if (upgrade != null)
        {
            var stage = Path.Combine(PackageFolder, ".worker-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(stage, upgrade);
                File.Move(stage, Path.Combine(adapted, ControlledExtensionShim.ScriptFile), true);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        return DescribeInstalled(new(PackageId, OfficialVersion, OfficialSha256, rec.AdaptedSha256, adapted, NativeId, "popup.html") { Commands = commands, WorkerHash = workerHash, UsesActionReceipt = true }, DescribeManifest(adapted));
    }

    /// <summary>Whether a profile under this exact user data folder was registered by Lino.</summary>
    public bool HasProfileBinding(string userDataFolder) => CheckedUntrustedInput(() => HasProfileBindingCore(userDataFolder));

    bool HasProfileBindingCore(string userDataFolder)
    {
        if (!Directory.Exists(BindingsFolder)) return false;
        RejectReparse(BindingsFolder);
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder)) + Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(BindingsFolder, "*.json"))
        {
            RejectReparse(file);
            var binding = ReadBinding(file);
            if (binding.ProfilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || StringComparer.OrdinalIgnoreCase.Equals(binding.ProfilePath, Path.TrimEndingDirectorySeparator(prefix)))
                return true;
        }
        return false;
    }

    public bool HasProfileBinding(CoreWebView2Profile profile) => CheckedUntrustedInput(() => ReadProfileBindings(ProfilePath(profile)).Count != 0);

    /// <summary>
    /// Only called before ordinary profile page creation, never for private/temporary/managed/WebRTC-protected profiles.
    /// A successful explicit disable removes the native installation and its profile-local extension data.
    /// The separately stored pinned package remains available for future explicit enable.
    /// </summary>
    public async Task<string?> ReconcileProfileAsync(CoreWebView2Profile profile, bool enabled,
        CancellationToken cancellationToken = default)
    {
        var result = await ReconcileProfileAsync(profile, enabled ? new[] { PackageId } : Array.Empty<string>(), cancellationToken);
        return result.GetValueOrDefault(PackageId);
    }
    static string ProfilePath(CoreWebView2Profile profile) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.ProfilePath)).ToUpperInvariant();
    string BindingFile(string profilePath) => Path.Combine(BindingsFolder,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profilePath))).ToLowerInvariant() + ".json");

    ProfileBinding ReadBinding(string file)
    {
        RejectReparse(file);
        var binding = JsonSerializer.Deserialize<ProfileBinding>(ReadBounded(file, ManifestLimit))
            ?? throw new InvalidDataException("Invalid extension profile registration.");
        if (string.IsNullOrWhiteSpace(binding.ProfilePath) || !Path.IsPathFullyQualified(binding.ProfilePath)
            || !StringComparer.Ordinal.Equals(binding.ProfilePath, Path.TrimEndingDirectorySeparator(Path.GetFullPath(binding.ProfilePath)).ToUpperInvariant())
            || !IsNativeId(binding.NativeId) || IsBuiltInId(binding.NativeId) || !IsDigest(binding.OriginalSha256)
            || (binding.NativeId == NativeId && binding.OriginalSha256 != OfficialSha256)
            || (binding.WorkerHash != null && !IsDigest(binding.WorkerHash))
            || !StringComparer.OrdinalIgnoreCase.Equals(file, BindingFileFor(binding.ProfilePath, binding.NativeId))
            || string.IsNullOrEmpty(binding.AdaptedSha256) || binding.AdaptedSha256.Length != 64 || binding.AdaptedSha256.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException("Invalid extension profile registration.");
        return binding;
    }

    static bool IsMalformedInput(Exception error) =>
        error is ArgumentException or FormatException or JsonException or KeyNotFoundException
        or CryptographicException or OverflowException or NotSupportedException or System.Security.SecurityException;

    static T CheckedUntrustedInput<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (Exception error) when (IsMalformedInput(error))
        { throw new InvalidDataException("Invalid controlled extension or profile data.", error); }
    }

    static void WriteBinding(string path, ProfileBinding binding)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(binding), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static void CheckOriginal(Stream stream)
    {
        if (stream.Length != OfficialZipBytes
            || !StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(stream)), OfficialSha256))
            throw new InvalidDataException("ZIP does not match the pinned official Immersive Translate v1.36.5 release.");
    }

    static void ValidateManifest(string adapted)
    {
        RejectReparse(adapted);
        var manifestPath = Path.Combine(adapted, "manifest.json");
        RejectReparse(manifestPath);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var m = doc.RootElement;
        var name = m.GetProperty("name").GetString();
        var key = m.GetProperty("key").GetString() ?? "";
        var hash = SHA256.HashData(Convert.FromBase64String(key));
        var id = new string(hash.Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) }).ToArray());
        if (m.GetProperty("manifest_version").GetInt32() != 3 || name != "__MSG_brandName__"
            || m.GetProperty("version").GetString() != OfficialVersion || id != NativeId
            || m.GetProperty("action").GetProperty("default_popup").GetString() != "popup.html"
            || !File.Exists(Path.Combine(adapted, "popup.html")))
            throw new InvalidDataException("Manifest does not identify the pinned extension.");
    }

    static void ExtractChecked(string original, string destination, CancellationToken token, int maxEntries = MaxEntries, long maxBytes = MaxExtractedBytes)
    {
        using var archive = ZipFile.OpenRead(original);
        if (archive.Entries.Count > maxEntries) throw new InvalidDataException("ZIP entry count exceeds limit.");
        long total = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var spelling = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var isDir = entry.FullName.EndsWith('/');
            var name = entry.FullName.TrimEnd('/');
            var destinationPath = CheckedPath(destination, name);
            if (!paths.Add(name)) throw new InvalidDataException("Duplicate ZIP entry.");
            if (name.Length > 512 || name.Count(c => c == '/') > 32)
                throw new InvalidDataException("Unsafe extension ZIP path depth.");
            // Include implicit directory parents, not only explicit archive entries.
            for (int end = name.Length; end > 0; end = name.LastIndexOf('/', end-1))
            {
                var componentPath=name[..end];
                if (spelling.TryGetValue(componentPath,out var existingSpelling) && existingSpelling != componentPath)
                    throw new InvalidDataException("Case-colliding extension ZIP paths.");
                spelling[componentPath]=componentPath;
            }
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((unixType != 0 && unixType != 0x8000 && unixType != 0x4000)
                || ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException("ZIP entry is a link or special file.");
            if (isDir)
            {
                if (entry.Length != 0) throw new InvalidDataException("Nonempty directory entry.");
                Directory.CreateDirectory(destinationPath);
                continue;
            }
            total = checked(total + entry.Length);
            if (total > maxBytes) throw new InvalidDataException("ZIP exceeds the extraction quota.");
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using var from = entry.Open();
            using var to = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[64 * 1024];
            long copied = 0;
            int count;
            while ((count = from.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                copied += count;
                if (copied > entry.Length) throw new InvalidDataException("ZIP member exceeded advertised size.");
                to.Write(buffer, 0, count);
            }
            if (copied != entry.Length) throw new InvalidDataException("Truncated ZIP member.");
        }
    }

    static string CheckedPath(string destination, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || Path.IsPathRooted(name))
            throw new InvalidDataException("Unsafe extension ZIP path.");
        foreach (var segment in name.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == ".." || segment.EndsWith('.') || segment.EndsWith(' ')
                || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || IsDeviceName(segment))
                throw new InvalidDataException("Unsafe extension ZIP path component.");
        }
        var full = Path.GetFullPath(Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP path escaped the extension directory.");
        return full;
    }

    static bool IsDeviceName(string segment)
    {
        var baseName = segment.Split('.')[0].TrimEnd(' ', '.').ToUpperInvariant();
        return baseName is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (baseName.Length == 4 && (baseName.StartsWith("COM", StringComparison.Ordinal) || baseName.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(baseName[3]));
    }

    // Re-derive the trusted adapted tree from the publisher-pinned ZIP on every verification.
    // The metadata hash is an integrity receipt, never the authority for accepted bytes.
    // Read native/ZIP streams directly, without extracting a second tree or retaining full scripts in memory.
    static string VerifyAdaptedTree(string adapted, Stream pinnedZip, out byte[]? upgrade, out IReadOnlyDictionary<string, string> commands, out string workerHash)
    {
        pinnedZip.Position = 0;
        using var archive = new ZipArchive(pinnedZip, ZipArchiveMode.Read, leaveOpen: true);
        var sourceFiles = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.TrimEnd('/');
            CheckedPath(adapted, name);
            if (entry.FullName.EndsWith('/')) directories.Add(name);
            else sourceFiles.Add(name, entry);
            AddParents(name, directories);
        }
        if (!sourceFiles.TryGetValue("manifest.json", out var manifest))
            throw new InvalidDataException("The pinned ZIP has no root manifest.");
        byte[] manifestBytes;
        using (var stream = manifest.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            manifestBytes = buffer.ToArray();
        }

        var expectedFiles = sourceFiles.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var extra in ControlledExtensionShim.AdapterFiles)
        {
            CheckedPath(adapted, extra);
            if (!expectedFiles.Add(extra)) throw new InvalidDataException("Adapter filename collides with the original package.");
            AddParents(extra, directories);
        }
        var foundFiles = new HashSet<string>(StringComparer.Ordinal);
        var foundDirs = new HashSet<string>(StringComparer.Ordinal);
        // Traverse with a bounded stack. Refuse unrecognized paths before visiting them.
        var pending = new Stack<string>();
        pending.Push(adapted);
        while (pending.TryPop(out var folder))
        {
            RejectReparse(folder);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                RejectReparse(path);
                var relative = Path.GetRelativePath(adapted, path).Replace('\\', '/');
                CheckedPath(adapted, relative);
                if (relative == "_metadata" && Directory.Exists(path))
                {
                    VerifyNativeMetadata(path);
                    continue;
                }
                if (Directory.Exists(path))
                {
                    if (!directories.Contains(relative) || !foundDirs.Add(relative))
                        throw new InvalidDataException("Unexpected directory in the adapted extension.");
                    pending.Push(path);
                }
                else if (!expectedFiles.Contains(relative) || !foundFiles.Add(relative))
                    throw new InvalidDataException("Unexpected file in the adapted extension.");
            }
        }
        if (!expectedFiles.SetEquals(foundFiles) || !directories.SetEquals(foundDirs))
            throw new InvalidDataException("An expected adapted extension file or directory is missing.");

        commands = ExtensionCommands.Read(manifestBytes);
        var adapter = ControlledExtensionShim.Verify(adapted, manifestBytes);
        upgrade = adapter.Upgrade ? adapter.Current : null;
        workerHash = Convert.ToHexString(SHA256.HashData(adapter.Current));
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        foreach (var relative in foundFiles.OrderBy(name => name, StringComparer.Ordinal))
        {
            var path = CheckedPath(adapted, relative);
            using var installedFile = File.OpenRead(path);
            total = checked(total + installedFile.Length);
            if (total > MaxExtractedBytes) throw new InvalidDataException("Adapted extension exceeds quota.");
            // The binding digest identifies the original installation. Both
            // versions are byte-checked independently against generated code.
            if (relative == ControlledExtensionShim.ScriptFile)
            {
                var bytes = adapter.Upgrade ? adapter.Legacy : adapter.Current;
                if (installedFile.Length != bytes.Length ||
                    !SHA256.HashData(installedFile).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                    throw new InvalidDataException("Worker changed during verification.");
                digest.AppendData(Encoding.UTF8.GetBytes(relative + "\n" + adapter.Legacy.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"));
                digest.AppendData(SHA256.HashData(adapter.Legacy));
                continue;
            }
            var fileHash = SHA256.HashData(installedFile);
            if (relative != "manifest.json" && sourceFiles.TryGetValue(relative, out var original))
            {
                if (installedFile.Length != original.Length)
                    throw new InvalidDataException("A publisher file differs from the pinned ZIP.");
                using var publisherBytes = original.Open();
                if (!CryptographicOperations.FixedTimeEquals(fileHash, SHA256.HashData(publisherBytes)))
                    throw new InvalidDataException("A publisher file differs from the pinned ZIP.");
            }
            digest.AppendData(Encoding.UTF8.GetBytes(relative + "\n" + installedFile.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"));
            digest.AppendData(fileHash);
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }

    // Chromium reserves _metadata for generated extension metadata. This pinned package
    // contains exactly one static DNR JSON resource, request_modifier_rule.json (ruleset_1).
    // Chromium's unpacked loader itself deletes/rebuilds generated indexed rulesets and
    // enforces indexed-rule checksums recorded in its profile. Verify the precise reserved
    // path, bounded on-disk format and all canonical publisher JSON/JS/HTML separately.
    // Never allow arbitrary _metadata contents or include this cache in the package hash.
    // References:
    // https://chromium.googlesource.com/chromium/src/+/refs/heads/main/extensions/browser/api/declarative_net_request/
    // https://chromium.googlesource.com/chromium/src/+/refs/heads/main/extensions/browser/api/declarative_net_request/utils.cc
    // https://chromium.googlesource.com/chromium/src/+/refs/heads/main/extensions/browser/api/declarative_net_request/flat/extension_ruleset.fbs
    static void VerifyNativeMetadata(string metadata)
    {
        RejectReparse(metadata);
        var children = Directory.GetFileSystemEntries(metadata);
        if (children.Length != 1 || Path.GetFileName(children[0]) != "generated_indexed_rulesets" || !Directory.Exists(children[0]))
            throw new InvalidDataException("Unexpected Chromium extension metadata.");
        var indexFolder = children[0];
        RejectReparse(indexFolder);
        var indexes = Directory.GetFileSystemEntries(indexFolder);
        if (indexes.Length != 1 || Path.GetFileName(indexes[0]) != "_ruleset1" || !File.Exists(indexes[0]))
            throw new InvalidDataException("Unexpected Chromium indexed extension ruleset.");
        RejectReparse(indexes[0]);
        using var stream = File.OpenRead(indexes[0]);
        if (stream.Length < 32 || stream.Length > 256 * 1024)
            throw new InvalidDataException("Chromium generated ruleset is outside its expected size limit.");
        // Versioned format: the prefix followed by a decimal schema version, then
        // a FlatBuffer whose file identifier is EXTR. Check basic root offset bounds;
        // Chromium's own schema verifier, checksum and reindex process validate content.
        var prefix = "---------Version="u8;
        Span<byte> header = stackalloc byte[32];
        stream.ReadExactly(header);
        if (!header.StartsWith(prefix))
            throw new InvalidDataException("Chromium generated ruleset has an unknown header.");
        for (int digits = 1; digits <= 6; digits++)
        {
            var version = header.Slice(prefix.Length, digits);
            bool numeric = version[0] != (byte)'0';
            foreach (byte b in version) numeric &= b >= (byte)'0' && b <= (byte)'9';
            if (!numeric) break;
            int flat = prefix.Length + digits;
            if (!header.Slice(flat + 4, 4).SequenceEqual("EXTR"u8)) continue;
            uint offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(flat, 4));
            if (offset >= 8 && offset % 4 == 0 && offset <= stream.Length - flat - 4)
                return;
        }
        throw new InvalidDataException("Chromium generated ruleset is not the expected indexed FlatBuffer.");
    }


    static void AddParents(string name, HashSet<string> directories)
    {
        for (var slash = name.LastIndexOf('/'); slash >= 0; slash = name.LastIndexOf('/', slash - 1))
            directories.Add(name[..slash]);
    }


    static string HashDirectory(string basePath)
    {
        var files = EnumerateChecked(basePath).Select(path => (path, relative: Path.GetRelativePath(basePath, path).Replace('\\', '/')))
            .OrderBy(pair => pair.relative, StringComparer.Ordinal).ToArray();
        if (files.Length == 0 || files.Length > MaxEntries + 32) throw new InvalidDataException("Invalid adapted extension file count.");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        foreach (var (path, relative) in files)
        {
            CheckedPath(basePath, relative);
            using var stream = File.OpenRead(path);
            total = checked(total + stream.Length);
            if (total > MaxExtractedBytes) throw new InvalidDataException("Adapted extension exceeds quota.");
            digest.AppendData(Encoding.UTF8.GetBytes(relative + "\n" + stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"));
            digest.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }

    static IEnumerable<string> EnumerateChecked(string folder)
    {
        RejectReparse(folder);
        foreach (var item in Directory.EnumerateFileSystemEntries(folder))
        {
            RejectReparse(item);
            if (Directory.Exists(item))
                foreach (var path in EnumerateChecked(item)) yield return path;
            else yield return item;
        }
    }

    static void RejectReparse(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Extension content contains a reparse point.");
    }

    static void MakeDirectory(string path)
    {
        Directory.CreateDirectory(path);
        RejectReparse(path);
    }

    static void DeleteStage(string folder, string parent)
    {
        var full = Path.GetFullPath(folder);
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(full), parent)
            || !Path.GetFileName(full).StartsWith(".import-", StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing to remove an unexpected staging directory.");
        _ = EnumerateChecked(full).ToArray();
        Directory.Delete(full, true);
    }
}
