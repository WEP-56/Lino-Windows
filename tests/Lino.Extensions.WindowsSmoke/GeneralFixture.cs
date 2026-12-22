using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    // Real native tests for a publisher ZIP that was unknown to the first-round
    // product. Files are copied into disposable test storage; no user profile.
    static async Task GeneralFixture(Grid panel, Window owner, string root, string immersiveZip,
        string darkZip, Origin origin, CancellationToken token)
    {
        var store = new ControlledExtensionStore(Path.Combine(root, "generic-store"));
        var immersive = await store.InstallImmersiveTranslateAsync(immersiveZip, token);
        // Reject traversal before accepting or unpacking a locally selected archive.
        string malformed=Path.Combine(root,"malformed.zip");
        using(var archive=System.IO.Compression.ZipFile.Open(malformed,System.IO.Compression.ZipArchiveMode.Create))
        {
            using(var writer=new StreamWriter(archive.CreateEntry("manifest.json").Open()))
                writer.Write("{\"manifest_version\":3,\"name\":\"Traversal\",\"version\":\"1.0\"}");
            using(var writer=new StreamWriter(archive.CreateEntry("../escaped.txt").Open())) writer.Write("escape");
        }
        try
        {
            _=await store.PreviewInstallAsync(malformed,token);
            throw new InvalidOperationException("ZIP path traversal accepted");
        }
        catch(InvalidDataException){ Pass("generic ZIP path traversal rejected before installation"); }
        Require(!File.Exists(Path.Combine(root,"escaped.txt")),"Traversal wrote outside managed package");
        var preview = await store.PreviewInstallAsync(darkZip, token);
        Require(preview.Name == "Dark Reader" && preview.Version == "4.9.137" &&
            preview.Permissions.Contains("scripting") && preview.HostPermissions.Contains("*://*/*") &&
            preview.AdapterPermissions.Contains("contextMenus"),
            "Manifest preview omitted genuine Dark Reader fields");
        var dark = await store.InstallAsync(darkZip, preview.SourceFingerprint, token);
        Require(dark.Name == "Dark Reader" && dark.Version == "4.9.137" &&
            dark.PopupPath == "ui/popup/index.html" && dark.OptionsPath == "ui/popup/index.html" &&
            dark.IconPath is { Length: > 0 } && dark.ExpectedExtensionId != immersive.ExpectedExtensionId,
            "Installed metadata not derived from actual manifest");
        var repeat = await store.InstallAsync(darkZip, preview.SourceFingerprint, token);
        Require(repeat.PackageId == dark.PackageId && repeat.ExpectedExtensionId == dark.ExpectedExtensionId,
            "Reimport of keyless package changed stable identity");
        Pass("generic publisher ZIP consent preview, manifest metadata, stable keyless reimport");
        var directory = Path.Combine(root, "generic-unpacked");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), """
            {"manifest_version":3,"name":"Lino generic local fixture","version":"1.0.0","permissions":["storage"],"options_page":"seed.html","host_permissions":["http://127.0.0.1/*"],"content_scripts":[{"matches":["http://127.0.0.1/*"],"js":["content.js"]}]}
            """);
        File.WriteAllText(Path.Combine(directory,"seed.html"),"<html><body>synthetic storage</body></html>");
        var content = Path.Combine(directory, "content.js");
        File.WriteAllText(content, "document.documentElement.dataset.linoGeneric='original';");
        var dirPreview = await store.PreviewInstallAsync(directory, token);
        File.AppendAllText(content, "\n// user selected bytes changed");
        try
        {
            _ = await store.InstallAsync(directory, dirPreview.SourceFingerprint, token);
            throw new InvalidOperationException("Changed unpacked source was installed after preview");
        }
        catch(InvalidDataException) { Pass("generic unpacked source mutation after consent refused"); }
        dirPreview = await store.PreviewInstallAsync(directory, token);
        var extra = await store.InstallAsync(directory, dirPreview.SourceFingerprint, token);
        Require(extra.Name == "Lino generic local fixture" && store.GetInstalledExtensions().Count == 3 &&
            store.GetInstalledExtension(extra.PackageId)?.ExpectedExtensionId == extra.ExpectedExtensionId,
            "Generic multi-package catalogue incomplete");
        // Prove the installed copy is independent of later source folder changes.
        File.WriteAllText(content, "document.documentElement.dataset.linoGeneric='wrong-source';");
        Require(store.GetInstalledExtension(extra.PackageId) != null, "Installed copy depends on selected source");
        Pass("generic unpacked directory import and independent managed copy");
        var bad = Path.Combine(extra.AdaptedFolder,"content.js");
        byte[] saved = File.ReadAllBytes(bad);
        try
        {
            File.AppendAllText(bad, "\n// synthetic post-install tamper");
            try
            {
                _ = store.GetInstalledExtension(extra.PackageId);
                throw new InvalidOperationException("Managed generic package content tamper accepted");
            }
            catch(InvalidDataException) { Pass("generic package tamper refused before native activation"); }
        }
        finally { File.WriteAllBytes(bad,saved); }

        var directA=new WebView2();
        var directB=new WebView2();
        try
        {
            var a = await AddView(panel, Path.Combine(root,"generic-native-a"),token,directA);
            var b = await AddView(panel, Path.Combine(root,"generic-native-b"),token,directB);
            var ids = new[] { immersive.PackageId, dark.PackageId, extra.PackageId };
            var installed = await store.ReconcileProfileAsync(a.Profile, ids, token);
            Require(installed.Count==3 && installed[dark.PackageId]==dark.ExpectedExtensionId &&
                installed[immersive.PackageId]==immersive.ExpectedExtensionId &&
                installed[extra.PackageId]==extra.ExpectedExtensionId,
                "All three genuine package identities were not registered");
            var inventory = await UserInventory(a.Profile);
            Require(inventory.Count==3 && inventory.All(e=>e.IsEnabled),"Native multi-extension inventory wrong");
            await Navigate(a,origin.Url+"generic-light",token);
            await Navigate(b,origin.Url+"generic-light",token);
            await Eventually(async()=>await Eval(a,"document.documentElement.dataset.linoGeneric||''",token)=="original",token,"Unpacked script did not inject");
            await Eventually(async()=>await DarkReaderStyled(a,token),token,"Dark Reader did not darken native page");
            Require(!await DarkReaderStyled(b,token) &&
                await Eval(b,"document.documentElement.dataset.linoGeneric||''",token)=="",
                "Generic extensions leaked into another profile");
            Require((await store.ReconcileProfileAsync(a.Profile,ids,token)).Count==3,
                "Multi-extension reconcile not idempotent");
            Pass("actual Dark Reader stylesheet changes, generic injected script, native concurrent install and isolation");
            bool refused=false; try { await store.UninstallAsync(extra.PackageId,token); } catch(InvalidOperationException) { refused=true; }
            Require(refused,"Bound package uninstall was not refused");

            await Navigate(a,"chrome-extension://"+extra.ExpectedExtensionId+"/seed.html",token);
            await a.ExecuteScriptAsync("chrome.storage.local.set({linoHotMarker:'preserved'}).then(()=>document.body.dataset.seed='ok')").WaitAsync(Wait,token);
            await Eventually(async()=>await Eval(a,"document.body.dataset.seed||''",token)=="ok",token,"Native seed storage failed");
            await Navigate(a,origin.Url+"generic-before-disable",token);
            // Reconcile disables only the selected package, preserving its registration/storage.
            var remaining=await store.ReconcileProfileAsync(a.Profile,new[]{immersive.PackageId,extra.PackageId},token);
            Require(!remaining.ContainsKey(dark.PackageId) && remaining.Count==2,
                "Disabling one generic extension affected other packages");
            inventory=await UserInventory(a.Profile);
            Require(inventory.Count==3 && inventory.Count(e=>e.IsEnabled)==2 && !inventory.Single(e=>e.Id==dark.ExpectedExtensionId).IsEnabled,
                "Disabled Dark Reader should remain natively registered but disabled");
            await Navigate(a,origin.Url+"generic-disabled",token);
            Require(!await DarkReaderStyled(a,token),"Disabled Dark Reader still darkened a new document");
            await Eventually(async()=>await Eval(a,"document.documentElement.dataset.linoGeneric||''",token)=="original",token,"Other package stopped injecting");
            Pass("generic per-profile disable/removal leaves unrelated extensions active");
            Require((await store.ReconcileProfileAsync(a.Profile,Array.Empty<string>(),token)).Count==0 &&
                store.HasProfileBinding(a.Profile),"Disabling all packages should preserve registrations and data");
            inventory=await UserInventory(a.Profile);
            Require(inventory.Count==3 && inventory.All(e=>!e.IsEnabled),"Disabled native inventory should preserve registrations");
            Require((await store.ReconcileProfileAsync(a.Profile,new[]{extra.PackageId},token)).Count==1,"Hot re-enable failed");
            await Navigate(a,"chrome-extension://"+extra.ExpectedExtensionId+"/seed.html",token);
            await a.ExecuteScriptAsync("chrome.storage.local.get('linoHotMarker').then(v=>document.body.dataset.seed=v.linoHotMarker||'empty')").WaitAsync(Wait,token);
            await Eventually(async()=>await Eval(a,"document.body.dataset.seed||''",token)=="preserved",token,"Extension-local storage was lost during hot disable/re-enable");
            await Navigate(a,origin.Url+"generic-after-reenable",token);
            Require((await store.ReconcileProfileAsync(b.Profile,new[]{extra.PackageId},token)).Count==1,"Second native profile could not activate package");
            await Navigate(b,"chrome-extension://"+extra.ExpectedExtensionId+"/seed.html",token);
            await b.ExecuteScriptAsync("chrome.storage.local.get('linoHotMarker').then(v=>document.body.dataset.seed=v.linoHotMarker||'empty')").WaitAsync(Wait,token);
            await Eventually(async()=>await Eval(b,"document.body.dataset.seed||''",token)=="empty",token,"Extension-local storage crossed Spaces");
            await Navigate(b,origin.Url+"generic-before-b-cleanup",token);
            _=await store.ReconcileProfileAsync(b.Profile,Array.Empty<string>(),token);
            await store.RemoveDisabledProfileExtensionAsync(b.Profile,extra.PackageId,token);
            Pass("native hot disable/re-enable keeps extension storage and separate profile isolation");
            _=await store.ReconcileProfileAsync(a.Profile,Array.Empty<string>(),token);
            foreach(var packageId in ids)await store.RemoveDisabledProfileExtensionAsync(a.Profile,packageId,token);
            inventory=await UserInventory(a.Profile);
            Require(inventory.Count==0 && !store.HasProfileBinding(a.Profile),"Explicit native cleanup did not clear exact registrations");
            Pass("explicit native multi-package cleanup clears exact bindings");
            await store.UninstallAsync(extra.PackageId,token);
            Require(store.GetInstalledExtension(extra.PackageId)==null && store.GetInstalledExtensions().Count==2,"Uninstall did not remove only the selected unbound package");
            Pass("generic uninstall blocks bound profiles and removes only explicitly selected unbound package");
        }
        finally { await CloseView(panel,directA,false,token); await CloseView(panel,directB,false,token); }
        await GenericProductAction(panel,owner,root,store,immersive,dark,origin,token);
    }

    static async Task<List<CoreWebView2BrowserExtension>> UserInventory(CoreWebView2Profile profile)
    {
        var values=await profile.GetBrowserExtensionsAsync();
        var user=values.Where(item=>!(item.IsEnabled && (
            (item.Id=="dgiklkfkllikcanfonkcabmbdfmgleag" && item.Name=="Microsoft Clipboard Extension") ||
            (item.Id=="mhjfbmdgcfjbbpaeojofohoefgiehjai" && item.Name=="Microsoft Edge PDF Viewer")))).ToList();
        Console.WriteLine("Native user inventory: "+string.Join(", ",user.Select(e=>e.Name+"="+e.Id+":"+e.IsEnabled)));
        return user;
    }

    static async Task<bool> DarkReaderStyled(CoreWebView2 page,CancellationToken token)
    {
        const string cssProbe = """
            (()=>{const p=document.querySelector('p');if(!p||!document.querySelector('.darkreader'))return 'no';
            const rgb=getComputedStyle(document.documentElement).backgroundColor.match(/\d+/g)?.map(Number);
            const fg=getComputedStyle(p).color.match(/\d+/g)?.map(Number);
            return rgb && fg && rgb.length>=3 && fg.length>=3 && rgb[0]<150 && rgb[1]<150 && rgb[2]<150 &&
                fg[0]>140 && fg[1]>140 && fg[2]>140 ? 'yes' : 'no';})()
            """;
        return await Eval(page,cssProbe,token)=="yes";
    }
}
