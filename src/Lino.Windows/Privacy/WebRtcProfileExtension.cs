using System.IO;
using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Lino.Windows.Extensions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

[assembly: InternalsVisibleTo("Lino.WebRtcPrivacy.WindowsSmoke")]

namespace Lino.Windows.Privacy;

/// <summary>
/// Fixed, local extension that requests only the browser's native WebRTC
/// privacy setting. It does not read content, install user extensions, or set
/// the OS policy. Readback runs only inside its own fixed extension origin.
/// </summary>
internal static class WebRtcProfileExtension
{
    // The public manifest key pins identity across unpacked paths. No private
    // key, executable download, general extension manager, or update source.
    internal const string Id="clkfkoajmdlphmkleladnmmibefpalih";
    internal const string Name="Lino built-in WebRTC privacy policy";
    const string Marker="chrome-extension://"+Id+"/probe.html";
    const string Manifest="""
        {
          "manifest_version":3,
          "name":"Lino built-in WebRTC privacy policy",
          "version":"1.1.0",
          "key":"MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA0rKAWIMITNkjl4uS5f1MPM8HPLPKw1Yomc4NDOCecPdK2l+m48BSEabOJTTzj0zaluHUo1+JqyU8C2Wfo/GtegG5lb1dDXdZy2BWuxPgHMg3Hd5ee5gWwYwGYw7m/9aSVtaWTuKiXY2vqyYu0FNWmtpmWrtRDGV98xf+F8oWhkAyrHyMfvdhZzucOs0jB5xOQQbHF7XmGgiPFVnB9cgEVBgduNI9nGifGHUVUXQseDesiDePpjnghoKT242Ke3d7rYYnMH/2Mxy3n7WR1iXmzr56nf12i5DDOtmRCaDCdC1GRSUxez4g0vUHf0D2qx2vVo1PiSqVSmVyVqSlZA8FXQIDAQAB",
          "permissions":["privacy"]
        }
        """;
    // An HTTPS marker cannot be trusted when a user extension has <all_urls>.
    // This script executes on the built-in extension's own privileged origin,
    // which unrelated web content scripts cannot access. It has no messaging API.
    const string ProbeScript="""
        (async()=>{
          let value="unsupported";
          try {
            const policy=chrome.privacy?.network?.webRTCIPHandlingPolicy;
            if(policy) {
              const before=await policy.get({});
              if(["controllable_by_this_extension","controlled_by_this_extension"].includes(before.levelOfControl)) {
                if(before.value!=="disable_non_proxied_udp"||before.levelOfControl!=="controlled_by_this_extension")
                  await policy.set({value:"disable_non_proxied_udp",scope:"regular"});
                const after=await policy.get({});
                if(after.value==="disable_non_proxied_udp"&&after.levelOfControl==="controlled_by_this_extension")
                  value="applied";
              }
            }
          } catch {}
          let prediction="unavailable";
          try {
            const setting=chrome.privacy?.network?.networkPredictionEnabled;
            if(setting){
              const prior=await setting.get({});
              if(["controllable_by_this_extension","controlled_by_this_extension"].includes(prior.levelOfControl)){
                await setting.set({value:false,scope:"regular"});
                const after=await setting.get({});
                if(after.value===false&&after.levelOfControl==="controlled_by_this_extension")
                  prediction="disabled";
              }
            }
          } catch {}
          document.documentElement.setAttribute("data-lino-network-prediction",prediction);
          document.documentElement.setAttribute("data-lino-webrtc-policy",value);
        })();
        """;
    const string Page="""<!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none';script-src 'self'"><title>Browser privacy policy</title><script src="probe.js"></script>""";

    // Only extensions which cannot manipulate browser privacy/proxy policy or
    // attach a debugger/native process are permitted. This is not a claim that
    // arbitrary user-authorized extension code cannot transmit data itself.
    static readonly HashSet<string> IncompatiblePermissions=new(
        ["privacy","proxy","debugger","nativeMessaging","management","experimental","webview"],StringComparer.OrdinalIgnoreCase);
    internal static bool IsCompatible(InstalledControlledExtension package) =>
        !package.Permissions.Concat(package.AdapterPermissions).Any(permission=>
            IncompatiblePermissions.Contains(permission.StartsWith("optional: ",StringComparison.OrdinalIgnoreCase)?permission[10..]:permission));

    // A single installation gate also serializes two windows sharing a profile.
    // Reuse exact environment proof, but still verify the exact extension
    // inventory and immutable source before every newly opened user page.
    static readonly SemaphoreSlim InstallGate=new(1,1);
    // Multiple windows may hold different COM Environment wrappers for one
    // live browser process. Process creation time prevents PID reuse from
    // treating a fresh startup as the already installed guard revision.
    static readonly HashSet<(string Path,uint BrowserPid,long Started)> Verified=new();

    internal static void RequireCompatibleConfiguration(bool userExtensions=false)
    {
        foreach(string name in new[]{"USER_DATA_FOLDER","ADDITIONAL_BROWSER_ARGUMENTS","BROWSER_EXECUTABLE_FOLDER","RELEASE_CHANNEL_PREFERENCE"})
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_"+name)))
                throw new InvalidOperationException(userExtensions?"A WebView2 runtime override conflicts with controlled extension isolation.":"A WebView2 runtime override conflicts with the selected WebRTC restriction.");
        string app=Path.GetFileName(Environment.ProcessPath)??"LinoBrowser.exe";
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            foreach(string name in new[]{"UserDataFolder","AdditionalBrowserArguments","BrowserExecutableFolder","ReleaseChannelPreference"})
            {
                using var key=registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\"+name);
                if(key?.GetValue(app)!=null||key?.GetValue("*")!=null)
                    throw new InvalidOperationException(userExtensions?"A WebView2 policy override conflicts with controlled extension isolation.":"A WebView2 policy override conflicts with the selected WebRTC restriction.");
            }
        }
    }

    internal static async Task VerifyAsync(CoreWebView2 core,Grid host,string profileRoot,
        Action<Task> trackNative,CancellationToken token,
        IReadOnlyDictionary<string,bool>? approvedInventory=null)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(24));
        var active=deadline.Token;
        bool locked=false;
        string stage="admission";
        try
        {
            await InstallGate.WaitAsync(active);locked=true;
            if(core.Profile.IsInPrivateModeEnabled) throw new InvalidOperationException("The WebRTC policy requires an ordinary Space.");
            stage="fixed source";
            var extension=EnsureFiles(profileRoot);
            var profile=core.Profile;
            var env=core.Environment;
            stage="native extension enumeration request";
            var enumerate=profile.GetBrowserExtensionsAsync();
            trackNative(enumerate);
            var found=await enumerate.WaitAsync(active);
            stage="native extension inventory admission";
            var existing=FindVerifiedExtension(found,approvedInventory);
            using var browser=Process.GetProcessById(checked((int)core.BrowserProcessId));
            var proof=(Path.GetFullPath(profile.ProfilePath).ToUpperInvariant(),core.BrowserProcessId,browser.StartTime.ToUniversalTime().Ticks);
            if(existing is {IsEnabled:false})throw new InvalidOperationException("The built-in WebRTC policy extension is disabled.");
            if(!Verified.Contains(proof)||existing==null)
            {
                stage="extension install";
                var install=profile.AddBrowserExtensionAsync(extension);
                trackNative(install);
                var installed=await install.WaitAsync(active);
                stage=installed.Id!=Id?"extension identity mismatch":
                    installed.Name!=Name?"extension name mismatch":"extension enabled check";
                if(installed.Id!=Id||installed.Name!=Name||!installed.IsEnabled)
                    throw new InvalidOperationException("The built-in WebRTC policy extension was not verified.");
            }
            // Re-read the exact approved inventory after installation or
            // reopening. A returned install object alone cannot prove the set.
            stage="native extension inventory recheck";
            var recheck=profile.GetBrowserExtensionsAsync();
            trackNative(recheck);
            var current=await recheck.WaitAsync(active);
            if(FindVerifiedExtension(current,approvedInventory) is not {IsEnabled:true})
            {
                stage="extension inventory recheck mismatch";
                throw new InvalidOperationException("The profile's enabled Lino extension could not be confirmed.");
            }
            var control=new WebView2
            {
                Width=1,Height=1,Visibility=Visibility.Hidden,
                Focusable=false,IsHitTestVisible=false
            };
            try
            {
                // Never navigate the user's current tab to the marker, so it
                // cannot appear in that tab's back/forward list.
                stage="marker visual";
                host.Children.Add(control);
                await Lino.Windows.Engine.TabSurface.WaitUntilLoadedAsync(control,active);
                stage="marker controller options";
                var options=env.CreateCoreWebView2ControllerOptions();
                options.ProfileName=profile.ProfileName;
                options.IsInPrivateModeEnabled=false;
                stage="marker attach";
                var ensure=control.EnsureCoreWebView2Async(env,options);
                trackNative(ensure);
                await ensure.WaitAsync(active);
                var probe=control.CoreWebView2;
                stage=probe is null?"marker controller unavailable":
                    probe.BrowserProcessId!=core.BrowserProcessId?"marker browser process mismatch":
                    probe.Profile.IsInPrivateModeEnabled?"marker private mode mismatch":
                    probe.Profile.ProfileName!=profile.ProfileName?"marker profile mismatch":"marker UDF check";
                if(probe is null||probe.BrowserProcessId!=core.BrowserProcessId||
                    probe.Profile.IsInPrivateModeEnabled||probe.Profile.ProfileName!=profile.ProfileName||
                    !string.Equals(probe.Environment.UserDataFolder,env.UserDataFolder,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The local marker did not attach to the exact Space profile.");
                stage="marker permissions";
                probe.Settings.AreHostObjectsAllowed=false;
                probe.Settings.IsWebMessageEnabled=false;
                probe.Settings.AreDevToolsEnabled=false;
                probe.NavigationStarting+=(_,args)=>{if(args.Uri!=Marker)args.Cancel=true;};
                probe.NewWindowRequested+=(_,args)=>args.Handled=true;
                // The native extension origin is not web-accessible and has
                // no host permissions, content injection or externally-connectable API.
                stage="marker navigation";
                probe.Navigate(Marker);
                stage="native policy readback";
                while(true)
                {
                    await Task.Delay(80,active);
                    if(probe.Source!=Marker)continue;
                    string? value=JsonSerializer.Deserialize<string>(await probe.ExecuteScriptAsync(
                        "document.documentElement?.getAttribute('data-lino-webrtc-policy') ?? null").WaitAsync(active));
                    if(value=="unsupported")
                    {
                        stage="native policy not controllable";
                        throw new InvalidOperationException("WebView2 did not confirm the native WebRTC privacy setting.");
                    }
                    if(value=="applied")break;
                }
                if(Verified.Count>1024) // bounded; remove only dead process identities
                    Verified.RemoveWhere(entry=>!ProcessStillMatches(entry.BrowserPid,entry.Started));
                Verified.Add(proof);
            }
            finally
            {
                host.Children.Remove(control);
                control.Dispose();
            }
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or NotImplementedException or JsonException or System.ComponentModel.Win32Exception ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            // Fixed stage names and native error type/code only; no URL, local
            // profile path, extension metadata or inner exception text.
            throw new InvalidOperationException($"Cannot confirm the selected WebRTC restriction. No page was opened. Disable this restriction in Space settings and restart to recover. ({stage}; {error.GetType().Name} 0x{error.HResult:X8})",error);
        }
        finally { if(locked) InstallGate.Release(); }
    }

    // WebView2 includes these two runtime-owned components in a virgin
    // ordinary profile. Independent WebView2 inventory (2023):
    // https://github.com/MicrosoftEdge/WebView2Feedback/issues/3748
    // Edge component-loader runtime log (2021):
    // https://techcommunity.microsoft.com/discussions/edgeinsiderdiscussions/edge-dev-95-0-997-1-consistently-fails-to-launch-since-systemd-upgrade/2727796
    // Chromium PDF identity: extensions/common/constants.h (kPdfExtensionId).
    // Require these exact two enabled components on the supported runtime; a new
    // runtime component, name change, duplicate, or disabled item fails closed.
    // Do not infer trust from a profile's extension count or mutable inventory.
    static bool ProcessStillMatches(uint pid,long started)
    {
        try{using var process=Process.GetProcessById(checked((int)pid));return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==started;}
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return false;}
    }

    static CoreWebView2BrowserExtension? FindVerifiedExtension(IReadOnlyList<CoreWebView2BrowserExtension> inventory,
        IReadOnlyDictionary<string,bool>? approvedInventory)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        CoreWebView2BrowserExtension? lino=null;
        for(int i=0;i<inventory.Count;i++)
        {
            var item=inventory[i];
            if(!seen.Add(item.Id)) throw new InvalidOperationException("Duplicate extension identity.");
            if(item.Id==Id&&item.Name==Name){lino=item;continue;}
            if(item.IsEnabled && ((item.Id=="dgiklkfkllikcanfonkcabmbdfmgleag"&&item.Name=="Microsoft Clipboard Extension")||
                (item.Id=="mhjfbmdgcfjbbpaeojofohoefgiehjai"&&item.Name=="Microsoft Edge PDF Viewer"))) continue;
            if(approvedInventory?.TryGetValue(item.Id,out var enabled)==true&&enabled==item.IsEnabled) continue;
            throw new InvalidOperationException("An unverified extension exists in the selected profile.");
        }
        if(!seen.Contains("dgiklkfkllikcanfonkcabmbdfmgleag")||!seen.Contains("mhjfbmdgcfjbbpaeojofohoefgiehjai"))
            throw new InvalidOperationException("The supported runtime's exact built-in components were not confirmed.");
        if(approvedInventory!=null&&approvedInventory.Keys.Any(id=>!seen.Contains(id)))
            throw new InvalidOperationException("An approved extension registration changed during policy verification.");
        return lino;
    }

    static string EnsureFiles(string profileRoot)
    {
        // Keep the old immutable directory intact. AddBrowserExtensionAsync
        // registers v2 with the same identity/version upgrade, preserving native data.
        var root=Path.Combine(profileRoot,"LinoWebRtcPolicy-v2");
        var extension=Path.Combine(root,"Extension");
        MakeFolder(root);MakeFolder(extension);
        VerifyFile(extension,"manifest.json",Manifest);
        VerifyFile(extension,"probe.js",ProbeScript);
        VerifyFile(extension,"probe.html",Page);
        if(Directory.EnumerateFileSystemEntries(extension).Count()!=3)
            throw new InvalidOperationException("Unexpected local WebRTC policy file.");
        return extension;

        static void MakeFolder(string path)
        {
            Directory.CreateDirectory(path);
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Internal WebRTC policy folder is a reparse point.");
        }
        static void VerifyFile(string root,string name,string expected)
        {
            string path=Path.Combine(root,name);
            byte[] bytes=Encoding.UTF8.GetBytes(expected);
            if(!File.Exists(path))
            {
                using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                stream.Write(bytes);
            }
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||
                new FileInfo(path).Length!=bytes.Length||
                !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new InvalidOperationException("The built-in WebRTC policy source did not match its fixed version.");
        }
    }
}
