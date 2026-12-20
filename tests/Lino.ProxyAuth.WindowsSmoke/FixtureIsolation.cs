using Microsoft.Win32;

namespace Lino.ProxyAuth.WindowsSmoke;

internal static class FixtureIsolation
{
    private const string BiosKey=@"HARDWARE\DESCRIPTION\System\BIOS";
    private const string PolicyRoot=@"Software\Policies\Microsoft\Edge\WebView2";
    private static readonly string[] PolicyNames=["BrowserExecutableFolder","UserDataFolder","AdditionalBrowserArguments"];
    private static readonly string[] Variables=["WEBVIEW2_BROWSER_EXECUTABLE_FOLDER","WEBVIEW2_USER_DATA_FOLDER",
        "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER","WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER"];

    internal static bool RequireDisposableVm(string[] args)
    {
        bool manual = args is ["--disposable-vm", "--manual-native-prompt"];
        if ((!manual && args is not ["--disposable-vm"]) || !Environment.UserInteractive)
            throw new InvalidOperationException("Use an interactive disposable Windows VM and explicitly pass --disposable-vm.");
        using var bios=Registry.LocalMachine.OpenSubKey(BiosKey,writable:false);
        if (!RecognizedVirtualHardware(bios?.GetValue("SystemManufacturer") as string,bios?.GetValue("SystemProductName") as string))
            throw new InvalidOperationException("Unrecognized virtual hardware. Do not run this fixture on normal Windows installations.");
        RequireCleanOverrides();
        return manual;
    }

    // This recognizes supported VM presentations; the caller still attests it
    // is really disposable. HypervisorPresent alone would also match real PCs
    // running virtualization-based security.
    internal static bool RecognizedVirtualHardware(string? maker,string? product)
    {
        maker=maker?.Trim();
        product=product?.Trim();
        if (maker?.Equals("Microsoft Corporation",StringComparison.OrdinalIgnoreCase)==true)
            return product?.Equals("Virtual Machine",StringComparison.OrdinalIgnoreCase)==true;
        if (maker?.StartsWith("VMware",StringComparison.OrdinalIgnoreCase)==true)
            return product?.StartsWith("VMware Virtual Platform",StringComparison.OrdinalIgnoreCase)==true;
        return product is not null && (product.Equals("VirtualBox",StringComparison.OrdinalIgnoreCase) ||
            product.Equals("KVM",StringComparison.OrdinalIgnoreCase) || product.StartsWith("QEMU",StringComparison.OrdinalIgnoreCase) ||
            product.StartsWith("Parallels Virtual Platform",StringComparison.OrdinalIgnoreCase));
    }

    internal static IEnumerable<(RegistryHive Hive,RegistryView View,string Key)> PolicyLocations(bool is64Bit)
    {
        foreach (var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
        foreach (var view in is64Bit ? new[]{RegistryView.Registry64,RegistryView.Registry32} : new[]{RegistryView.Registry32})
        foreach (string name in PolicyNames) yield return (hive,view,$@"{PolicyRoot}\{name}");
    }

    internal static void RequireCleanOverrides()
    {
        if (Variables.Any(key=>!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))))
            throw new InvalidOperationException("The disposable VM has a WebView2 environment override. No profile was opened.");
        // The loader consults AUMID, executable-name, and wildcard values.
        // Reject populated keys entirely instead of guessing which AUMID or
        // fallback view the installed loader will use. Read only, before CreateAsync.
        foreach (var (hive,view,key) in PolicyLocations(Environment.Is64BitOperatingSystem)) {
            using var root=RegistryKey.OpenBaseKey(hive,view);
            using var setting=root.OpenSubKey(key,writable:false);
            if (setting is { ValueCount: >0 })
                throw new InvalidOperationException("The disposable VM has WebView2 browser, profile or argument policy. No profile was opened.");
        }
    }
}
