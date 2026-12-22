using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Reflection;
using System.Text.Json;

internal static partial class Program
{
    static async Task StylusFixture(Grid panel,Window owner,string root,string zip,Origin origin,CancellationToken token)
    {
        var store=new ControlledExtensionStore(Path.Combine(root,"stylus-store"));
        var preview=await store.PreviewInstallAsync(zip,token);
        Require(preview.Name=="Stylus" && preview.Version=="2.4.20" && preview.ManifestVersion==3 &&
            preview.Permissions.Contains("scripting") && preview.Permissions.Contains("sidePanel") &&
            preview.OptionsPath==null && preview.SidePanelPath==null,
            "Stylus actual MV3 manifest preview wrong (no declared options/static panel)");
        var stylus=await store.InstallAsync(zip,preview.SourceFingerprint,token);
        Require(stylus.PopupPath=="popup.html" && stylus.ExpectedExtensionId==preview.ExpectedExtensionId &&
            stylus.UsesActionReceipt && stylus.SidePanelPath==null && stylus.OptionsPath==null,
            "Stylus self-key identity or genuine declared popup not preserved");
        Pass("official Stylus MV3 ZIP imported generically with genuine publisher-key ID and manifest metadata");
        string space=Guid.NewGuid().ToString("N"), tab="stylus-target", other=Guid.NewGuid().ToString("N");
        using var surface=new TabSurface{
            ProfileRoot=Path.Combine(root,"stylus-profiles"),ControlledExtensions=store,
            UserExtensionPackagesForSpace=id=>id==space?new[]{stylus.PackageId}:Array.Empty<string>(),
            ProxyForSpace=_=>"http://127.0.0.1:1"
        };
        panel.Children.Add(surface);
        try
        {
            Require(await surface.ShowAsync(space,tab,null).WaitAsync(Wait,token),"Stylus Space did not admit actual native profile");
            var view=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible);
            var page=view.CoreWebView2;
            var inventory=await UserInventory(page.Profile);
            Require(inventory.Count==1 && inventory.Single().Id==stylus.ExpectedExtensionId && inventory.Single().IsEnabled,
                "Official Stylus native registration missing");
            await Navigate(page,origin.Url+"stylus-target",token);
            Pass("official Stylus genuine MV3 enabled in native product profile");
            var can=typeof(TabSurface).GetMethod("CanOpenControlledExtension",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var run=typeof(TabSurface).GetMethod("RunControlledActionAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
            await Eventually(()=>Task.FromResult(can.Invoke(surface,new object[]{space,tab,stylus}) is true),token,"Stylus popup action target not eligible");
            typeof(TabSurface).GetProperty("ControlledExtensionDiagnostic",BindingFlags.NonPublic|BindingFlags.Instance)!
                .SetValue(surface,(Action<string>)(s=>Console.WriteLine("Stylus stage: "+s)));
            owner.Activate();
            await Eventually(()=>Task.FromResult(owner.IsActive),token,"Owned Stylus test window not foreground");
            var action=(Task<bool>)run.Invoke(surface,new object?[]{owner,space,tab,stylus,null})!;
            WebView2? popup=null;var sw=Stopwatch.StartNew();
            while(sw.Elapsed<Wait){popup=Walk(surface).OfType<WebView2>().SingleOrDefault(v=>v.IsVisible&&v.IsEnabled&&v.CoreWebView2!=page&&v.CoreWebView2!=null);if(popup!=null)break;if(action.IsCompleted&&!await action)break;await Task.Delay(75,token);}
            Require(popup?.CoreWebView2!=null,"Official Stylus native popup proof not verified");
            var pc=popup!.CoreWebView2;
            Require(pc.Profile.ProfilePath==page.Profile.ProfilePath && pc.BrowserProcessId==page.BrowserProcessId &&
                pc.Source=="chrome-extension://"+stylus.ExpectedExtensionId+"/popup.html","Stylus popup native source/profile mismatch");
            await Eventually(async()=>await Eval(pc,"String(document.body?.id==='stylus-popup'&&typeof globalThis.API?.styles?.install==='function')",token)=="true",
                token,"Stylus genuine popup UI/API not loaded");
            // Invoke the publisher's actual install API used by its Manage UI for a local
            // synthetic style. Do not edit Chromium or extension-private database files.
            string entry=JsonSerializer.Serialize(new {name="Lino local fixture style",enabled=true,sections=new[]{
                new{code="html,body {background-color:rgb(7,22,99)!important} p {color:rgb(231,87,14)!important}",urlPrefixes=new[]{origin.Url}}
            }});
            await pc.ExecuteScriptAsync("API.styles.install("+entry+").then(x=>document.body.dataset.linoStyleId=String(x?.id||x||''),e=>document.body.dataset.linoStyleError=String(e));").WaitAsync(Wait,token);
            await Eventually(async()=> (await Eval(pc,"document.body.dataset.linoStyleId||''",token)).Length>0 ||
                (await Eval(pc,"document.body.dataset.linoStyleError||''",token)).Length>0,token,"Stylus own style API did not resolve");
            string styleError=await Eval(pc,"document.body.dataset.linoStyleError||''",token);
            Require(styleError.Length==0,"Stylus style API error: "+styleError);
            var styleId=await Eval(pc,"document.body.dataset.linoStyleId||''",token);
            Require(int.TryParse(styleId,out int id) && id>0,"Stylus style install did not return real ID");
            async Task<bool> Styled()=>await Eval(page,"getComputedStyle(document.documentElement).backgroundColor+'|'+getComputedStyle(document.querySelector('p')).color",token)=="rgb(7, 22, 99)|rgb(231, 87, 14)";
            await Eventually(Styled,token,"Actual Stylus stylesheet did not change localhost computed styles");
            Pass("official Stylus popup/worker installs local style via genuine API and applies exact CSS to current page");
            await pc.ExecuteScriptAsync($"API.styles.toggle({id},false)").WaitAsync(Wait,token);
            await Eventually(async()=>!await Styled(),token,"Stylus toggle did not remove style");
            await pc.ExecuteScriptAsync($"API.styles.toggle({id},true)").WaitAsync(Wait,token);
            await Eventually(Styled,token,"Stylus toggle did not restore style");
            Pass("actual Stylus worker style disable/enable changes rendered CSS");
            var canOptions=typeof(TabSurface).GetMethod("CanOpenExtensionOptions",BindingFlags.NonPublic|BindingFlags.Instance)!;
            string managerUrl="chrome-extension://"+stylus.ExpectedExtensionId+"/manage.html";
            Require(canOptions.Invoke(surface,new object[]{space,managerUrl}) is false,"Uninitiated manager URL admitted before publisher action");
            string? managerRequest=null;
            typeof(TabSurface).GetProperty("OpenExtensionTab",BindingFlags.NonPublic|BindingFlags.Instance)!
                .SetValue(surface,(Action<string>)(u=>{managerRequest=u;Console.WriteLine("Stylus product requested owned extension tab: "+u);}));
            var nativeRequests=new List<string>();
            void OnNew(object? sender,CoreWebView2NewWindowRequestedEventArgs e)
            { nativeRequests.Add(e.Uri); Console.WriteLine("Stylus native NewWindowRequested: "+e.Uri+" initiated="+e.IsUserInitiated+" handled="+e.Handled); }
            pc.NewWindowRequested+=OnNew;
            page.NewWindowRequested+=OnNew;
            try
            {
                await Eventually(async()=>await Eval(pc,"String(!!document.querySelector('#popup-manage-button'))",token)=="true",token,"Official Stylus manager button missing");
                string coords=await Eval(pc,"(()=>{let el=document.querySelector('#popup-manage-button');el.scrollIntoView();let r=el.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2});})()",token);
                using var point=JsonDocument.Parse(coords);
                double x=point.RootElement.GetProperty("x").GetDouble(),y=point.RootElement.GetProperty("y").GetDouble();
                Require(owner.IsActive && x>=0 && y>=0,"Owned Stylus popup not foreground or manager button not visible");
                foreach(string type in new[]{"mousePressed","mouseReleased"})
                {
                    string input=JsonSerializer.Serialize(new {type,button="left",buttons=type=="mousePressed"?1:0,x,y,clickCount=1});
                    await pc.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",input).WaitAsync(Wait,token);
                }
                var timer=Stopwatch.StartNew();
                while(managerRequest==null&&timer.Elapsed<TimeSpan.FromSeconds(4))await Task.Delay(100,token);
                Console.WriteLine("Stylus manager native requests observed: "+nativeRequests.Count+"; product routed="+(managerRequest!=null));
            }
            finally
            {
                try{pc.NewWindowRequested-=OnNew;}catch(Exception error) when(error is InvalidOperationException or System.Runtime.InteropServices.COMException){}
                try{page.NewWindowRequested-=OnNew;}catch(Exception error) when(error is InvalidOperationException or System.Runtime.InteropServices.COMException){}
            }
            Require(managerRequest==managerUrl,"Real official Stylus Manage button was not routed to its own extension document");
            Require(canOptions.Invoke(surface,new object[]{space,managerUrl}) is true && canOptions.Invoke(surface,new object[]{other,managerUrl}) is false,"Verified management receipt absent or leaked across Spaces");
            Require(await surface.ShowAsync(space,"stylus-manager",managerRequest).WaitAsync(Wait,token),"Authenticated management tab did not admit");
            var manager=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
            await Eventually(async()=>manager.Source==managerUrl && (await Eval(manager,"document.body?.innerText||''",token)).Contains("Lino local fixture style"),token,"Official Stylus manager did not render real installed style");
            Require(manager.Profile.ProfilePath==page.Profile.ProfilePath && manager.BrowserProcessId==page.BrowserProcessId,"Manager did not inherit exact native profile");
            Require(canOptions.Invoke(surface,new object[]{space,managerUrl}) is false,"One-use manager route was reusable");
            Pass("real Stylus Manage user click opens verified one-use own HTML tab with actual style list; no cross-Space reuse");

            Require(canOptions.Invoke(surface,new object[]{space,"chrome-extension://"+stylus.ExpectedExtensionId+"/options.html"}) is false,
                "Undeclared Stylus options page was improperly authorized as manifest options");
            Require(await surface.ShowAsync(other,"stylus-other",null).WaitAsync(Wait,token),"Disabled Stylus Space refused");
            await action.WaitAsync(Wait,token);
            var b=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
            await Navigate(b,origin.Url+"stylus-unrelated",token);
            Require(await Eval(b,"getComputedStyle(document.documentElement).backgroundColor",token)=="rgb(255, 255, 255)","Stylus style leaked into disabled Space");
            Pass("official Stylus styles isolated per Space; undeclared management path not admitted as options");
        }
        finally{panel.Children.Remove(surface);}
    }
}
