using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Scriptlet.WindowsSmoke;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            !Environment.UserInteractive)
        {
            Console.Error.WriteLine("Requires a disposable interactive GitHub-hosted Windows runner.");
            return 78;
        }
        FixtureIsolation.RequireCleanOverrides();
        // The production bundled plan is parsed, not evaluated from a remote
        // site. Only locally mapped fixture.test documents are ever navigated.
        using(var baseline=JsonDocument.Parse(BrowserPrivacy.Default.ScriptletData()??throw new InvalidDataException("Bundled scriptlets unavailable.")))
        {
            var plans=baseline.RootElement.GetProperty("hosts").EnumerateObject().ToArray();
            int hosts=plans.Length;
            int dom=plans.SelectMany(host=>host.Value.EnumerateArray()).Count(row=>row[0].GetString() is "L" or "A");
            Require(dom>20,"Audited bundled DOM rows missing.");
            Require(hosts>100,"Pinned baseline unexpectedly empty.");
            Require(baseline.RootElement.GetProperty("owa").GetBoolean(),"Global fixed document exception lost.");
            Console.WriteLine($"Pinned baseline: {hosts} active literal hosts.");
        }
        foreach(string rejected in new[]{
            "1\tfixture.test\tC\teval\tfalse","1\tfixture.test\tR\tObject.prototype.adsBlocked",
            "1\tfixture.test\tC\tcanRunAds\tnoopFunc","1\t*.fixture.test\tW\t_pop",
            "1\tfixture.test\tD","1\tfixture.test\tW\tconstructor","1\tfixture.test\tC\tadblockcheck\ttrue",
            "1\tco.uk\tC\tcanRunAds\ttrue","1\tmielec.pl\tC\tisAdBlockerEnabled\tfalse",
            "1\tfixture.test\tL\tmodal-open\tbody","1\tfixture.test\tL\tasync-hide\tbody",
            "1\tfixture.test\tA\thref\ta","1\tfixture.test\tA\tsandbox\tiframe",
            "1\tfixture.test\tA\tdata-ad\tdiv","1\tfixture.test\tA\tonclick\ta",
            "1\tfixture.test\tA\tdata-ad\ta[data-ad],body","1\tfixture.test\tL\tasync-hide\thtml:has(body)"
        })
        {
            bool failed=false;
            try{_=ScriptletRules.Read(new StringReader(rejected));}
            catch(InvalidDataException){failed=true;}
            Require(failed,"Invalid data row admitted.");
        }
        string data=string.Join('\n',new[]{
            "1\tfixture.test\tC\tcanRunAds\ttrue",
            "1\tfixture.test\tC\tadBlockDetected\tfalse",
            "1\tfixture.test\tR\tadsBlocked",
            "1\tfixture.test\tW\t_pop",
            "2\tfixture.test\tC\tisAdBlockerEnabled\tfalse",
            "1\tfixture.test\tL\tasync-hide\thtml",
            "1\tfixture.test\tL\ttrack-click\ta",
            "2\tfixture.test\tA\tdata-ad\ta[data-ad]",
            "1\tconflict.fixture.test\tR\tadBlockDetected",
            "15\texcept.fixture.test\tD",
            "15\t/owa/service.svc\tP"
        });
        var typed=ScriptletRules.Read(new StringReader(data));
        BrowserPrivacy policy=BrowserPrivacy.ForScriptletFixture(typed,allowedSites:["allowed.fixture.test"]);
        var root=Directory.CreateTempSubdirectory("Lino-Scriptlet-").FullName;
        var web=Directory.CreateDirectory(Path.Combine(root,"web")).FullName;
        string html= """
            <!doctype html><link rel="icon" href="data:,">
            <script>
                const before = window.canRunAds === true;
                const category = window.isAdBlockerEnabled === false;
                let read=false,write=false,conflict=false;
                try { void window.adsBlocked; } catch(e) { read=e instanceof ReferenceError; }
                try { window._pop=42; } catch(e) { write=e instanceof ReferenceError; }
                try { conflict=window.adBlockDetected===false; } catch(_) {}
                window.canRunAds=false;
                const constant=window.canRunAds===true;
                window.canRunAds='changed type';
                const nativeType=window.canRunAds==='changed type';
                document.title=[before,category,read,write,conflict,constant,nativeType].map(x=>x?'1':'0').join('');
                if (window!==top) parent.postMessage(document.title,location.origin);
            </script>
            """;
        File.WriteAllText(Path.Combine(web,"index.html"),html);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(web,"owa")).FullName,"service.svc"),html);
        File.WriteAllText(Path.Combine(web,"frame.html"),"""
            <!doctype html><link rel="icon" href="data:,"><script>
                addEventListener('message',e=>{if(e.origin===location.origin)document.title='frame:'+e.data;});
            </script><iframe src="index.html"></iframe>
            """);

        File.WriteAllText(Path.Combine(web,"dom.html"),"""
            <!doctype html><html class="async-hide root-keep"><head><link rel="icon" href="data:,"></head><body>
            <a id="target" class="track-click keep" data-ad="ad" data-keep="stay" href="#safe">target</a>
            <span id="unmatched" data-ad="preserve">unmatched</span>
            <script>
                const delay=()=>new Promise(resolve=>setTimeout(resolve,70));
                const snapshot=node=>[!document.documentElement.classList.contains("async-hide"),
                    !node.classList.contains("track-click"),!node.hasAttribute("data-ad"),
                    node.classList.contains("keep")&&document.documentElement.classList.contains("root-keep"),
                    node.getAttribute("data-keep")==="stay"&&node.getAttribute("href")==="#safe",
                    document.getElementById("unmatched").hasAttribute("data-ad")].map(x=>x?"1":"0").join("");
                window.addEventListener("DOMContentLoaded",async()=>{
                    await delay();
                    const original=document.getElementById("target"), initial=snapshot(original);
                    document.documentElement.classList.add("async-hide");
                    original.classList.add("track-click");original.setAttribute("data-ad","again");
                    const added=document.createElement("div");
                    added.innerHTML='<a class="track-click keep" data-ad="late" data-keep="stay" href="#safe">late</a>';
                    document.body.append(added);
                    await delay();
                    document.title="dom:"+initial+":"+snapshot(original)+":"+snapshot(added.firstElementChild)+"@"+location.hostname+location.search;
                    if(window!==top)parent.postMessage(document.title,location.origin);
                },{once:true});
            </script></body></html>
            """);
        File.WriteAllText(Path.Combine(web,"dom-frame.html"),"""
            <!doctype html><link rel="icon" href="data:,"><script>
              addEventListener("message",e=>{if(e.origin===location.origin)document.title="frame:"+e.data;});
            </script><iframe src="dom.html"></iframe>
            """);
        using var surface=new TabSurface{ProfileRoot=Path.Combine(root,"profile"),PrivacyForSpace=_=>policy};
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var window=new Window {Title="Lino scriptlet document-start fixture",Content=surface,Width=620,Height=400};
        window.Loaded+=async (_,_)=>{
            int code=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(100));
                const string space="scriptlets",tab="owned";
                Require(await surface.ShowAsync(space,tab,"about:blank").WaitAsync(deadline.Token),"Initial synthetic controller refused.");
                var core=((Grid)surface.Content).Children.OfType<WebView2>().Single().CoreWebView2;
                foreach(string host in new[]{"fixture.test","child.fixture.test","except.fixture.test",
                    "allowed.fixture.test","conflict.fixture.test","notfixture.test"})
                    core.SetVirtualHostNameToFolderMapping(host,web,CoreWebView2HostResourceAccessKind.DenyCors);
                int unmatched=0;
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested+=(_,e)=>{
                    if(!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri) || uri.Scheme=="data" ||
                        uri.Scheme=="about" || uri.Scheme=="https" && (uri.Host=="fixture.test" ||
                        uri.Host.EndsWith(".fixture.test",StringComparison.Ordinal) || uri.Host=="notfixture.test"))return;
                    unmatched++;
                    e.Response=core.Environment.CreateWebResourceResponse(null,403,"Fixture blocks nonlocal requests","Content-Length: 0\r\n");
                };
                async Task Visit(string host,string path,string title)
                {
                    string url="https://"+host+"/"+path;
                    int query=path.IndexOf('?');
                    if(path.StartsWith("dom",StringComparison.Ordinal))title+="@"+host+(query>=0?path[query..]:"");
                    surface.Navigate(url);
                    while(core.Source!=url||core.DocumentTitle!=title)await Task.Delay(60,deadline.Token);
                    Console.WriteLine($"PASS {host}/{path}: first-inline result {title}.");
                }
                await Visit("fixture.test","index.html","1111111");
                await Visit("child.fixture.test","index.html","1111111");
                await Visit("conflict.fixture.test","index.html","1111011");
                await Visit("except.fixture.test","index.html","0000001");
                await Visit("allowed.fixture.test","index.html","0000001");
                await Visit("notfixture.test","index.html","0000001");
                // Use the same mapped HTML response for this fixed path exception.
                // Map query substring too, exercising the broad conservative URL exemption.
                await Visit("fixture.test","index.html?url=/owa/service.svc","0000001");
                await Visit("fixture.test","frame.html","frame:0000001");
                await Visit("fixture.test","dom.html","dom:111111:111111:111111");
                await Visit("child.fixture.test","dom.html","dom:111111:111111:111111");
                await Visit("except.fixture.test","dom.html","dom:000111:000111:000111");
                await Visit("allowed.fixture.test","dom.html","dom:000111:000111:000111");
                await Visit("notfixture.test","dom.html","dom:000111:000111:000111");
                await Visit("fixture.test","dom.html?url=/owa/service.svc","dom:000111:000111:000111");
                await Visit("fixture.test","dom-frame.html","frame:dom:000111:000111:000111");
                policy=BrowserPrivacy.ForScriptletFixture(typed,blockTrackers:false);
                surface.RefreshScriptletPolicies();
                await Settled(surface,space,deadline.Token);
                await Visit("fixture.test","index.html?trackers=off","1011111");
                await Visit("fixture.test","dom.html?trackers=off","dom:110111:110111:110111");
                policy=BrowserPrivacy.ForScriptletFixture(typed,blockAds:false);
                surface.RefreshScriptletPolicies();
                await Settled(surface,space,deadline.Token);
                Require(core.DocumentTitle=="dom:110111:110111:110111@fixture.test?trackers=off","Changing settings unexpectedly reloaded the current document.");
                await Visit("fixture.test","index.html?master=off","0000001");
                await Visit("fixture.test","dom.html?master=off","dom:000111:000111:000111");
                // Revoke during an asynchronous registration. Only the latest
                // policy may run after the exact obsolete native ID retires.
                policy=BrowserPrivacy.ForScriptletFixture(typed);
                surface.RefreshScriptletPolicies();
                policy=BrowserPrivacy.ForScriptletFixture(typed,blockAds:false);
                surface.RefreshScriptletPolicies();
                await Settled(surface,space,deadline.Token);
                await Visit("fixture.test","index.html?revoked","0000001");
                policy=BrowserPrivacy.ForScriptletFixture(typed);
                surface.RefreshScriptletPolicies();
                await Settled(surface,space,deadline.Token);
                await Visit("fixture.test","index.html?restored","1111111");
                await Visit("fixture.test","dom.html?restored","dom:111111:111111:111111");
                Require(unmatched==0,"Synthetic document attempted a nonlocal resource request.");
                Console.WriteLine("PASS strict allowlist, domain boundaries, conflicting operations, site/user/path/category exceptions, no iframe injection, live policy retirement and document-start semantics. PASS bounded literal DOM removal: initial and reinserted attributes/classes, added subtree, sibling data/navigation preservation, fresh-document exceptions and category/revoke.");
                code=0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);}
            finally{surface.Dispose();window.Close();app.Shutdown(code);}
        };
        return app.Run(window);
    }
    static async Task Settled(TabSurface surface,string space,CancellationToken token)
    {
        while(surface.HasPendingNativeWork(space))await Task.Delay(50,token);
        // The UI dispatcher processes the registration continuation after the
        // raw native task; yield before admitting the next fixture navigation.
        await System.Windows.Threading.Dispatcher.Yield();
    }
    static void Require(bool condition,string message)
    { if(!condition)throw new InvalidOperationException(message); }
}
