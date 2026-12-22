using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Extensions;

public sealed record ExtensionInstallPreview(string Name, string Version, string PackageId,
    string ExpectedExtensionId, IReadOnlyList<string> Permissions, IReadOnlyList<string> HostPermissions,
    string SourceFingerprint, string? IconPath, string? OptionsPath, string PopupPath, int ManifestVersion)
{
    public IReadOnlyList<string> AdapterPermissions { get; init; } = [];
    public bool UsesActionReceipt { get; init; }
    public string? SidePanelPath { get; init; }
    public bool HasAction { get; init; }
}

public sealed partial class ControlledExtensionStore
{
    const int GenericMaxEntries = 8192;
    const long GenericMaxBytes = 256L * 1024 * 1024;
    const int ManifestLimit = 1024 * 1024;
    string GenericRoot => Path.Combine(root, "generic");
    sealed record ManifestFacts(string Name, string Version, string NativeId, string Key,
        IReadOnlyList<string> Permissions, IReadOnlyList<string> HostPermissions, string? IconPath,
        string? OptionsPath, string PopupPath, int DnrRules, byte[] Bytes, string? SidePanelPath, bool HasAction);
    sealed record GenericRecord(string NativeId, string SourceFingerprint, string AdaptedFingerprint, string ManagedKey, bool UsesReceipt);

    public async Task<ExtensionInstallPreview> PreviewInstallAsync(string source, CancellationToken cancellationToken = default)
    {
        await PackageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => CheckedUntrustedInput(() =>
        {
            var stage = CreateGenericStage();
            try
            {
                var tree = StageSource(source, stage, cancellationToken);
                var facts = DescribeManifest(tree);
                var fingerprint = TreeFingerprint(tree, cancellationToken);
                bool pinned = facts.NativeId == NativeId;
                if (pinned) CheckPinnedSource(source); else RejectReservedNativeId(facts.NativeId);
                var existing = pinned ? null : FindGenericBySource(fingerprint);
                bool receipt = pinned || ControlledExtensionShim.CanPrepareGeneric(facts.Bytes);
                string[] added = !pinned && receipt && !facts.Permissions.Contains("contextMenus") ? ["contextMenus"] : [];
                return new ExtensionInstallPreview(facts.Name, facts.Version, pinned ? PackageId : existing?.PackageId ?? facts.NativeId,
                    pinned ? NativeId : existing?.ExpectedExtensionId ?? facts.NativeId, facts.Permissions.Concat(added).Distinct(StringComparer.Ordinal).ToArray(),
                    facts.HostPermissions, fingerprint, facts.IconPath, facts.OptionsPath, facts.PopupPath, 3)
                    { AdapterPermissions = added, UsesActionReceipt = receipt, SidePanelPath = facts.SidePanelPath, HasAction = facts.HasAction };
            }
            finally { if (Directory.Exists(stage)) DeleteStage(stage, root); }
        }), cancellationToken).ConfigureAwait(false); }
        finally { PackageGate.Release(); }
    }

    /// <summary>Installs precisely the bytes previously previewed. Never executes code to inspect the manifest.</summary>
    public async Task<InstalledControlledExtension> InstallAsync(string source, string expectedFingerprint, CancellationToken cancellationToken = default)
    {
        if (!IsDigest(expectedFingerprint)) throw new ArgumentException("Invalid package preview fingerprint.");
        await PackageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => CheckedUntrustedInput(() =>
        {
            var stage = CreateGenericStage();
            try
            {
                var tree = StageSource(source, stage, cancellationToken);
                var facts = DescribeManifest(tree);
                var fingerprint = TreeFingerprint(tree, cancellationToken);
                if (fingerprint != expectedFingerprint) throw new InvalidDataException("Extension changed after permission preview. Preview it again.");
                if (facts.NativeId == NativeId) { CheckPinnedSource(source); return Import(source, cancellationToken); }
                RejectReservedNativeId(facts.NativeId);
                if (FindGenericBySource(fingerprint) is { } existing) return existing;
                string key = facts.Key;
                // Keyless developer packages get a genuine managed public key. This is not a Web Store identity.
                if (key.Length == 0) { using var rsa = RSA.Create(2048); key = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()); }
                var id = IdFromKey(key);
                RejectReservedNativeId(id);
                if (Directory.Exists(GenericFolder(id)))
                    throw new InvalidOperationException("This identity is already installed. Disable and uninstall before installing another version.");
                var original = Path.Combine(stage, "original");
                Directory.Move(tree, original);
                var adapted = Path.Combine(stage, "adapted");
                MakeDirectory(adapted);
                CopyTree(original, adapted, cancellationToken);
                var manifest = ManifestWithKey(facts.Bytes, key, facts.Key);
                File.WriteAllBytes(Path.Combine(adapted, "manifest.json"), manifest);
                bool receipt = ControlledExtensionShim.CanPrepareGeneric(manifest);
                if (receipt) ControlledExtensionShim.PrepareGeneric(adapted);
                var record = new GenericRecord(id, fingerprint, TreeFingerprint(adapted, cancellationToken), key, receipt);
                File.WriteAllText(Path.Combine(stage, "package.json"), JsonSerializer.Serialize(record), new UTF8Encoding(false));
                VerifyGenericTree(stage, record);
                MakeDirectory(GenericRoot);
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(stage, GenericFolder(id));
                return VerifyGenericPackage(id);
            }
            finally { if (Directory.Exists(stage)) DeleteStage(stage, root); }
        }), cancellationToken).ConfigureAwait(false); }
        finally { PackageGate.Release(); }
    }

    public IReadOnlyList<InstalledControlledExtension> GetInstalledExtensions() => CheckedUntrustedInput(() =>
    {
        var list = new List<InstalledControlledExtension>();
        if (VerifyPackage() is { } immersive) list.Add(immersive);
        if (Directory.Exists(GenericRoot))
        {
            RejectReparse(GenericRoot);
            foreach (var dir in Directory.EnumerateDirectories(GenericRoot).OrderBy(x => x, StringComparer.Ordinal))
                list.Add(VerifyGenericPackage(Path.GetFileName(dir)));
            if (Directory.EnumerateFiles(GenericRoot).Any()) throw new InvalidDataException("Unknown extension catalog data.");
        }
        return list;
    });

    public InstalledControlledExtension? GetInstalledExtension(string packageId) => CheckedUntrustedInput(() =>
        packageId == PackageId ? VerifyPackage() :
        IsNativeId(packageId) && packageId != NativeId && Directory.Exists(GenericFolder(packageId)) ? VerifyGenericPackage(packageId) : null);

    public async Task UninstallAsync(string packageId, CancellationToken cancellationToken = default)
    {
        await ProfileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PackageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var package = GetInstalledExtension(packageId) ?? throw new InvalidOperationException("Extension is not installed.");
                if (Directory.Exists(BindingsFolder))
                {
                    RejectReparse(BindingsFolder);
                    foreach (var file in Directory.EnumerateFiles(BindingsFolder, "*.json"))
                        if (ReadBinding(file).NativeId == package.ExpectedExtensionId)
                            throw new InvalidOperationException("Disable the extension in all Spaces, restart and open those Spaces before uninstalling.");
                }
                var folder = packageId == PackageId ? PackageFolder : GenericFolder(packageId);
                var parent = packageId == PackageId ? root : GenericRoot;
                if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)), parent))
                    throw new InvalidOperationException("Unexpected managed package path.");
                _ = EnumerateChecked(folder).ToArray();
                Directory.Delete(folder, true);
            }
            finally { PackageGate.Release(); }
        }
        finally { ProfileGate.Release(); }
    }

    static InstalledControlledExtension DescribeInstalled(InstalledControlledExtension result, ManifestFacts facts) =>
        result with { Name = facts.Name, Permissions = facts.Permissions, HostPermissions = facts.HostPermissions,
            IconPath = facts.IconPath, OptionsPath = facts.OptionsPath, ManifestVersion = 3, SidePanelPath = facts.SidePanelPath, HasAction = facts.HasAction };

    string CreateGenericStage()
    {
        MakeDirectory(root);
        var stage = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N"));
        MakeDirectory(stage);
        return stage;
    }
    static void CheckPinnedSource(string source)
    {
        if (!File.Exists(source)) throw new InvalidDataException("Immersive Translate must use its exact approved ZIP.");
        using var stream = File.OpenRead(source);
        CheckOriginal(stream);
    }
    string GenericFolder(string id)
    {
        if (!IsNativeId(id) || id == NativeId) throw new InvalidDataException("Invalid generic extension identity.");
        return Path.Combine(GenericRoot, id);
    }
    InstalledControlledExtension? FindGenericBySource(string fingerprint)
    {
        if (!Directory.Exists(GenericRoot)) return null;
        RejectReparse(GenericRoot);
        foreach (var dir in Directory.EnumerateDirectories(GenericRoot))
        {
            var id = Path.GetFileName(dir);
            if (ReadGenericRecord(GenericFolder(id)).SourceFingerprint == fingerprint) return VerifyGenericPackage(id);
        }
        return null;
    }
    // Local consent receipt: detects file corruption, not a publisher signature or boundary against same-user malware.
    static GenericRecord ReadGenericRecord(string folder)
    {
        RejectReparse(folder);
        var record = JsonSerializer.Deserialize<GenericRecord>(ReadBounded(Path.Combine(folder, "package.json"), ManifestLimit))
            ?? throw new InvalidDataException("Missing local extension metadata.");
        if (!IsNativeId(record.NativeId) || !IsDigest(record.SourceFingerprint) || !IsDigest(record.AdaptedFingerprint) ||
            string.IsNullOrWhiteSpace(record.ManagedKey) || IdFromKey(record.ManagedKey) != record.NativeId)
            throw new InvalidDataException("Invalid local extension metadata.");
        RejectReservedNativeId(record.NativeId);
        return record;
    }
    InstalledControlledExtension VerifyGenericPackage(string id)
    {
        RejectReparse(root);
        RejectReparse(GenericRoot);
        var folder = GenericFolder(id);
        var record = ReadGenericRecord(folder);
        if (record.NativeId != id) throw new InvalidDataException("Package directory identity mismatch.");
        return VerifyGenericTree(folder, record);
    }

    static InstalledControlledExtension VerifyGenericTree(string folder, GenericRecord record)
    {
        var original = Path.Combine(folder, "original");
        var adapted = Path.Combine(folder, "adapted");
        var sourceEntries = ReadTree(original).ToDictionary(x => x.Relative, StringComparer.Ordinal);
        var facts = DescribeManifest(original);
        var adaptedEntries = ReadTree(adapted, facts.DnrRules).ToDictionary(x => x.Relative, StringComparer.Ordinal);
        if (TreeFingerprint(original, CancellationToken.None) != record.SourceFingerprint)
            throw new InvalidDataException("The consented source extension has changed.");
        if (facts.Key.Length != 0 && facts.Key != record.ManagedKey) throw new InvalidDataException("Extension key changed.");
        var manifest = ManifestWithKey(facts.Bytes, record.ManagedKey, facts.Key);
        if (record.UsesReceipt && !ControlledExtensionShim.CanPrepareGeneric(manifest)) throw new InvalidDataException("Extension adapter configuration changed.");
        string workerHash = "";
        if (record.UsesReceipt) workerHash = ControlledExtensionShim.VerifyGeneric(adapted, manifest);
        else if (!ReadBounded(Path.Combine(adapted, "manifest.json"), ManifestLimit).AsSpan().SequenceEqual(manifest))
            throw new InvalidDataException("The adapted manifest changed.");
        IReadOnlySet<string> extra = record.UsesReceipt ? ControlledExtensionShim.GenericAdapterFiles(manifest) : new HashSet<string>();
        foreach (var (relative, member) in sourceEntries)
        {
            if (extra.Contains(relative)) throw new InvalidDataException("Publisher content collides with adapter file.");
            if (!adaptedEntries.TryGetValue(relative, out var installed) || installed.Directory != member.Directory)
                throw new InvalidDataException("Original extension resource disappeared.");
            if (relative != "manifest.json" && !member.Directory &&
                (installed.Length != member.Length || !FileDigest(member.Path).AsSpan().SequenceEqual(FileDigest(installed.Path))))
                throw new InvalidDataException("Original extension resource changed.");
        }
        foreach (var (relative, member) in adaptedEntries)
            if (!sourceEntries.ContainsKey(relative) && (member.Directory || !extra.Contains(relative)))
                throw new InvalidDataException("Unexpected managed extension resource.");
        if (extra.Any(name => !adaptedEntries.ContainsKey(name))) throw new InvalidDataException("Adapter resource disappeared.");
        if (TreeFingerprint(adapted, CancellationToken.None, facts.DnrRules) != record.AdaptedFingerprint)
            throw new InvalidDataException("Installed adapted extension changed.");
        var actual = DescribeManifest(adapted);
        if (actual.NativeId != record.NativeId || actual.Version != facts.Version) throw new InvalidDataException("Adapted identity changed.");
        return DescribeInstalled(new(record.NativeId, facts.Version, record.SourceFingerprint,
            record.AdaptedFingerprint, adapted, record.NativeId, actual.PopupPath)
        {
            WorkerHash = workerHash.Length == 0 ? record.AdaptedFingerprint : workerHash, UsesActionReceipt = record.UsesReceipt,
            Commands = ExtensionCommands.Read(facts.Bytes),
            AdapterPermissions = actual.Permissions.Except(facts.Permissions, StringComparer.Ordinal).ToArray()
        }, actual);
    }
}
