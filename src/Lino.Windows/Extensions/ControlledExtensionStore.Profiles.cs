using System.IO;
using Microsoft.Web.WebView2.Core;
using Lino.Windows.Privacy;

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
        IReadOnlyCollection<string> enabledPackageIds, CancellationToken cancellationToken = default) =>
        (await ReconcileProfileCoreAsync(profile,enabledPackageIds,false,cancellationToken)).Enabled;

    internal async Task<(IReadOnlyDictionary<string,string> Enabled,IReadOnlyDictionary<string,bool> Inventory)> ReconcileProtectedProfileAsync(
        CoreWebView2Profile profile,IReadOnlyCollection<string> enabledPackageIds,CancellationToken cancellationToken) =>
        await ReconcileProfileCoreAsync(profile,enabledPackageIds,true,cancellationToken);

    async Task<(IReadOnlyDictionary<string,string> Enabled,IReadOnlyDictionary<string,bool> Inventory)> ReconcileProfileCoreAsync(
        CoreWebView2Profile profile,IReadOnlyCollection<string> enabledPackageIds,bool protectWebRtc,CancellationToken cancellationToken)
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

                if(protectWebRtc && packages.Values.Any(p=>!WebRtcProfileExtension.IsCompatible(p)))
                    throw new InvalidOperationException("A requested or registered extension can change browser privacy policy. Disable and explicitly remove its copy before enabling WebRTC protection.");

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
                        if(item.Id==WebRtcProfileExtension.Id&&item.Name==WebRtcProfileExtension.Name&&(!protectWebRtc||item.IsEnabled))continue;
                        if (!packages.ContainsKey(item.Id)) throw new InvalidOperationException("An unknown extension exists in this profile.");
                        if (!bindings.ContainsKey(item.Id)) throw new InvalidOperationException("An unbound extension with a managed ID exists in this profile.");
                        found.Add(item.Id, item);
                    }
                    return found;
                }
                var initial=await profile.GetBrowserExtensionsAsync();
                var installed = ReadInventory(initial);
                if(!protectWebRtc && initial.FirstOrDefault(e=>e.Id==WebRtcProfileExtension.Id) is { } previousGuard)
                {
                    // The ordinary environment was explicitly opened without
                    // protection; remove only the known built-in registration.
                    await previousGuard.RemoveAsync();
                    if((await profile.GetBrowserExtensionsAsync()).Any(e=>e.Id==WebRtcProfileExtension.Id))
                        throw new InvalidOperationException("The disabled WebRTC guard could not be retired.");
                }
                foreach (var id in bindings.Keys)
                {
                    if (desired.Contains(id)) continue;
                    // Native disable preserves extension-local storage and login.
                    // Only the explicit cleanup API removes a bound registration.
                    if (installed.TryGetValue(id, out var current) && current.IsEnabled)
                        await current.EnableAsync(false);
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
                var finalInventory=await profile.GetBrowserExtensionsAsync();
                if(!protectWebRtc&&finalInventory.Any(e=>e.Id==WebRtcProfileExtension.Id))
                    throw new InvalidOperationException("WebRTC policy unexpectedly remained active in an ordinary profile.");
                var confirmed = ReadInventory(finalInventory);
                if (!desired.SetEquals(confirmed.Values.Where(e => e.IsEnabled).Select(e => e.Id)))
                    throw new InvalidOperationException("WebView2 did not confirm requested extensions.");
                return (desired.ToDictionary(id => packages[id].PackageId, id => id, StringComparer.Ordinal),
                    confirmed.ToDictionary(pair=>pair.Key,pair=>pair.Value.IsEnabled,StringComparer.Ordinal));
            }
            finally { PackageGate.Release(); }
        }
        catch (Exception e) when (IsMalformedInput(e))
        { throw new InvalidDataException("Invalid controlled extension or profile data.", e); }
        finally { ProfileGate.Release(); }
    }

    internal bool CanProtectWebRtc(string userDataFolder,IReadOnlyCollection<string> requestedPackageIds)
    {
        var rootPath=Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
        var prefix=rootPath+Path.DirectorySeparatorChar;
        var ids=new HashSet<string>(requestedPackageIds,StringComparer.Ordinal);
        if(Directory.Exists(BindingsFolder))
        {
            RejectReparse(BindingsFolder);
            foreach(var file in Directory.EnumerateFiles(BindingsFolder,"*.json"))
            {
                var binding=ReadBinding(file);
                if(binding.ProfilePath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                    StringComparer.OrdinalIgnoreCase.Equals(binding.ProfilePath,rootPath))
                    ids.Add(binding.NativeId==NativeId?PackageId:binding.NativeId);
            }
        }
        return ids.All(id=>GetInstalledExtension(id) is { } package&&WebRtcProfileExtension.IsCompatible(package));
    }

    static string NativeIdForPackage(string packageId)
    {
        if (packageId == PackageId) return NativeId;
        if (!IsNativeId(packageId) || packageId == NativeId || IsBuiltInId(packageId))
            throw new ArgumentException("Invalid extension package ID.");
        return packageId;
    }

    public bool HasPackageBinding(string userDataFolder, string packageId) => CheckedUntrustedInput(() =>
    {
        if (!Directory.Exists(BindingsFolder)) return false;
        RejectReparse(BindingsFolder);
        var id = NativeIdForPackage(packageId);
        var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
        var prefix = rootPath + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(BindingsFolder, "*.json").Select(ReadBinding)
            .Any(b => b.NativeId == id && (StringComparer.OrdinalIgnoreCase.Equals(b.ProfilePath,rootPath) ||
                b.ProfilePath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)));
    });

    public bool HasPackageBinding(string packageId) => CheckedUntrustedInput(() =>
    {
        if (!Directory.Exists(BindingsFolder)) return false;
        RejectReparse(BindingsFolder);
        var id = NativeIdForPackage(packageId);
        return Directory.EnumerateFiles(BindingsFolder, "*.json").Select(ReadBinding).Any(b => b.NativeId == id);
    });

    /// <summary>Explicitly delete a previously disabled extension's native registration and profile-local data.</summary>
    public async Task RemoveDisabledProfileExtensionAsync(CoreWebView2Profile profile,string packageId,
        CancellationToken cancellationToken = default,bool allowWebRtcGuard=false)
    {
        if(profile.IsInPrivateModeEnabled)throw new InvalidOperationException("Private profiles cannot host managed user extensions.");
        string target=NativeIdForPackage(packageId);
        await ProfileGate.WaitAsync(cancellationToken);
        try
        {
            await PackageGate.WaitAsync(cancellationToken);
            try
            {
                var path=ProfilePath(profile);
                var bindings=ReadProfileBindings(path);
                foreach(var binding in bindings.Values)
                {
                    var package=GetInstalledExtension(binding.NativeId==NativeId?PackageId:binding.NativeId)
                        ?? throw new InvalidDataException("Bound extension package is missing.");
                    if(binding.OriginalSha256!=package.Sha256||binding.AdaptedSha256!=package.AdaptedSha256||
                        binding.NativeId!=package.ExpectedExtensionId)
                        throw new InvalidDataException("Profile ownership does not match the verified package.");
                }
                var inventory=await profile.GetBrowserExtensionsAsync();
                var seen=new HashSet<string>(StringComparer.Ordinal);
                CoreWebView2BrowserExtension? current=null;
                foreach(var extension in inventory)
                {
                    if(!seen.Add(extension.Id))throw new InvalidOperationException("Duplicate native extension ID.");
                    if(extension.IsEnabled&&((extension.Id=="dgiklkfkllikcanfonkcabmbdfmgleag"&&extension.Name=="Microsoft Clipboard Extension")||
                        (extension.Id=="mhjfbmdgcfjbbpaeojofohoefgiehjai"&&extension.Name=="Microsoft Edge PDF Viewer")))continue;
                    if(allowWebRtcGuard&&extension.Id==WebRtcProfileExtension.Id&&extension.Name==WebRtcProfileExtension.Name&&extension.IsEnabled)continue;
                    if(!bindings.ContainsKey(extension.Id))throw new InvalidOperationException("Unknown or unbound extension in this profile.");
                    if(extension.Id==target)current=extension;
                }
                if(current?.IsEnabled==true)
                    throw new InvalidOperationException("Disable this extension before removing its profile data.");
                cancellationToken.ThrowIfCancellationRequested();
                if(current!=null)await current.RemoveAsync();
                if((await profile.GetBrowserExtensionsAsync()).Any(e=>e.Id==target))
                    throw new InvalidOperationException("Native extension removal was not confirmed.");
                if(bindings.ContainsKey(target))File.Delete(BindingFileFor(path,target));
            }
            finally { PackageGate.Release(); }
        }
        catch(Exception e) when (IsMalformedInput(e))
        { throw new InvalidDataException("Invalid extension profile ownership data.",e); }
        finally { ProfileGate.Release(); }
    }
}