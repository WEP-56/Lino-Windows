using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr ChildWindowFromPointEx(IntPtr parent, System.Drawing.Point point, uint flags);

    static async Task ActionOnlyFixture(System.Windows.Controls.Grid panel,Window window,string root,
        ControlledExtensionStore store,InstalledControlledExtension package,Origin origin,CancellationToken token)
    {
        string space=Guid.NewGuid().ToString("N"),tab="action";
        using var surface=new TabSurface {
            ProfileRoot=System.IO.Path.Combine(root,"action-profiles"),
            ControlledExtensions=store,UserExtensionsEnabledForSpace=id=>id==space,
            ProxyForSpace=_=>"http://127.0.0.1:1"
        };
        panel.Children.Add(surface);
        try {
            Require(await surface.ShowAsync(space,tab,null).WaitAsync(Wait,token),"Action-only admission refused");
            var view=((System.Windows.Controls.Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible);
            await SeedLegacyWorker(panel, view.CoreWebView2, root, package, token);
            await store.ReconcileProfileAsync(view.CoreWebView2.Profile,true,token);
            await Navigate(view.CoreWebView2,origin.Url+"action-target",token);
            await VerifyAction(surface,window,space,tab,package,view.CoreWebView2,token);
        }
        finally { panel.Children.Remove(surface); }
    }

    static async Task SeedLegacyWorker(System.Windows.Controls.Grid panel, CoreWebView2 target, string root,
        InstalledControlledExtension package, CancellationToken token)
    {
        // Reproduce a real pre-command profile, including Chromium's persisted
        // service worker and a storage value that must survive re-registration.
        var render = typeof(ControlledExtensionShim).GetMethod("RenderWorker",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        string legacy = (string)render.Invoke(null, new object[] { ControlledExtensionShim.Marker(package.AdaptedFolder), false })!;
        File.WriteAllText(Path.Combine(package.AdaptedFolder, "lino-controlled-action.js"), legacy);
        var seed = new WebView2();
        panel.Children.Add(seed);
        await seed.EnsureCoreWebView2Async(target.Environment);
        var core = seed.CoreWebView2;
        try
        {
            var ext = await core.Profile.AddBrowserExtensionAsync(package.AdaptedFolder);
            await Navigate(core, "chrome-extension://" + ext.Id + "/options-modern.html", token);
            await core.ExecuteScriptAsync("chrome.storage.local.set({linoUpgradeProbe:'retained'})");
            string profilePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(core.Profile.ProfilePath)).ToUpperInvariant();
            var folder = Directory.CreateDirectory(Path.Combine(root, "controlled-store", "bindings")).FullName;
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(profilePath));
            File.WriteAllText(Path.Combine(folder, Convert.ToHexString(hash).ToLowerInvariant() + ".json"),
                JsonSerializer.Serialize(new { ProfilePath = profilePath, NativeId = ext.Id, OriginalSha256 = package.Sha256, package.AdaptedSha256 }));
            await Task.Delay(700, token);
        }
        finally { await CloseView(panel, seed, false, token); }
    }

    static async Task VerifyAction(TabSurface surface,Window owner,string space,string tab,
        InstalledControlledExtension package,CoreWebView2 page,CancellationToken token)
    {
        // Exact internal production entry, not a test bypass.
        var method=typeof(TabSurface).GetMethod("RunControlledActionAsync",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
            ??throw new InvalidOperationException("Production action entry absent");
        var can=typeof(TabSurface).GetMethod("CanOpenControlledExtension",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
            ??throw new InvalidOperationException("Production action guard absent");
        await Eventually(()=>Task.FromResult(can.Invoke(surface,new object[]{space,tab,package}) is true),
            token,"Local page does not meet actual action guard");
        typeof(TabSurface).GetProperty("ControlledExtensionDiagnostic",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(surface,(Action<string>)(s=>Console.WriteLine("Action stage: "+s)));
        owner.Activate();
        await Eventually(()=>Task.FromResult(owner.IsActive),token,"Could not activate owned test window; action requires real foreground");
        string? requested = null;
        typeof(TabSurface).GetProperty("OpenExtensionTab", System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
            .SetValue(surface, (Action<string>)(url => requested = url));
        var action=(Task<bool>)method.Invoke(surface,new object?[]{owner,space,tab,package,null})!;
        var sw=Stopwatch.StartNew();
        WebView2? verifiedPanel=null;
        while(!action.IsCompleted && sw.Elapsed<Wait)
        {
            token.ThrowIfCancellationRequested();
            var view=Descendants(surface).OfType<WebView2>().SingleOrDefault(v => v.IsVisible && v.CoreWebView2 != page);
            if(view is { IsEnabled:true,CoreWebView2:not null })
            {
                Require(view.CoreWebView2.Source=="chrome-extension://"+package.ExpectedExtensionId+"/"+package.PopupPath,
                    "Unexpected actual popup document");
                Require(view.CoreWebView2.Profile.ProfileName==page.Profile.ProfileName &&
                    view.CoreWebView2.BrowserProcessId==page.BrowserProcessId,
                    "Popup did not inherit current profile/process");
                verifiedPanel=view;
                Require(Window.GetWindow(view)==owner,"Popup is not embedded in the browser");
                await Eventually(async () => await Eval(view.CoreWebView2,
                    "String(!!document.querySelector('.footer-link-btn'))",token)=="true",token,"Missing popup settings button");
                var point = owner.PointFromScreen(view.PointToScreen(new Point(25,25)));
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(owner);
                var hit = ChildWindowFromPointEx(new System.Windows.Interop.WindowInteropHelper(owner).Handle,
                    new System.Drawing.Point((int)(point.X*dpi.DpiScaleX),(int)(point.Y*dpi.DpiScaleY)),1);
                Require(hit == view.Handle, "The webpage obscures the embedded popup");
                await view.CoreWebView2.ExecuteScriptAsync("document.querySelector('.footer-link-btn').click()");
                break;
            }
            await Task.Delay(75,token);
        }
        bool accepted=await action.WaitAsync(Wait,token);
        Require(verifiedPanel!=null&&accepted,"Real native action receipt/popup verification did not complete");
        Require(requested == "chrome-extension://" + package.ExpectedExtensionId + "/options.html", "Options request not routed");
        Require(await surface.ShowAsync(space,"options",requested).WaitAsync(Wait,token),"Options tab refused");
        var options=Descendants(surface).OfType<WebView2>().Single(v=>v.IsVisible).CoreWebView2;
        await Eventually(()=>Task.FromResult(options.Source.StartsWith("chrome-extension://" + package.ExpectedExtensionId + "/options",StringComparison.Ordinal)),token,"No options document");
        Require(options.Profile.ProfilePath==page.Profile.ProfilePath && options.BrowserProcessId==page.BrowserProcessId,"Options profile mismatch");
        await Eventually(async () => (await Eval(options,"document.body.innerText",token)).Length > 100,token,"Options UI did not render");
        if (tab == "action")
        {
            await options.ExecuteScriptAsync("chrome.storage.local.get('linoUpgradeProbe').then(v=>window.probe=v.linoUpgradeProbe)");
            await Eventually(async () => await Eval(options, "window.probe || ''", token) == "retained", token, "Extension storage lost");
            Pass("legacy profile retained extension-local storage");
        }
        Require(!Descendants(surface).OfType<WebView2>().Any(v=>ReferenceEquals(v,verifiedPanel)),
            "Panel not released after opening options");
        Require(await surface.ShowAsync(space,tab,null).WaitAsync(Wait,token),"Could not return to origin tab");
        var toggle=(Task<bool>)method.Invoke(surface,new object[]{owner,space,tab,package,package.Commands["Alt+A"]})!;
        Require(await toggle.WaitAsync(Wait,token), "Extension content script did not acknowledge translation shortcut");
        Pass("manifest shortcut reached the registered worker listener without opening the panel");
        string original=page.Source;
        surface.Navigate(requested!);
        Require(page.Source==original,"Ordinary tab allowed extension navigation");
        Pass("product actual native action dispatch, embedded popup and same-profile options tab");
        Console.WriteLine("BOUNDARY: popup receipt proves action target, not arbitrary third-party API compatibility or real translation.");
        static IEnumerable<DependencyObject> Descendants(DependencyObject item)
        {
            yield return item;
            for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(item);i++)
                foreach(var child in Descendants(System.Windows.Media.VisualTreeHelper.GetChild(item,i))) yield return child;
        }
    }
}
