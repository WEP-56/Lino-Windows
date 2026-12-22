using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    static async Task ProductFixture(Grid panel,Window window,string root,string zip,Origin origin,CancellationToken token,bool actionOnly=false)
    {
        var store=new ControlledExtensionStore(Path.Combine(root,"controlled-store"));
        var package=await store.InstallImmersiveTranslateAsync(zip,token);
        Require(package.ExpectedExtensionId==ControlledExtensionStore.NativeId &&
                package.Sha256.Equals(ControlledExtensionStore.OfficialSha256,StringComparison.OrdinalIgnoreCase),
                "Official package identity failed");
        Require(store.GetInstalledImmersiveTranslate()!=null,"Controlled package not persisted");
        Pass("official pinned ZIP import and identity; no real user credential/profile");
        if(actionOnly) { await ActionOnlyFixture(panel,window,root,store,package,origin,token); return; }
        TamperProof(store,package);
        var native=new WebView2();
        var direct=Path.Combine(root,"controlled-direct");
        try
        {
            var core=await AddView(panel,direct,token,native);
            string[] Snapshot()=>Directory.EnumerateFileSystemEntries(package.AdaptedFolder,"*",SearchOption.AllDirectories)
                .Select(path=>Path.GetRelativePath(package.AdaptedFolder,path)).ToArray();
            var before=Snapshot();
            var expected=await store.ReconcileProfileAsync(core.Profile,true,token);
            foreach(var addition in Snapshot().Except(before,StringComparer.OrdinalIgnoreCase))
                {
                string path=Path.Combine(package.AdaptedFolder,addition);
                if(Directory.Exists(path)) Console.WriteLine("Native-created adapted directory: "+addition);
                else
                {
                    Console.WriteLine("Native-created adapted file: "+addition+" bytes="+new FileInfo(path).Length);
                    if(addition.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&new FileInfo(path).Length<=65536)
                    {
                        using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                        if(json.RootElement.ValueKind==System.Text.Json.JsonValueKind.Object)
                            foreach(var property in json.RootElement.EnumerateObject().Take(10))
                                Console.WriteLine("Native metadata field: "+property.Name+" : "+property.Value.ValueKind);
                    }
                }
            }
            Require(expected==package.ExpectedExtensionId && store.HasProfileBinding(direct),"Expected native profile binding absent");
            Require(await store.ReconcileProfileAsync(core.Profile,true,token)==expected,"Controlled reconciliation not idempotent");
            var inventory=await core.Profile.GetBrowserExtensionsAsync();
            Require(Enumerable.Range(0,inventory.Count).Count(i=>inventory[i].Id==expected && inventory[i].IsEnabled)==1,
                "Expected exactly one installed enabled official extension");
            Require(await store.ReconcileProfileAsync(core.Profile,false,token)==null && store.HasProfileBinding(direct),
                "Controlled disable did not preserve binding");
            inventory=await core.Profile.GetBrowserExtensionsAsync();
            Require(Enumerable.Range(0,inventory.Count).Any(i=>inventory[i].Id==expected&&!inventory[i].IsEnabled),"Official extension was not natively disabled");
            await store.RemoveDisabledProfileExtensionAsync(core.Profile,package.PackageId,token);
            inventory=await core.Profile.GetBrowserExtensionsAsync();
            Require(!store.HasProfileBinding(direct)&&!Enumerable.Range(0,inventory.Count).Any(i=>inventory[i].Id==expected),"Explicit removal did not clear native registered extension");
            Pass("official package native registration, idempotence and removal");
        }
        finally { if(native.CoreWebView2!=null)await CloseView(panel,native,false,token);else{panel.Children.Remove(native);native.Dispose();} }

        var profiles=Path.Combine(root,"product-profiles");
        string a=Guid.NewGuid().ToString("N"), b=Guid.NewGuid().ToString("N"), c=Guid.NewGuid().ToString("N"),
            p=Guid.NewGuid().ToString("N"), blocked=Guid.NewGuid().ToString("N"), unknown=Guid.NewGuid().ToString("N");
        var enabled=new HashSet<string>{a,c,p,blocked,unknown};
        var protectedSpaces=new HashSet<string>{blocked};
        string folder(string id)=>Path.Combine(profiles,id);
        Require(!Directory.Exists(profiles),"Product fixture profile root was preloaded");

        // Seed an unrelated extension in a disposable UDF and shut its native process down.
        var bad=new WebView2();
        try
        {
            var core=await AddView(panel,folder(unknown),token,bad);
            var addition=await core.Profile.AddBrowserExtensionAsync(CreateFixture(root)).WaitAsync(Wait,token);
            Require(addition.IsEnabled,"Unrelated test extension was not seeded");
        }
        finally { if(bad.CoreWebView2!=null)await CloseView(panel,bad,true,token);else{panel.Children.Remove(bad);bad.Dispose();} }

        using var surface=new TabSurface
        {
            ProfileRoot=profiles,
            ControlledExtensions=store,
            UserExtensionsEnabledForSpace=enabled.Contains,
            RestrictNonProxiedWebRtcForSpace=protectedSpaces.Contains,
            IsEphemeralSpace=id=>id==p,
            // Refuse Internet proxy connections during controlled fixture tests.
            ProxyForSpace=_=>"http://127.0.0.1:1"
        };
        var states=new Dictionary<string,TabPageState>();
        surface.PageChanged+=s=>states[s.TabId]=s;
        panel.Children.Add(surface);
        try
        {
            Require(!Directory.Exists(folder(c)),"Unopened ordinary Space already allocated a profile");
            async Task<CoreWebView2> Open(string space,string tab)
            {
                Require(await surface.ShowAsync(space,tab,null).WaitAsync(Wait,token),"Admission failed: "+space);
                var view=((Grid)surface.Content).Children.OfType<WebView2>().SingleOrDefault(v=>v.IsVisible);
                Require(view?.CoreWebView2!=null,"Native tab absent: "+states.GetValueOrDefault(tab)?.Error);
                return view!.CoreWebView2;
            }
            var ac=await Open(a,"a1");
            Require(ac.Profile.IsInPrivateModeEnabled==false && store.HasProfileBinding(folder(a)),
                "Ordinary enabled Space did not bind installed extension");
            var row=await ac.Profile.GetBrowserExtensionsAsync();
            Require(Enumerable.Range(0,row.Count).Any(i=>row[i].Id==package.ExpectedExtensionId&&row[i].IsEnabled),"Product enabled Space missing official native extension");
            Require(!Directory.Exists(folder(c))&&!store.HasProfileBinding(folder(c)),"Unopened enabled Space was preloaded");
            await Navigate(ac,origin.Url+"product-a",token);
            _=await Eval(ac,"localStorage.setItem('product','A');document.cookie='product=A; path=/';'seeded'",token);
            uint pid=ac.BrowserProcessId;
            var a2=await Open(a,"a2");
            Require(a2.BrowserProcessId==pid,"Same-Space tab did not reuse browser process");
            await Navigate(a2,origin.Url+"product-a2",token);
            Require(await Eval(a2,"(localStorage.getItem('product')||'')+'|'+document.cookie",token)=="A|product=A",
                "Same-Space page storage not shared");
            Pass("product lazy admission, one Space native runtime and shared site storage");
            var cc=await Open(c,"c");
            Require(store.HasProfileBinding(folder(c))&&cc.BrowserProcessId!=pid,"Second enabled Space did not get distinct native runtime/binding");
            var inventoryC=await cc.Profile.GetBrowserExtensionsAsync();
            Require(Enumerable.Range(0,inventoryC.Count).Any(i=>inventoryC[i].Id==package.ExpectedExtensionId&&inventoryC[i].IsEnabled),
                "Second enabled Space missing official native extension");
            await Navigate(cc,origin.Url+"product-c",token);
            Require(await Eval(cc,"(localStorage.getItem('product')||'')+'|'+document.cookie",token)=="|","Enabled Space C inherited A site storage");
            Require(store.GetInstalledImmersiveTranslate()!=null,"Shared native DNR cache damaged package validation");
            Pass("product second enabled Space uses same verified package, separate profile/runtime/site data");

            var bc=await Open(b,"b");
            Require(!store.HasProfileBinding(folder(b)),"Disabled Space has unexpected extension binding");
            await Navigate(bc,origin.Url+"product-b",token);
            Require(await Eval(bc,"(localStorage.getItem('product')||'')+'|'+document.cookie",token)=="|","Site storage leaked across product Spaces");
            var pc=await Open(p,"private");
            Require(pc.Profile.IsInPrivateModeEnabled && !store.HasProfileBinding(folder(p)),"Private Space accepted user extension");
            Pass("product disabled Space and private admission isolated");
            var protectedCore=await Open(blocked,"webRtcAndExtension");
            var protectedInventory=await protectedCore.Profile.GetBrowserExtensionsAsync();
            Require(protectedInventory.Any(e=>e.Id==package.ExpectedExtensionId&&e.IsEnabled)&&
                protectedInventory.Any(e=>e.Id=="clkfkoajmdlphmkleladnmmibefpalih"&&e.IsEnabled),
                "Protected Space did not admit both verified official extension and built-in guard.");
            await Navigate(protectedCore,origin.Url+"protected-product",token);
            Require(await Eval(protectedCore,"(localStorage.getItem('product')||'')+'|'+document.cookie",token)=="|",
                "Protected extension Space inherited site storage.");
            Pass("product WebRTC guard and verified official user extension coexist in separate profile");
            bool refused=false;
            try
            {
                bool ok=await surface.ShowAsync(unknown,"unknown",null).WaitAsync(Wait,token);
                refused=!ok||states.GetValueOrDefault("unknown")?.Error!=null;
            }
            catch(InvalidOperationException){refused=true;}
            Require(refused&&!store.HasProfileBinding(folder(unknown)),"Unknown unrelated extension was admitted");
            Pass("product unknown extension guard before page navigation");
            a2=await Open(a,"a2");
            await VerifyAction(surface,window,a,"a2",package,a2,token);

            Console.WriteLine("BOUNDARY: external translation service/accounts not accessed; local package/profile validation only.");
        }
        finally { panel.Children.Remove(surface); }
    }
}
