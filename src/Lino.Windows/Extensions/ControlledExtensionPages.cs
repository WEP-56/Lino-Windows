using System.IO;
using Lino.Windows.Engine;

namespace Lino.Windows.Extensions;

internal static class ControlledExtensionPages
{
    internal const string Options = "chrome-extension://" + ControlledExtensionStore.NativeId + "/options.html";

    internal static string Address(string nativeId,string path) =>
        "chrome-extension://" + nativeId + "/" + string.Join("/",path.Split('/').Select(Uri.EscapeDataString));

    // Legacy publisher-specific subpages, retained for the existing pinned package.
    internal static bool IsOptions(string? url)
    {
        if (url is null || !url.StartsWith("chrome-extension://" + ControlledExtensionStore.NativeId + "/", StringComparison.Ordinal) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.AbsolutePath is "/options.html" or "/options-modern.html" or "/options-legacy.html" or "/options-v2.html";
    }

    internal static bool IsOptions(string? url,InstalledControlledExtension package)
    {
        if(package.PackageId==ControlledExtensionStore.PackageId) return IsOptions(url);
        if(package.OptionsPath is not { Length: > 0 } path || url is null ||
            !Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="chrome-extension" ||
            uri.Host!=package.ExpectedExtensionId || uri.UserInfo.Length!=0 || !uri.IsDefaultPort)return false;
        // Permit query/hash routes only on the declared native document.
        var address=Address(package.ExpectedExtensionId,path);
        var boundary=url.IndexOfAny(['?','#']);
        return StringComparer.Ordinal.Equals(boundary<0?url:url[..boundary],address);
    }

    // Only a verified extension view's native, user-initiated new-window
    // request may use this manifest-undeclared document route. This validator
    // itself never authorizes ordinary webpage/address-bar navigation.
    internal static string? OwnedDocumentAddress(string? url,InstalledControlledExtension package)
    {
        if(package.PackageId==ControlledExtensionStore.PackageId||url==null||url.Length>4096||
            !Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="chrome-extension"||
            uri.Host!=package.ExpectedExtensionId||uri.UserInfo.Length!=0||!uri.IsDefaultPort)return null;
        try
        {
            var prefix="chrome-extension://"+package.ExpectedExtensionId+"/";
            if(!url.StartsWith(prefix,StringComparison.Ordinal))return null;
            var boundary=url.IndexOfAny(['?','#']);
            var address=boundary<0?url:url[..boundary];
            if(address.Length<=prefix.Length)return null;
            var path=Uri.UnescapeDataString(address[prefix.Length..]);
            var segments=path.Split('/');
            if(path.Contains('\\')||path.Contains('%')||path.Contains(':')||
                segments.Any(s=>s.Length==0||s is "." or ".."||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0)||
                path.Equals(ControlledExtensionShim.ActionBridgePath,StringComparison.OrdinalIgnoreCase)||
                !path.EndsWith(".html",StringComparison.OrdinalIgnoreCase)&&!path.EndsWith(".htm",StringComparison.OrdinalIgnoreCase)||
                Address(package.ExpectedExtensionId,path)!=address)return null;
            string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(package.AdaptedFolder));
            string file=root;
            if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return null;
            foreach(var segment in segments)
            {
                file=Path.Combine(file,segment);
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return null;
            }
            if(!Path.GetFullPath(file).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                !File.Exists(file))return null;
            return address;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    internal static bool IsTabTarget(string? url,InstalledControlledExtension package) =>
        IsOptions(url,package) || Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0;
}