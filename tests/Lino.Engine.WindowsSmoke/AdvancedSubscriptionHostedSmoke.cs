using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static class AdvancedSubscriptionHostedSmoke
{
    internal const string Switch="--hosted-advanced-subscription";
    internal static int Run()
    {
        string? commit=Environment.GetEnvironmentVariable("GITHUB_SHA");
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="WEP-56/Lino-Windows" || Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="workflow_dispatch" || Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
            "WEP-56/Lino-Windows/.github/workflows/windows-remote-subscription.yml@refs/heads/main" || commit is not {Length:40} || commit.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidOperationException("Advanced subscription proof requires its dedicated hosted main workflow.");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Startup+=async (_,_)=>
        {
            int rc=0;try {await CheckAsync(commit);}catch(Exception error){Console.Error.WriteLine(error);rc=1;}finally{app.Shutdown(rc);}
        };return app.Run();
    }
    private static async Task CheckAsync(string commit)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(80));var token=timeout.Token;
        var resources=new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        Application.Current.Resources.MergedDictionaries.Add(resources);
        var directory=Directory.CreateTempSubdirectory("Lino-Advanced-Import-");string database=Path.Combine(directory.FullName,"browser.db");
        string url="https://raw.githubusercontent.com/WEP-56/Lino-Windows/"+commit+"/tests/Lino.Privacy.Checks/remote-advanced-subscription-fixture.txt";
        var ordinary=SavedProxyProfiles.Create("Existing ordinary route","socks5://ordinary-fixture.invalid:1080",[]);
        var sourceId=Guid.NewGuid();var source=new ProxySubscriptionSource(sourceId,"Owned advanced HTTPS source",VaultDpapi.ProtectSubscriptionUrl(url,sourceId));
        ProxySubscriptionSnapshot sources;
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();settings.OnboardingComplete=true;settings.RestoreSession=true;settings.Language="en";settings.SavedProxies=[ordinary];seed.SaveSettings(settings);
            var session=seed.LoadSession();session.Spaces.Single().Preferences[SavedProxyProfiles.Preference]=ordinary.Id.ToString("D");seed.SaveSession(session);
            sources=seed.SaveProxySubscriptionSources(seed.LoadProxySubscriptionSources(),[source]);
        }
        using var profile=new BrowserProfile(database);var store=profile.Store;
        var owner=new MainWindow(profile);owner.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool ownerClosed=false;
        try
        {
            CheckParser(directory.FullName);
            {
                var original=store.LoadManagedProxyNodes();
                foreach(bool save in new[]{false,true})
                {
                    var known=owner.OwnedWindows.Cast<Window>().ToHashSet();
                    var automation=owner.Dispatcher.InvokeAsync(()=>{
                        var manager=owner.OwnedWindows.Cast<Window>().Single(window=>!known.Contains(window)&&window.IsVisible);
                        try
                        {
                            var inner=owner.Dispatcher.InvokeAsync<Task>(async ()=>{
                                var modal=manager.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                                try
                                {
                                    var selection=Find<ComboBox>(modal,"AdvancedImportSource");selection.SelectedIndex=1;
                                    var fetch=Find<Button>(modal,"AdvancedImportFetch");var confirm=Find<Button>(modal,"AdvancedImportConfirm");
                                    if(!fetch.IsEnabled || confirm.IsEnabled || Find<PasswordBox>(modal,"AdvancedImportUrl").IsVisible)
                                        throw new InvalidOperationException("Import exposed saved URL or accepted without explicit fetch.");
                                    Click(fetch);
                                    while(!confirm.IsEnabled){token.ThrowIfCancellationRequested();await Task.Delay(50,token);}
                                    string visible=string.Join("\n",Tree(modal).OfType<TextBlock>().Select(block=>block.Text));
                                    if(visible.Contains("SYNTHETIC_FRAGMENT_NOT_PERSISTED",StringComparison.Ordinal) || visible.Contains("synthetic-test-",StringComparison.Ordinal) ||
                                        !visible.Contains("New protected: 5; duplicate: 1; unsupported: 3",StringComparison.Ordinal))
                                        throw new InvalidOperationException("Advanced preview did not report exact sanitized candidate counts.");
                                    Click(confirm);
                                }
                                finally{if(modal.IsVisible)modal.Close();}
                            },DispatcherPriority.Background);
                            try {Click(Find<Button>(manager,"SavedAdvancedImportRemote"));}
                            finally{if(inner.Status==DispatcherOperationStatus.Pending)inner.Abort();}
                            inner.Task.Unwrap().GetAwaiter().GetResult();
                            if(store.LoadManagedProxyNodes().Revision!=original.Revision || Find<ListBox>(manager,"SavedManagedNodeList").Items.Count!=5)
                                throw new InvalidOperationException("Advanced preview modified durable state or omitted a supported node.");
                            Click(Find<Button>(manager,save?"SavedManagedNodeSave":"SavedManagedNodeCancel"));
                        }
                        finally{if(manager.IsVisible)manager.Close();}
                    },DispatcherPriority.Background);
                    try {owner.OpenSavedManagedProxyNodes(owner);}
                    finally{if(automation.Status==DispatcherOperationStatus.Pending)automation.Abort();}
                    await automation.Task;
                    if(store.LoadManagedProxyNodes().Nodes.Count!=(save?5:0))throw new InvalidOperationException("Advanced import Cancel/Save boundary failed.");
                }
                var catalog=store.LoadManagedProxyNodes();var refreshed=store.LoadProxySubscriptionSources();
                if(!catalog.Nodes.Select(node=>node.Protocol).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"Vless","VMess","Shadowsocks","Trojan","Hysteria2"}) ||
                    refreshed.Revision!=sources.Revision || !refreshed.Sources.SequenceEqual([source]) || !store.LoadSettings().SavedProxies.SequenceEqual([ordinary]) ||
                    SavedProxyProfiles.Resolve(store.LoadSession().Spaces.Single().Preferences,[ordinary])!=ordinary.Endpoint)
                    throw new InvalidOperationException("Advanced import changed the ordinary route or saved source.");
                foreach(var node in catalog.Nodes)
                {
                    using var route=ManagedProtocolRoute.OpenSaved(node);
                    if(route.SavedNodeOrigin!=node || node.Name.Contains("SYNTHETIC",StringComparison.Ordinal))throw new InvalidOperationException("Protected import identity failed.");
                }
                // Refresh the exact same fixture again, never replace credentials
                // for an existing route even when the input provides a new secret.
                using var batch=await RemoteProxySubscription.PreviewAdvancedAsync(url,token);
                var duplicate=AdvancedProxyImportDialog.Protect(batch,catalog.Nodes);
                if(duplicate.Nodes.Count!=0 || duplicate.Duplicate!=6 || duplicate.Unsupported!=3)throw new InvalidOperationException("Repeat refresh replaced a saved credential.");
            }
            owner.Close();ownerClosed=true;profile.Dispose();
            using(var reopened=new BrowserStore(database))
            {
                if(reopened.LoadManagedProxyNodes().Nodes.Count!=5)throw new InvalidOperationException("Protected imported nodes did not reopen.");
                foreach(var node in reopened.LoadManagedProxyNodes().Nodes){using var route=ManagedProtocolRoute.OpenSaved(node);}
            }
            foreach(string file in Directory.GetFiles(directory.FullName))
            {
                string bytes=Encoding.UTF8.GetString(File.ReadAllBytes(file));
                if(bytes.Contains("synthetic-test-",StringComparison.Ordinal) || bytes.Contains("SYNTHETIC_FRAGMENT_NOT_PERSISTED",StringComparison.Ordinal) ||
                    bytes.Contains("11111111-1111-4111-8111-111111111111",StringComparison.Ordinal) || bytes.Contains(url,StringComparison.Ordinal))
                    throw new InvalidOperationException("Synthetic provider or secret text persisted outside protected blobs.");
            }
            Console.WriteLine("PASS actual advanced saved-source HTTPS Fetch, five typed protected nodes, unsupported/duplicate rejected, preview/Cancel no writes, separate Save/DPAPI reopen, repeat refresh additive only and no raw secrets/labels.");
        }
        finally {if(!ownerClosed)owner.Close();profile.Dispose();Application.Current.Resources.MergedDictionaries.Remove(resources);directory.Delete(true);}
    }
    private static void CheckParser(string directory)
    {
        string workspace=Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")??throw new InvalidOperationException("Missing hosted checkout path.");
        string source=Path.Combine(workspace,"tests","Lino.Privacy.Checks","remote-advanced-subscription-fixture.txt");
        using(var file=File.OpenRead(source))using(var batch=AdvancedProxySubscriptionContent.Preview(SavedProxySubscriptionContent.ReadText(file)))
        {
            var parsed=AdvancedProxyImportDialog.Protect(batch,[]);
            if(parsed.Nodes.Count!=5 || parsed.Duplicate!=1 || parsed.Unsupported!=3)throw new InvalidOperationException("Local UTF-8 fixture parser failed.");
        }
        string encoded=Path.Combine(directory,"synthetic-base64.txt");
        File.WriteAllText(encoded,Convert.ToBase64String(File.ReadAllBytes(source)));
        try
        {
            using var file=File.OpenRead(encoded);using var batch=AdvancedProxySubscriptionContent.Preview(SavedProxySubscriptionContent.ReadText(file));
            if(AdvancedProxyImportDialog.Protect(batch,[]).Nodes.Count!=5)throw new InvalidOperationException("Whole-list Base64 file parser failed.");
        }
        finally{File.Delete(encoded);}
        string badUuid="vless://not-a-uuid@fixture.invalid:443?security=tls";
        string exact="vless://11111111-1111-4111-8111-111111111111@fixture.invalid:443";
        string badJson="vmess://"+Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"add\":\"fixture.invalid\",\"port\":443,\"id\":\"22222222-2222-4222-8222-222222222222\",\"tls\":\"tls\",\"aid\":1}"));
        string[] invalid=[badUuid,exact+"?security=tls&security=tls",exact+"?security=tls&type=ws",exact+"?security=reality",exact+"?security=tls&flow=xtls-rprx-vision",
            "trojan://%FF@fixture.invalid:443","trojan://password@fixture.invalid:443?insecure=true","hy2://password@fixture.invalid:443?obfs=salamander",
            "hy2://password@fixture.invalid:443?type=tcp","ss://aes-128-gcm:password@fixture.invalid:8388?plugin=x",badJson];
        using(var batch=AdvancedProxySubscriptionContent.Preview(string.Join("\n",invalid)))
            if(batch.Links.Count!=0 || batch.Unsupported!=invalid.Length)throw new InvalidOperationException("Unsupported or ambiguous advanced options escaped strict parser.");
        string legacy="ss://"+Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:fixture-legacy-secret@legacy.invalid:8388"));
        using(var batch=AdvancedProxySubscriptionContent.Preview(legacy+"\nss://aes-128-gcm:fixture%40secret@plain.invalid:8388"))
            if(AdvancedProxyImportDialog.Protect(batch,[]).Nodes.Count!=2)throw new InvalidOperationException("Supported legacy/SIP002 form failed.");
        Console.WriteLine("PASS local UTF-8 and Base64 file parser, supported legacy SS, and 11 strict negative option/encoding cases.");
    }
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject=>Tree(root).OfType<T>().Single(item=>AutomationProperties.GetAutomationId(item)==id);
    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Tree(child))yield return nested;
    }
}
