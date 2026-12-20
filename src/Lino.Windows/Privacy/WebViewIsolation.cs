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
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            bool Has(string property)
            {
                using var key = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\" + property);
                return key?.GetValue(executable) is string { Length: >0 } || key?.GetValue("*") is string { Length: >0 };
            }
            if (Has(userData)) throw new InvalidOperationException("A WebView2 policy overrides Space storage. Lino cannot start an isolated tab.");
            if (fixedProxy && Has(arguments)) throw new InvalidOperationException("A WebView2 policy overrides browser options. Lino will not open this Space with an unverified proxy route.");
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")))
            throw new InvalidOperationException("WEBVIEW2_USER_DATA_FOLDER overrides Space storage. Lino cannot start an isolated tab.");
        if (fixedProxy && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")))
            throw new InvalidOperationException("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS overrides browser options. Lino will not open this Space with an unverified proxy route.");
    }
}
