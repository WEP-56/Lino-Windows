using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    static async Task GenericActionOnlyFixture(Grid panel,Window owner,string root,string immersiveZip,
        string darkZip,Origin origin,CancellationToken token,bool baselineBlock=false)
    {
        var store=new ControlledExtensionStore(System.IO.Path.Combine(root,"generic-action-store"));
        var immersive=await store.InstallImmersiveTranslateAsync(immersiveZip,token);
        var preview=await store.PreviewInstallAsync(darkZip,token);
        var dark=await store.InstallAsync(darkZip,preview.SourceFingerprint,token);
        await GenericProductAction(panel,owner,root,store,immersive,dark,origin,token,baselineBlock);
    }

    static async Task GenericProductAction(Grid panel, Window owner, string root, ControlledExtensionStore store,
        InstalledControlledExtension immersive, InstalledControlledExtension dark, Origin origin, CancellationToken token,bool baselineBlock=false)
    {
        string space = Guid.NewGuid().ToString("N"), tab = "dark-target", otherSpace=Guid.NewGuid().ToString("N");
        using var surface = new TabSurface
        {
            ProfileRoot=System.IO.Path.Combine(root,"generic-product-profiles"),
            ControlledExtensions=store,
            UserExtensionPackagesForSpace=id=>id==space?new[]{immersive.PackageId,dark.PackageId}:Array.Empty<string>(),
            ProxyForSpace=_=>"http://127.0.0.1:1"
        };
        panel.Children.Add(surface);
        try
        {
            Require(await surface.ShowAsync(space,tab,null).WaitAsync(Wait,token),"Product generic admission refused");
            var view = ((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible);
            var page=view.CoreWebView2;
            var inventory=await UserInventory(page.Profile);
            Require(inventory.Count==2 && inventory.Any(e=>e.Id==dark.ExpectedExtensionId) &&
                inventory.Any(e=>e.Id==immersive.ExpectedExtensionId),"Existing extension and Dark Reader not installed in same Space");
            await Navigate(page,origin.Url+"dark-target",token);
            await Eventually(async()=>await DarkReaderStyled(page,token),token,"Product Space did not apply real Dark Reader CSS");
            var method=typeof(TabSurface).GetMethod("RunControlledActionAsync",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                ??throw new InvalidOperationException("Product action entry absent");
            var can=typeof(TabSurface).GetMethod("CanOpenControlledExtension",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                ??throw new InvalidOperationException("Product generic action guard absent");
            await Eventually(()=>Task.FromResult(can.Invoke(surface,new object[]{space,tab,dark}) is true),token,"Generic native action guard not ready");
            typeof(TabSurface).GetProperty("ControlledExtensionDiagnostic",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                .SetValue(surface,(Action<string>)(s=>Console.WriteLine("Generic action stage: "+s)));
            owner.Activate();
            await Eventually(()=>Task.FromResult(owner.IsActive),token,"Owned fixture not foreground");
            if(baselineBlock)
            {
                await page.ExecuteScriptAsync("window.addEventListener('contextmenu', e=>{document.documentElement.dataset.baselineBlocked='yes';e.preventDefault()},true);").WaitAsync(Wait,token);
                var negative=(Task<bool>)method.Invoke(surface,new object?[]{owner,space,tab,dark,null})!;
                bool accepted=await negative.WaitAsync(TimeSpan.FromSeconds(8),token);
                var blocker=await Eval(page,"document.documentElement.dataset.baselineBlocked||''",token);
                Require(!accepted&&blocker=="yes","Baseline did not reproduce suppression by real on-page preventDefault");
                Pass("BASELINE negative control: actual page preventDefault suppressed extension action receipt");
                return;
            }
            await page.ExecuteScriptAsync("window.addEventListener('contextmenu',e=>{document.documentElement.dataset.round3Blocker='invoked';e.preventDefault()},true)").WaitAsync(Wait,token);
            var action=(Task<bool>)method.Invoke(surface,new object?[]{owner,space,tab,dark,null})!;
            WebView2? popup=null;
            var start=Stopwatch.StartNew();
            while(start.Elapsed<Wait)
            {
                token.ThrowIfCancellationRequested();
                popup=Walk(surface).OfType<WebView2>().SingleOrDefault(v=>v.IsVisible && v.IsEnabled && v.CoreWebView2!=page && v.CoreWebView2 is not null);
                if(popup!=null)break;
                if(action.IsCompleted && !await action)break;
                await Task.Delay(75,token);
            }
            Require(popup?.CoreWebView2!=null,"Generic Dark Reader popup/receipt not verified");
            var pc=popup!.CoreWebView2;
            Require(pc.Source=="chrome-extension://"+dark.ExpectedExtensionId+"/"+dark.PopupPath &&
                pc.Profile.ProfilePath==page.Profile.ProfilePath && pc.BrowserProcessId==page.BrowserProcessId,
                "Dark Reader popup source/profile not inherited");
            await Task.Delay(1500,token);
            Console.WriteLine("Dark popup body diagnostic: "+(await Eval(pc,"document.body?.innerText.slice(0,700)||''",token)).Replace('\n','|'));
            await pc.ExecuteScriptAsync("""
                Promise.all([chrome.tabs.query({active:true,currentWindow:true}),chrome.tabs.query({active:true,lastFocusedWindow:true,windowType:'normal'})])
                   .then(v=>document.documentElement.dataset.linoTest=JSON.stringify(v.map(tabs=>tabs.map(t=>({id:t.id,url:t.url,windowId:t.windowId}))))).catch(e=>document.documentElement.dataset.linoTest=String(e));
                """).WaitAsync(Wait,token);
            await Task.Delay(350,token);
            Console.WriteLine("Dark popup query diagnostic: "+await Eval(pc,"document.documentElement.dataset.linoTest||''",token));
            await Eventually(async()=>(await Eval(pc,"document.querySelector('.site-toggle__url')?.textContent||''",token)).Contains("127.0.0.1"),token,
                "Dark Reader popup did not identify genuine active localhost tab");
            Require(await Eval(pc,"String(!!document.querySelector('.site-toggle.site-toggle--active:not(.site-toggle--disabled)'))",token)=="true",
                "Dark Reader popup reported unavailable or wrong site state");
            await pc.ExecuteScriptAsync("document.querySelector('.site-toggle').click()").WaitAsync(Wait,token);
            await Eventually(async()=>!await DarkReaderStyled(page,token),token,"Real Dark Reader site toggle did not remove page dark styles");
            await Eventually(async()=>await Eval(pc,"String(!document.querySelector('.site-toggle.site-toggle--active'))",token)=="true",
                token,"Dark Reader site toggle UI did not update");
            await pc.ExecuteScriptAsync("document.querySelector('.site-toggle').click()").WaitAsync(Wait,token);
            await Eventually(async()=>await DarkReaderStyled(page,token),token,"Real Dark Reader site toggle did not restore styles");
            Require(await Eval(page,"document.documentElement.dataset.round3Blocker||''",token)=="","Activation guard allowed page contextmenu listener to block real receipt");
            Pass("actual Dark Reader native product popup identifies selected site and toggles dark stylesheet off/on even when page prevents contextmenu");
            string url="chrome-extension://"+dark.ExpectedExtensionId+"/"+dark.OptionsPath;
            Require(await surface.ShowAsync(space,"dark-options",url).WaitAsync(Wait,token),"Manifest options tab was refused");
            Require(await action.WaitAsync(Wait,token),"Generic native action did not report success after popup closed");
            var opt=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
            await Eventually(()=>Task.FromResult(opt.Source==url),token,"Manifest options document did not load");
            Require(opt.BrowserProcessId==page.BrowserProcessId && opt.Profile.ProfilePath==page.Profile.ProfilePath,
                "Manifest options document opened in the wrong Space");
            Pass("manifest-declared Dark Reader options page uses current Space");
            var canOptions=typeof(TabSurface).GetMethod("CanOpenExtensionOptions",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            Require(canOptions.Invoke(surface,new object[]{otherSpace,url}) is false && canOptions.Invoke(surface,new object[]{space,"chrome-extension://"+dark.ExpectedExtensionId+"/arbitrary.html"}) is false,"Generic options guard allowed unrelated Space or arbitrary resource");
            Pass("generic options guard rejects unrelated Space and undeclared path");
            Require(await surface.ShowAsync(otherSpace,"other",null).WaitAsync(Wait,token),"Disabled Space admission refused");
            var other=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
            await Navigate(other,origin.Url+"generic-disabled-space",token);
            Require(!await DarkReaderStyled(other,token),"Disabled Space unexpectedly darkened");
            Pass("generic product disabled Space did not receive Dark Reader");
        }
        finally { panel.Children.Remove(surface); }
        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Walk(System.Windows.Media.VisualTreeHelper.GetChild(node,i))) yield return child;
        }
    }
}
