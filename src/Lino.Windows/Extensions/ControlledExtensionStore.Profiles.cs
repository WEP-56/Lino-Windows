using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Extensions;

public sealed partial class ControlledExtensionStore
{
    string BindingFileFor(string profilePath, string nativeId) => nativeId == NativeId ? BindingFile(profilePath) :
        Path.Combine(BindingsFolder, Path.GetFileNameWithoutExtension(BindingFile(profilePath)) + "." + nativeId + ".json");

    Dictionary<string, ProfileBinding> ReadProfileBindings(string profilePath)
    {
        var result = new Dictionary<string, ProfileBinding>(StringComparer.Ordinal);
        if (!Directory.Exists(BindingsFolder)) return result;
        RejectReparse(BindingsFolder);
        var hash = Path.GetFileNameWithoutExtension(BindingFile(profilePath));
        foreach (var file in Directory.EnumerateFiles(BindingsFolder, hash + "*.json"))
        {
            var binding = ReadBinding(file);
            if (binding.ProfilePath != profilePath ||
                !StringComparer.OrdinalIgnoreCase.Equals(file, BindingFileFor(profilePath, binding.NativeId)) ||
                !result.TryAdd(binding.NativeId, binding))
                throw new InvalidDataException("Invalid or duplicate extension profile ownership registration.");
        }
        return result;
    }

    /// <summary>Reconcile precisely the requested local packages before an ordinary profile navigates.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReconcileProfileAsync(CoreWebView2Profile profile,
        IReadOnlyCollection<string> enabledPackageIds, CancellationToken cancellationToken = default)
    {
        if (profile.IsInPrivateModeEnabled) throw new InvalidOperationException("Private profiles cannot host managed user extensions.");
        await ProfileGate.WaitAsync(cancellationToken);
        try
        {
            await PackageGate.WaitAsync(cancellationToken);
            try
            {
                var profilePath = ProfilePath(profile);
                var bindings = ReadProfileBindings(profilePath);
                var packages = new Dictionary<string, InstalledControlledExtension>(StringComparer.Ordinal);
                var desired = new HashSet<string>(StringComparer.Ordinal);
                foreach (var packageId in enabledPackageIds)
                {
                    var package = GetInstalledExtension(packageId) ?? throw new InvalidOperationException("An enabled extension package is missing.");
                    if (!desired.Add(package.ExpectedExtensionId) || !packages.TryAdd(package.ExpectedExtensionId, package))
                        throw new InvalidOperationException("Duplicate requested extension identity.");
                }
                foreach (var binding in bindings.Values)
                {
                    if (!packages.TryGetValue(binding.NativeId, out var package))
                    {
                        package = GetInstalledExtension(binding.NativeId == NativeId ? PackageId : binding.NativeId)
                            ?? throw new InvalidDataException("Bound extension package is missing.");
                        packages.Add(binding.NativeId, package);
                    }
                    if (binding.OriginalSha256 != package.Sha256 || binding.AdaptedSha256 != package.AdaptedSha256 ||
                        binding.NativeId != package.ExpectedExtensionId)
                        throw new InvalidDataException("The extension registration does not match the verified package.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                Dictionary<string, CoreWebView2BrowserExtension> ReadInventory(IReadOnlyList<CoreWebView2BrowserExtension> inventory)
                {
                    var found = new Dictionary<string, CoreWebView2BrowserExtension>(StringComparer.Ordinal);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in inventory)
                    {
                        if (!seen.Add(item.Id)) throw new InvalidOperationException("Duplicate native extension ID.");
                        if (item.IsEnabled && ((item.Id == "dgiklkfkllikcanfonkcabmbdfmgleag" && item.Name == "Microsoft Clipboard Extension")
                            || (item.Id == "mhjfbmdgcfjbbpaeojofohoefgiehjai" && item.Name == "Microsoft Edge PDF Viewer"))) continue;
                        if (!packages.ContainsKey(item.Id)) throw new InvalidOperationException("An unknown extension exists in this profile.");
                        if (!bindings.ContainsKey(item.Id)) throw new InvalidOperationException("An unbound extension with a managed ID exists in this profile.");
                        found.Add(item.Id, item);
                    }
                    return found;
                }
                var installed = ReadInventory(await profile.GetBrowserExtensionsAsync());
                foreach (var id in bindings.Keys.ToArray())
                {
                    if (desired.Contains(id)) continue;
                    if (installed.TryGetValue(id, out var current)) await current.RemoveAsync();
                    if ((await profile.GetBrowserExtensionsAsync()).Any(x => x.Id == id))
                        throw new InvalidOperationException("A disabled extension was not removed.");
                    File.Delete(BindingFileFor(profilePath, id));
                    bindings.Remove(id);
                }
                foreach (var id in desired)
                {
                    var package = packages[id];
                    installed.TryGetValue(id, out var current);
                    bool refresh = current != null && bindings[id].WorkerHash != package.WorkerHash;
                    if (current == null || refresh)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        current = await profile.AddBrowserExtensionAsync(package.AdaptedFolder);
                        try
                        {
                            if (current.Id != id) throw new InvalidDataException("WebView2 returned an unexpected extension ID.");
                            var verified = GetInstalledExtension(package.PackageId) ?? throw new InvalidDataException("Extension package disappeared after registration.");
                            if (verified.AdaptedSha256 != package.AdaptedSha256 || verified.WorkerHash != package.WorkerHash)
                                throw new InvalidDataException("Extension package changed during registration.");
                            MakeDirectory(root);
                            MakeDirectory(BindingsFolder);
                            var registration = new ProfileBinding(profilePath, id, package.Sha256, package.AdaptedSha256, package.WorkerHash);
                            WriteBinding(BindingFileFor(profilePath, id), registration);
                            bindings[id] = registration;
                        }
                        catch
                        {
                            if (!refresh) await current.RemoveAsync();
                            throw;
                        }
                    }
                    if (!current.IsEnabled) await current.EnableAsync(true);
                }
                var confirmed = ReadInventory(await profile.GetBrowserExtensionsAsync());
                if (!desired.SetEquals(confirmed.Keys) || confirmed.Values.Any(e => !e.IsEnabled))
                    throw new InvalidOperationException("WebView2 did not confirm requested extensions.");
                return desired.ToDictionary(id => packages[id].PackageId, id => id, StringComparer.Ordinal);
            }
            finally { PackageGate.Release(); }
        }
        catch (Exception e) when (IsMalformedInput(e))
        { throw new InvalidDataException("Invalid controlled extension or profile data.", e); }
        finally { ProfileGate.Release(); }
    }
}
