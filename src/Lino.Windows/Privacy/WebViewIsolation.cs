using System;
using System.IO;
using Microsoft.Win32;

namespace Lino.Windows.Privacy;

internal static class WebViewIsolation
{
    // WebView2 itself consumes these overrides after our controller options have been supplied.
    // Reject conflicts, never edit the environment, a registry key or a corporate browser policy.
    public static void RequireCompatibleConfiguration(bool fixedProxy)
    {
        var executable = Path.GetFileName(Environment.ProcessPath) ?? "LinoBrowser.exe";
        const string userData = "UserDataFolder", arguments = "AdditionalBrowserArguments";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            bool Has(string property)
            {
                using var key = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\" + property);
                return key?.GetValue(executable) != null || key?.GetValue("*") != null;
            }
            if (Has(userData)) throw new InvalidOperationException("A WebView2 policy overrides Space storage. Lino cannot start an isolated tab.");
            if (fixedProxy && (Has(arguments)||Has("BrowserExecutableFolder")||Has("ReleaseChannelPreference"))) throw new InvalidOperationException("A WebView2 policy overrides browser options. Lino will not open this Space with an unverified proxy route.");
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")))
            throw new InvalidOperationException("WEBVIEW2_USER_DATA_FOLDER overrides Space storage. Lino cannot start an isolated tab.");
        if (fixedProxy && new[]{"ADDITIONAL_BROWSER_ARGUMENTS","BROWSER_EXECUTABLE_FOLDER","RELEASE_CHANNEL_PREFERENCE"}
            .Any(name=>!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_"+name))))
            throw new InvalidOperationException("A WebView2 runtime environment override conflicts with fixed-route browser options. Lino will not open this Space with an unverified proxy route.");
    }
}
