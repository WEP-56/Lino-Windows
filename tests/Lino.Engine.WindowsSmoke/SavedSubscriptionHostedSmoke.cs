using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

// Exact public fixture at the checkout SHA. This is a true saved-source
// Refresh button, Fetch button, protected URL open and ordinary catalog Save.
// Runs only on the explicitly dispatched hosted acceptance runner.
internal static class SavedSubscriptionHostedSmoke
{
    internal const string Switch="--hosted-saved-subscription";
    internal static int Run()
    {
        string? commit=Environment.GetEnvironmentVariable("GITHUB_SHA");
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="WEP-56/Lino-Windows" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="workflow_dispatch" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")!=
                "WEP-56/Lino-Windows/.github/workflows/windows-remote-subscription.yml@refs/heads/main" ||
            commit is not {Length:40} || commit.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidOperationException("Saved-source HTTPS proof requires its dedicated hosted main workflow.");
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            int rc=0;
            try {await CheckAsync(commit);}
            catch(Exception error){Console.Error.WriteLine(error);rc=1;}
            finally {app.Shutdown(rc);}
        };
        return app.Run();
    }

    private static async Task CheckAsync(string commit)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token=timeout.Token;
        var resources=new ResourceDictionary
        {Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")};
        Application.Current.Resources.MergedDictionaries.Add(resources);
        using var profile=new BrowserProfile(":memory:",new BrowserSettings {OnboardingComplete=true,Language="en"});
        var store=profile.Store;
        var settings=profile.Settings;
        var space=profile.Session.Spaces.Single();
        var route=SavedProxyProfiles.Create("Existing fixture route","https://owned-subscription-fixture.invalid:443",[]);
        settings.SavedProxies=[route];
        store.SaveSettings(settings);
        space.Preferences[SavedProxyProfiles.Preference]=route.Id.ToString("D");
        store.SaveSession(profile.Session);
        string url="https://raw.githubusercontent.com/WEP-56/Lino-Windows/"+commit+
            "/tests/Lino.Privacy.Checks/remote-subscription-fixture.txt";
        var id=Guid.NewGuid();
        var source=new ProxySubscriptionSource(id,"Owned saved HTTPS fixture",VaultDpapi.ProtectSubscriptionUrl(url,id));
        var saved=store.SaveProxySubscriptionSources(store.LoadProxySubscriptionSources(),[source]);
        var owner=new MainWindow(profile);
        owner.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        try
        {
            var baseline=owner.OwnedWindows.Cast<Window>().ToHashSet();
            var automate=owner.Dispatcher.InvokeAsync(()=>{
                var outer=owner.OwnedWindows.Cast<Window>().Single(window=>!baseline.Contains(window)&&window.IsVisible);
                try
                {
                    var list=Find<ListBox>(outer,"SavedSubscriptionList");
                    if(list.SelectedIndex!=-1)throw new InvalidOperationException("Refresh was selected without user input.");
                    list.SelectedIndex=0;
                    var inner=owner.Dispatcher.InvokeAsync<Task>(async ()=>{
                        var modal=outer.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                        try
                        {
                            var fetch=Find<Button>(modal,"RemoteSubscriptionFetch");
                            var confirm=Find<Button>(modal,"RemoteSubscriptionConfirm");
                            if(confirm.IsEnabled || !fetch.IsEnabled || Tree(modal).OfType<PasswordBox>().Any())
                                throw new InvalidOperationException("Saved-source refresh exposed the URL or accepted without fetch.");
                            Click(fetch);
                            while(!confirm.IsEnabled)
                            {
                                token.ThrowIfCancellationRequested();
                                await Task.Delay(50,token);
                            }
                            Click(confirm);
                        }
                        finally {if(modal.IsVisible)modal.Close();}
                    },DispatcherPriority.Background);
                    try {Click(Find<Button>(outer,"SavedSubscriptionRefresh"));}
                    finally {if(inner.Status==DispatcherOperationStatus.Pending)inner.Abort();}
                    inner.Task.Unwrap().GetAwaiter().GetResult();
                }
                finally {if(outer.IsVisible)outer.Close();}
            },DispatcherPriority.Background);
            IReadOnlyList<SavedProxyProfile>? preview=null;
            try {preview=SavedProxySubscriptionsDialog.Choose(owner,store,()=>settings.SavedProxies);}
            finally {if(automate.Status==DispatcherOperationStatus.Pending)automate.Abort();}
            await automate.Task;
            if(preview is not {Count:1} || preview[0].Name!=preview[0].Endpoint ||
                preview[0].Endpoint!="socks5://owned-subscription-fixture.invalid:1080" ||
                !store.LoadSettings().SavedProxies.SequenceEqual([route]) ||
                !store.LoadProxySubscriptionSources().Sources.SequenceEqual([source]))
                throw new InvalidOperationException("Saved-source refresh did not return exactly one sanitized uncommitted node.");
            Console.WriteLine("PASS actual saved protected source Refresh and explicit HTTPS Fetch returned one uncommitted sanitized node.");

            int saves=0;
            foreach(bool commitDraft in new[]{false,true})
            {
                var known=owner.OwnedWindows.Cast<Window>().ToHashSet();
                var act=owner.Dispatcher.InvokeAsync(()=>{
                    var catalog=owner.OwnedWindows.Cast<Window>().Single(window=>!known.Contains(window)&&window.IsVisible);
                    try
                    {
                        if(!store.LoadSettings().SavedProxies.SequenceEqual([route]))
                            throw new InvalidOperationException("Opening a refreshed proxy draft wrote without explicit Save.");
                        Click(Find<Button>(catalog,commitDraft?"ProxyCatalogSave":"ProxyCatalogCancel"));
                    }
                    finally {if(catalog.IsVisible)catalog.Close();}
                },DispatcherPriority.Background);
                try
                {
                    ProxyProfilePicker.EditCatalogWithPreview(owner,()=>settings.SavedProxies,()=>profile.Session.Spaces,
                        ()=>settings.SavedHttpChains,(nodes,pairs)=>{
                            saves++;
                            settings.SavedProxies=[..nodes];
                            settings.SavedHttpChains=[..pairs];
                            store.SaveSettings(settings);
                            return true;
                        },preview);
                }
                finally {if(act.Status==DispatcherOperationStatus.Pending)act.Abort();}
                await act.Task;
                if(saves!=(commitDraft?1:0)) throw new InvalidOperationException("Catalog Cancel/Save boundary failed.");
            }
            var stored=store.LoadSettings();
            var reloaded=store.LoadProxySubscriptionSources();
            if(stored.SavedProxies.Count!=2 || !stored.SavedProxies.Contains(route) || !stored.SavedProxies.Contains(preview[0]) ||
                SavedProxyProfiles.Resolve(store.LoadSession().Spaces.Single().Preferences,stored.SavedProxies)!=route.Endpoint ||
                reloaded.Revision!=saved.Revision || !reloaded.Sources.SequenceEqual([source]))
                throw new InvalidOperationException("Additive refresh changed an existing node, selected route or source record.");
            Console.WriteLine("PASS actual refreshed draft Cancel no write, separate Save added one node while preserving old route and protected source.");
        }
        finally {owner.Close();Application.Current.Resources.MergedDictionaries.Remove(resources);}
    }

    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject=>
        Tree(root).OfType<T>().Single(item=>AutomationProperties.GetAutomationId(item)==id);
    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var nested in Tree(child))yield return nested;
    }
}
