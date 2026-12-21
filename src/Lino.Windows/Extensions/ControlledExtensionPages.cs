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

    internal static bool IsTabTarget(string? url,InstalledControlledExtension package) =>
        IsOptions(url,package) || Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0;
}