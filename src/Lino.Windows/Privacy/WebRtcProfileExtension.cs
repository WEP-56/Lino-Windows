using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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
/// the OS policy. The only content-script origin is an owned virtual marker.
/// </summary>
internal static class WebRtcProfileExtension
{
    // The public manifest key pins identity across unpacked paths. No private
    // key, executable download, general extension manager, or update source.
    const string Id="clkfkoajmdlphmkleladnmmibefpalih";
    const string Host="lino-webrtc-policy.invalid";
    const string Marker="https://"+Host+"/index.html";
    const string Name="Lino built-in WebRTC privacy policy";
    const string Manifest="""
        {
          "manifest_version":3,
          "name":"Lino built-in WebRTC privacy policy",
          "version":"1.0.0",
          "key":"MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA0rKAWIMITNkjl4uS5f1MPM8HPLPKw1Yomc4NDOCecPdK2l+m48BSEabOJTTzj0zaluHUo1+JqyU8C2Wfo/GtegG5lb1dDXdZy2BWuxPgHMg3Hd5ee5gWwYwGYw7m/9aSVtaWTuKiXY2vqyYu0FNWmtpmWrtRDGV98xf+F8oWhkAyrHyMfvdhZzucOs0jB5xOQQbHF7XmGgiPFVnB9cgEVBgduNI9nGifGHUVUXQseDesiDePpjnghoKT242Ke3d7rYYnMH/2Mxy3n7WR1iXmzr56nf12i5DDOtmRCaDCdC1GRSUxez4g0vUHf0D2qx2vVo1PiSqVSmVyVqSlZA8FXQIDAQAB",
          "permissions":["privacy"],
          "host_permissions":["https://lino-webrtc-policy.invalid/*"],
          "background":{"service_worker":"worker.js"},
          "content_scripts":[{"matches":["https://lino-webrtc-policy.invalid/*"],"js":["signal.js"],"run_at":"document_start"}]
        }
        """;
    const string Worker="""
        chrome.runtime.onMessage.addListener((request,sender,reply)=>{
          if(request!=="apply" || sender.id!==chrome.runtime.id ||
             sender.url!=="https://lino-webrtc-policy.invalid/index.html") return;
          (async()=>{
            const policy=chrome.privacy?.network?.webRTCIPHandlingPolicy;
            if(!policy) return false;
            const before=await policy.get({});
            if(!["controllable_by_this_extension","controlled_by_this_extension"].includes(before.levelOfControl)) return false;
            if(before.value!=="disable_non_proxied_udp"||before.levelOfControl!=="controlled_by_this_extension")
              await policy.set({value:"disable_non_proxied_udp",scope:"regular"});
            const after=await policy.get({});
            return after.value==="disable_non_proxied_udp"&&after.levelOfControl==="controlled_by_this_extension";
          })().then(ok=>reply(ok===true)).catch(()=>reply(false));
          return true;
        });
        """;
    const string Signal="""
        (async()=>{
          let value="unsupported";
          try { if(await chrome.runtime.sendMessage("apply")===true) value="applied"; } catch {}
          while(!document.documentElement) await new Promise(resolve=>setTimeout(resolve,10));
          document.documentElement.setAttribute("data-lino-webrtc-policy",value);
        })();
        """;
    const string Page="""<!doctype html><meta http-equiv="Content-Security-Policy" content="default-src 'none'"><title>Local browser privacy policy</title>""";

    // A single installation gate also serializes two windows sharing a profile.
    // Reuse exact environment proof, but still verify the exact extension
    // inventory and immutable source before every newly opened user page.
    static readonly SemaphoreSlim InstallGate=new(1,1);
    static readonly ConditionalWeakTable<CoreWebView2Environment,HashSet<(string Profile,uint BrowserPid)>> Verified=new();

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
        Action<Task> trackNative,CancellationToken token)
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
            var (extension,marker)=EnsureFiles(profileRoot);
            var profile=core.Profile;
            var env=core.Environment;
            stage="native extension enumeration request";
            var enumerate=profile.GetBrowserExtensionsAsync();
            trackNative(enumerate);
            var found=await enumerate.WaitAsync(active);
            stage="native extension inventory admission";
            var existing=FindVerifiedExtension(found);
            if(existing==null)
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
            else if(!existing.IsEnabled)
            {
                // Do not silently override a disabled or modified extension.
                stage="known extension disabled";
                throw new InvalidOperationException("The built-in WebRTC policy extension is disabled.");
            }
            stage="profile proof cache";
            var proven=Verified.GetOrCreateValue(env);
            var proof=(profile.ProfileName,core.BrowserProcessId);
            if(proven.Contains(proof)&&existing!=null) return;
            // Re-read the exact approved inventory after installation or
            // reopening. A returned install object alone cannot prove the set.
            stage="native extension inventory recheck";
            var recheck=profile.GetBrowserExtensionsAsync();
            trackNative(recheck);
            var current=await recheck.WaitAsync(active);
            if(FindVerifiedExtension(current) is not {IsEnabled:true})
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
                stage="marker local mapping";
                probe.SetVirtualHostNameToFolderMapping(Host,marker,CoreWebView2HostResourceAccessKind.Deny);
                probe.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                probe.WebResourceRequested+=(_,args)=>{
                    if(args.Request.Uri!=Marker)
                        args.Response=env.CreateWebResourceResponse(new MemoryStream(),403,"Forbidden","");
                };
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
                proven.Add(proof);
            }
            finally
            {
                host.Children.Remove(control);
                control.Dispose();
            }
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or NotImplementedException or JsonException ||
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
    static CoreWebView2BrowserExtension? FindVerifiedExtension(IReadOnlyList<CoreWebView2BrowserExtension> inventory)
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
            throw new InvalidOperationException("An unverified extension exists in the selected profile.");
        }
        if(!seen.Contains("dgiklkfkllikcanfonkcabmbdfmgleag")||!seen.Contains("mhjfbmdgcfjbbpaeojofohoefgiehjai"))
            throw new InvalidOperationException("The supported runtime's exact built-in components were not confirmed.");
        return lino;
    }

    static (string Extension,string Marker) EnsureFiles(string profileRoot)
    {
        var root=Path.Combine(profileRoot,"LinoWebRtcPolicy-v1");
        var extension=Path.Combine(root,"Extension");
        var marker=Path.Combine(root,"Marker");
        MakeFolder(root);MakeFolder(extension);MakeFolder(marker);
        VerifyFile(extension,"manifest.json",Manifest);
        VerifyFile(extension,"worker.js",Worker);
        VerifyFile(extension,"signal.js",Signal);
        VerifyFile(marker,"index.html",Page);
        // No unreviewed files in the loadable extension or marker directories.
        if(Directory.EnumerateFileSystemEntries(extension).Count()!=3 ||
            Directory.EnumerateFileSystemEntries(marker).Count()!=1)
            throw new InvalidOperationException("Unexpected local WebRTC policy file.");
        return(extension,marker);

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
