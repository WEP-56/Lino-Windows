using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Privacy;

/// <summary>Native permission guard. Does not rewrite page scripts, CSS, or system fonts.</summary>
internal static class LocalFontPermissionGuard
{
    internal static async Task InstallAsync(CoreWebView2 core)
    {
        // Wire before any untrusted navigation, including child-frame permission requests.
        core.PermissionRequested += DenyLocalFontRequest;
        var profile=core.Profile;
        // A previously saved Allow may bypass a request event. The explicit opt-in
        // resets only those grants to Default, leaving all other choices untouched.
        var rows=await profile.GetNonDefaultPermissionSettingsAsync();
        foreach (var row in rows)
            if (row.PermissionKind==CoreWebView2PermissionKind.LocalFonts &&
                row.PermissionState==CoreWebView2PermissionState.Allow)
                await profile.SetPermissionStateAsync(row.PermissionKind,row.PermissionOrigin,CoreWebView2PermissionState.Default);
        if ((await profile.GetNonDefaultPermissionSettingsAsync()).Any(row=>
            row.PermissionKind==CoreWebView2PermissionKind.LocalFonts && row.PermissionState==CoreWebView2PermissionState.Allow))
            throw new InvalidOperationException("A saved Local Font Access permission remains allowed.");
    }

    static void DenyLocalFontRequest(object? sender,CoreWebView2PermissionRequestedEventArgs args)
    {
        if (args.PermissionKind!=CoreWebView2PermissionKind.LocalFonts) return;
        args.State=CoreWebView2PermissionState.Deny;
        // Do not write new Deny grants. Disabling the guard returns to the
        // browser's ordinary request behavior (old Allow grants are not restored).
        args.SavesInProfile=false;
    }
}
