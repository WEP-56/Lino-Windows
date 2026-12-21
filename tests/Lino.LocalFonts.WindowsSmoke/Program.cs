using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.PasswordAutofill.WindowsSmoke;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

internal static class Program
{
    const string Host="lino-font-probe.invalid", Origin="https://"+Host, PageUrl=Origin+"/index.html";
    [STAThread]
    static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            !Environment.UserInteractive || HasOverrides())
        {
            Console.WriteLine("UNSUPPORTED: disposable hosted runtime without overrides required.");
            return 78;
        }
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var panel=new Grid();
        var window=new Window { Title="Lino local font permission fixture",Width=540,Height=350,Content=panel,Topmost=true };
        window.Loaded+=async (_,_)=>{
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(100));
            int result=1;
            try { await RunAsync(window,panel,deadline.Token);result=0; }
            catch (FixtureUnsupported error) { Console.WriteLine("UNSUPPORTED: "+error.Message);result=78; }
            catch (FixtureFailure error) { Console.Error.WriteLine("FAIL: "+error.Message); }
            catch (Exception error) { Console.Error.WriteLine($"FAIL: {error.GetType().Name} (0x{error.HResult:X8})"); }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }

    static async Task RunAsync(Window window,Grid panel,CancellationToken token)
    {
        var directory=Directory.CreateTempSubdirectory("Lino-FontPermission-");
        var files=Directory.CreateDirectory(Path.Combine(directory.FullName,"Origin"));
        File.WriteAllText(Path.Combine(files.FullName,"index.html"),"""
            <!doctype html><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'">
            <button id="ask" autofocus>Request local font access</button>
            <script>
            globalThis.result = "ready";
            document.querySelector("#ask").addEventListener("click",async event => {
              if (!event.isTrusted || !navigator.userActivation.isActive) { result="untrusted"; return; }
              if (!globalThis.queryLocalFonts) { result="unavailable"; return; }
              try {
                const entries=await globalThis.queryLocalFonts();
                // Chromium's FontAccess::DidGetEnumerationResponse resolves
                // an empty list for kPermissionDenied; it need not reject.
                // Do not read, log or expose any entry's font names.
                result=Array.isArray(entries)&&entries.length===0?"denied":"granted";
              } catch (err) {
                result = err.name === "NotAllowedError" ? "denied" : "rejected";
              }
            });
            </script>
            """);
        var a=new SpaceState { Name="A" };
        var b=new SpaceState { Name="B" };
        string aId=a.Id.ToString(),bId=b.Id.ToString();
        var prefs=new Dictionary<string,Dictionary<string,string>> { [aId]=a.Preferences,[bId]=b.Preferences };
        using var surface=new TabSurface {
            ProfileRoot=Path.Combine(directory.FullName,"Profiles"),
            DenyLocalFontAccessForSpace=id=>LocalFontPolicy.IsEnabled(prefs[id])
        };
        panel.Children.Add(surface);
        try
        {
            var aSeed=await OpenAsync(aId,"a-seed");
            var bSeed=await OpenAsync(bId,"b-seed");
            foreach (var core in new[]{aSeed,bSeed})
            {
                await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.LocalFonts,Origin,CoreWebView2PermissionState.Allow).WaitAsync(token);
                await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Geolocation,Origin,CoreWebView2PermissionState.Deny).WaitAsync(token);
                Require(await HasLocalFontGrant(core),"Fixture did not seed the native local-font grant.");
            }

            // The setting's real save path persists the same dictionary and restarts.
            surface.CloseTab("a-seed");
            a.Preferences[LocalFontPolicy.Preference]="true";
            var db=Path.Combine(directory.FullName,"Synthetic.sqlite");
            using (var store=new BrowserStore(db))
            {
                var state=store.LoadSession(); state.Spaces=[a,b]; state.SelectedSpaceId=a.Id;
                store.SaveSession(state);
                var loaded=store.LoadSession().Spaces.ToDictionary(s=>s.Id.ToString(),s=>s.Preferences);
                Require(LocalFontPolicy.IsEnabled(loaded[aId])&&!LocalFontPolicy.IsEnabled(loaded[bId]),"Preference failed to round-trip independently.");
                prefs=loaded;
            }
            var guarded=await OpenAsync(aId,"guarded");
            Require(!await HasLocalFontGrant(guarded),"A retained an old saved Allow despite guard.");
            Require(await HasLocalFontGrant(bSeed),"Guard changed the other Space.");
            var rows=await guarded.Profile.GetNonDefaultPermissionSettingsAsync().WaitAsync(token);
            Require(rows.Any(row=>row.PermissionKind==CoreWebView2PermissionKind.Geolocation&&row.PermissionState==CoreWebView2PermissionState.Deny),
                "Unrelated permission was changed.");

            int observed=0;
            guarded.PermissionRequested+=(_,args)=>{
                if (args.PermissionKind==CoreWebView2PermissionKind.LocalFonts &&
                    args.State==CoreWebView2PermissionState.Deny && !args.SavesInProfile) observed++;
            };
            guarded.SetVirtualHostNameToFolderMapping(Host,files.FullName,CoreWebView2HostResourceAccessKind.Deny);
            guarded.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            guarded.WebResourceRequested+=(_,args)=>{
                if(args.Request.Uri!=PageUrl)
                    args.Response=guarded.Environment.CreateWebResourceResponse(new MemoryStream(),403,"Forbidden","");
            };
            surface.Navigate(PageUrl);
            await WaitResultAsync("ready");
            if (await ScriptAsync("typeof globalThis.queryLocalFonts")== "undefined")
                throw new FixtureUnsupported("native Local Font Access API unavailable");
            var hwnd=new WindowInteropHelper(window).Handle;
            window.Activate();
            if (!surface.FocusSelectedPage() || !OwnedDesktop.IsForeground(hwnd))
                throw new FixtureUnsupported("fixture focus unavailable");
            _=await ScriptAsync("document.querySelector('#ask').focus(); null");
            if (await ScriptAsync("document.hasFocus() && document.activeElement.id === 'ask'")!="true")
                throw new FixtureUnsupported("owned page button did not gain focus");
            // Actual trusted native input, not a scripted click.
            OwnedDesktop.Tap(hwnd,0x0D);
            await WaitResultAsync("denied");
            Require(observed>0,"Denial did not traverse the production native PermissionRequested handler.");
            Require(!(await guarded.Profile.GetNonDefaultPermissionSettingsAsync().WaitAsync(token)).Any(row=>
                row.PermissionKind==CoreWebView2PermissionKind.LocalFonts && row.PermissionState==CoreWebView2PermissionState.Deny),
                "Guard persisted a fresh deny grant.");
            Require(await HasLocalFontGrant(bSeed),"Native denial changed another Space.");
            Console.WriteLine("PASS: persisted opt-in, old grant reset, trusted native request denied without a new saved grant, other Space and unrelated permission unchanged.");

            async Task<string?> ScriptAsync(string script)
            {
                string json=await guarded.ExecuteScriptAsync(script).WaitAsync(token);
                using var doc=JsonDocument.Parse(json);
                return doc.RootElement.ValueKind==JsonValueKind.String?doc.RootElement.GetString():doc.RootElement.GetRawText();
            }
            async Task WaitResultAsync(string expected)
            {
                using var per=CancellationTokenSource.CreateLinkedTokenSource(token);
                per.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    while(true)
                    {
                        await Task.Delay(80,per.Token);
                        if(guarded.Source!=PageUrl)continue;
                        string? actual=await ScriptAsync("globalThis.result");
                        if(actual==expected)return;
                        if(actual is "untrusted" or "unavailable")throw new FixtureUnsupported("native trusted font API input unavailable");
                        if(actual is "granted" or "rejected")throw new FixtureFailure("Native font permission did not deny as expected.");
                    }
                }
                catch(OperationCanceledException) when(!token.IsCancellationRequested)
                {
                    throw new FixtureFailure("Timed out waiting for native local-font request result.");
                }
            }
        }
        finally { panel.Children.Remove(surface); }

        async Task<CoreWebView2> OpenAsync(string space,string tab)
        {
            Require(await surface.ShowAsync(space,tab,null).WaitAsync(token),"Renderer admission failed.");
            var view=((Grid)surface.Content).Children.OfType<WebView2>().Single(v=>v.IsVisible);
            var core=view.CoreWebView2??throw new FixtureFailure("Expected native controller.");
            Require(core.BrowserProcessId>0&&!core.Profile.IsInPrivateModeEnabled,"Unexpected native profile.");
            return core;
        }
        async Task<bool> HasLocalFontGrant(CoreWebView2 core)=>(await core.Profile.GetNonDefaultPermissionSettingsAsync().WaitAsync(token)).Any(row=>
            row.PermissionKind==CoreWebView2PermissionKind.LocalFonts && row.PermissionState==CoreWebView2PermissionState.Allow);
    }

    static bool HasOverrides()
    {
        foreach(string name in new[]{"USER_DATA_FOLDER","ADDITIONAL_BROWSER_ARGUMENTS","BROWSER_EXECUTABLE_FOLDER"})
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_"+name)))return true;
        string app=Path.GetFileName(Environment.ProcessPath)??"";
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            foreach(string name in new[]{"UserDataFolder","AdditionalBrowserArguments","BrowserExecutableFolder"})
            {
                using var key=registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\"+name);
                if(key?.GetValue(app)!=null||key?.GetValue("*")!=null)return true;
            }
        }
        return false;
    }

    static void Require(bool ok,string description) { if(!ok) throw new FixtureFailure(description); }
    sealed class FixtureFailure(string message):Exception(message);
}
