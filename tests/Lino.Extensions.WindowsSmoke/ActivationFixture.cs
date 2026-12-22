using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Reflection;
using System.Text.Json;

internal static partial class Program
{
    static async Task ActivationFixture(Grid panel,Window owner,string root,Origin origin,CancellationToken token)
    {
        var store=new ControlledExtensionStore(Path.Combine(root,"activation-store"));
        var dir=Path.Combine(root,"action-no-popup");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"manifest.json"),"""
            {"manifest_version":3,"name":"Lino genuine no-popup action","version":"1.0.0",
             "permissions":["activeTab","scripting","storage","contextMenus"],"background":{"service_worker":"worker.js"},"action":{}}
            """);
        File.WriteAllText(Path.Combine(dir,"worker.js"),"""
            chrome.runtime.onInstalled.addListener(()=>chrome.contextMenus.create({id:'fixture-context',title:'Fixture real context action',contexts:['page']}));
            chrome.action.onClicked.addListener(async tab=>{
              await chrome.scripting.executeScript({target:{tabId:tab.id},args:[tab.id,tab.url],func:(id,url)=>{
                const d=document.documentElement.dataset; d.fixtureAction=String(Number(d.fixtureAction||0)+1);
                d.fixtureActionId=String(id);d.fixtureActionUrl=url;
              }});
            });
            chrome.contextMenus.onClicked.addListener(async (info,tab)=>{
              if(info.menuItemId!=='fixture-context')return;
              await chrome.scripting.executeScript({target:{tabId:tab.id},func:()=>{document.documentElement.dataset.fixtureContext='yes'}});
            });
            """);
        var preview=await store.PreviewInstallAsync(dir,token);
        var action=await store.InstallAsync(dir,preview.SourceFingerprint,token);
        Require(action.HasAction && action.PopupPath.Length==0 && action.UsesActionReceipt &&
            action.HostPermissions.Count==0 && action.Permissions.Contains("activeTab"),
            "Action-only manifest not admitted or gained host permission");
        var side=Path.Combine(root,"panel-extension");Directory.CreateDirectory(side);
        File.WriteAllText(Path.Combine(side,"manifest.json"),"""
            {"manifest_version":3,"name":"Lino static side panel","version":"1.0.0",
             "permissions":["tabs","storage","contextMenus","sidePanel"],"background":{"service_worker":"worker.js"},
             "action":{"default_popup":"popup.html"},"side_panel":{"default_path":"panel.html"}}
            """);
        File.WriteAllText(Path.Combine(side,"worker.js"),"chrome.runtime.onInstalled.addListener(()=>{});");
        File.WriteAllText(Path.Combine(side,"popup.html"),"<html><body><script src='view.js'></script></body></html>");
        File.WriteAllText(Path.Combine(side,"panel.html"),"<html><body><h1>Owned fixture panel</h1><script src='view.js'></script></body></html>");
        File.WriteAllText(Path.Combine(side,"view.js"),"""
            Promise.all([chrome.tabs.query({active:true,currentWindow:true}),new Promise(resolve=>chrome.tabs.query({active:true},resolve))])
                .then(([a,b])=>{document.body.dataset.active=a[0]?.url||'';document.body.dataset.callback=b[0]?.url||''});
            """);
        preview=await store.PreviewInstallAsync(side,token);
        var sidePackage=await store.InstallAsync(side,preview.SourceFingerprint,token);
        Require(sidePackage.SidePanelPath=="panel.html" && sidePackage.PopupPath=="popup.html" && sidePackage.UsesActionReceipt,
            "Manifest static side panel metadata missing");
        Pass("action-only and side-panel manifest admitted with exact declared permissions/resources");

        string space=Guid.NewGuid().ToString("N"),other=Guid.NewGuid().ToString("N");
        string active="action-tab",inactive="inactive-tab";
        var panelHost=new Grid {Width=360,Visibility=Visibility.Collapsed};
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var enabled=new HashSet<string>{action.PackageId,sidePackage.PackageId};
        using var surface=new TabSurface{
            ProfileRoot=Path.Combine(root,"activation-profiles"),ControlledExtensions=store,
            UserExtensionPackagesForSpace=id=>id==space?enabled:Array.Empty<string>(),
            ProxyForSpace=_=>"http://127.0.0.1:1"
        };
        typeof(TabSurface).GetProperty("ExtensionSidePanelContainer",BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public)!.SetValue(surface,panelHost);
        layout.Children.Add(surface); Grid.SetColumn(panelHost,1);layout.Children.Add(panelHost);
        panel.Children.Add(layout);
        try
        {
            async Task<CoreWebView2> Open(string sp,string tab,string url)
            {
                Require(await surface.ShowAsync(sp,tab,null).WaitAsync(Wait,token),"Activation fixture tab not admitted");
                var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
                await Navigate(core,url,token);
                return core;
            }
            var otherPage=await Open(other,"other-space",origin.Url+"blocked-space");
            var nonTarget=await Open(space,inactive,origin.Url+"not-target");
            var target=await Open(space,active,origin.Url+"action-target");
            var method=typeof(TabSurface).GetMethod("RunControlledActionAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var guard=typeof(TabSurface).GetMethod("CanOpenControlledExtension",BindingFlags.NonPublic|BindingFlags.Instance)!;
            typeof(TabSurface).GetProperty("ControlledExtensionDiagnostic",BindingFlags.NonPublic|BindingFlags.Instance)!
                .SetValue(surface,(Action<string>)(s=>Console.WriteLine("Activation stage: "+s)));
            await Eventually(()=>Task.FromResult(guard.Invoke(surface,new object[]{space,active,action}) is true),token,"No-popup action not eligible");
            owner.Activate();
            await Eventually(()=>Task.FromResult(owner.IsActive),token,"Owned fixture cannot get foreground");
            async Task RunClick() => Require(await ((Task<bool>)method.Invoke(surface,new object?[]{owner,space,active,action,null})!)
                .WaitAsync(Wait,token),"No-popup action failed");
            await RunClick();
            await Eventually(async()=>await Eval(target,"document.documentElement.dataset.fixtureAction||''",token)=="1",token,"onClicked listener did not inject exact target DOM");
            Require(await Eval(target,"document.documentElement.dataset.fixtureActionUrl||''",token)==origin.Url+"action-target" &&
                (await Eval(target,"document.documentElement.dataset.fixtureActionId||''",token)).Length>0 &&
                await Eval(nonTarget,"document.documentElement.dataset.fixtureAction||''",token)=="" &&
                await Eval(otherPage,"document.documentElement.dataset.fixtureAction||''",token)=="",
                "Native onClicked used wrong tab/profile");
            Require(await Eval(target,"document.documentElement.dataset.fixtureContext||''",token)=="",
                "Native activation invoked unrelated context handler");
            Pass("actual product no-popup onClicked grants activeTab, exact target and no cross-tab or Space leak");

            // The ordinary native menu must keep the publisher's own item and hide internal marker.
            var menuResult=new TaskCompletionSource<(bool Hidden,bool Real)>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Menu(object? sender,CoreWebView2ContextMenuRequestedEventArgs e)
            {
                var items=Flatten(e.MenuItems).ToList();
                bool hidden=!items.Any(i=>i.Label.StartsWith("Lino action ",StringComparison.Ordinal));
                var hit=items.Where(i=>i.Label=="Fixture real context action" && i.Kind==CoreWebView2ContextMenuItemKind.Command).ToArray();
                e.Handled=true;
                if(hit.Length==1)e.SelectedCommandId=hit[0].CommandId;
                menuResult.TrySetResult((hidden,hit.Length==1));
            }
            Require(owner.IsActive,"Owner lost foreground before native menu test");
            target.ContextMenuRequested+=Menu;
            try
            {
                await target.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","""{"type":"mousePressed","button":"right","buttons":2,"x":90,"y":90,"clickCount":1}""").WaitAsync(Wait,token);
                await target.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","""{"type":"mouseReleased","button":"right","buttons":0,"x":90,"y":90,"clickCount":1}""").WaitAsync(Wait,token);
                var result=await menuResult.Task.WaitAsync(Wait,token);
                Require(result.Hidden&&result.Real,"Internal marker visible or genuine native context item absent");
            }
            finally{target.ContextMenuRequested-=Menu;}
            await Eventually(async()=>await Eval(target,"document.documentElement.dataset.fixtureContext||''",token)=="yes",token,"Genuine extension context command listener did not execute");
            Pass("ordinary right-click retains genuine extension context entry and hides internal activation marker");

            // Same owned page restriction used in the verified baseline.
            await target.ExecuteScriptAsync("window.addEventListener('contextmenu', e=>e.preventDefault(),true)").WaitAsync(Wait,token);
            await RunClick();
            await Eventually(async()=>await Eval(target,"document.documentElement.dataset.fixtureAction||''",token)=="2",token,"Guarded native activation no longer overcomes preventDefault");
            Pass("real action works when page prevents contextmenu (positive counterpart to baseline failure)");

            var sideMethod=typeof(TabSurface).GetMethod("RunControlledSidePanelAsync",BindingFlags.NonPublic|BindingFlags.Instance)
                ??throw new InvalidOperationException("Static side panel production entry missing");
            var sideTask=(Task<bool>)sideMethod.Invoke(surface,new object[]{owner,space,active,sidePackage})!;
            WebView2? panelView=null;
            await Eventually(()=>{panelView=Walk(panelHost).OfType<WebView2>().SingleOrDefault(v=>v.IsVisible && v.IsEnabled && v.CoreWebView2!=null);return Task.FromResult(panelView!=null);},token,"Static side panel did not appear with authenticated receipt");
            var pc=panelView!.CoreWebView2;
            Require(pc.Profile.ProfilePath==target.Profile.ProfilePath && pc.BrowserProcessId==target.BrowserProcessId &&
                pc.Source=="chrome-extension://"+sidePackage.ExpectedExtensionId+"/panel.html",
                "Side panel native source/runtime/profile mismatch");
            await Eventually(async()=>await Eval(pc,"document.body.dataset.active||''",token)==origin.Url+"action-target" &&
                await Eval(pc,"document.body.dataset.callback||''",token)==origin.Url+"action-target",token,"Static panel promise/callback active target incorrect");
            Require(panelHost.IsVisible && panelView.ActualWidth>200,"Side panel lacks visible usable dedicated host");
            _=surface.FocusSelectedPage(); await Task.Delay(200,token);
            Require(panelView.IsVisible && !sideTask.IsCompleted,"Side panel unexpectedly dismissed when selected webpage regained focus");
            var close=typeof(TabSurface).GetProperty("CloseExtensionPanel",BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public)?.GetValue(surface) as Action;
            Require(close!=null,"Explicit panel close callback absent");close!();
            Require(await sideTask.WaitAsync(Wait,token),"Verified panel action failed after closure");
            Require(!Walk(panelHost).OfType<WebView2>().Any(),"Panel retained native controller after close");
            Pass("actual static side panel uses exact active site in promise and callback queries and closes native controller");
            // Product-side lifecycle helper refuses an environment opened with extension support off.
            var lifecycle=typeof(TabSurface).GetMethod("TryGetExtensionLifecycleTarget",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var apply=typeof(TabSurface).GetMethod("ApplyExtensionInventory",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var otherArgs=new object?[]{other,null};
            Require(lifecycle.Invoke(surface,otherArgs) is false,"Extension-disabled environment incorrectly offered hot activation");
            var actualArgs=new object?[]{space,null};
            Require(lifecycle.Invoke(surface,actualArgs) is true && actualArgs[1]!=null,"Extension-enabled environment did not return exact native lifecycle target");
            var lifecycleProfile=(CoreWebView2Profile)actualArgs[1]!.GetType().GetProperty("Profile")!.GetValue(actualArgs[1])!;
            Require(lifecycleProfile.ProfilePath==target.Profile.ProfilePath,"Lifecycle target profile does not match active Space");
            uint oldPid=target.BrowserProcessId;
            var disabled=await store.ReconcileProfileAsync(lifecycleProfile,new[]{sidePackage.PackageId},token);
            enabled.Remove(action.PackageId); apply.Invoke(surface,new object[]{space,disabled});
            Require(guard.Invoke(surface,new object[]{space,active,action}) is false &&
                target.BrowserProcessId==oldPid && await Eval(target,"document.documentElement.dataset.fixtureAction||''",token)=="2","Hot disabled product still offered action, changed native runtime or reloaded page");
            var restored=await store.ReconcileProfileAsync(lifecycleProfile,new[]{action.PackageId,sidePackage.PackageId},token);
            enabled.Add(action.PackageId);apply.Invoke(surface,new object[]{space,restored});
            Require(guard.Invoke(surface,new object[]{space,active,action}) is true && target.BrowserProcessId==oldPid && await Eval(target,"document.documentElement.dataset.fixtureAction||''",token)=="2","Product hot re-enable did not restore action without reloading existing runtime");
            Pass("product hot lifecycle updates action admission in same PID and refuses restart-only environment");
        }
        finally {panel.Children.Remove(layout);}
        static IEnumerable<CoreWebView2ContextMenuItem> Flatten(IEnumerable<CoreWebView2ContextMenuItem> roots)
        {foreach(var item in roots){yield return item;if(item.Kind==CoreWebView2ContextMenuItemKind.Submenu)foreach(var c in Flatten(item.Children))yield return c;}}
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject node)
    {
        yield return node;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Walk(VisualTreeHelper.GetChild(node,i))) yield return child;
    }
}
