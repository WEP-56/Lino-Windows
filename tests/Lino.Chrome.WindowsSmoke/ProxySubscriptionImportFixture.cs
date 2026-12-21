using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

internal static class ProxySubscriptionImportFixture
{
    internal static async Task RunAsync(MainWindow owner)
    {
        using var store=new BrowserStore(":memory:");
        var session=store.LoadSession();
        var space=session.Spaces.Single();
        var settings=store.LoadSettings();
        var existing=SavedProxyProfiles.Create("Current route","http://original-fixture.invalid:8301",[]);
        settings.SavedProxies=[existing];
        store.SaveSettings(settings);
        space.Preferences[SavedProxyProfiles.Preference]=existing.Id.ToString("D");
        store.SaveSession(session);
        int saves=0;
        var picker=typeof(MainWindow).Assembly.GetType("Lino.Windows.Privacy.ProxyProfilePicker",throwOnError:true)!;
        var edit=picker.GetMethod("EditCatalog",BindingFlags.Static|BindingFlags.NonPublic)
            ?? throw new MissingMethodException("Missing actual proxy catalog editor.");
        var payload=Convert.ToBase64String(Encoding.UTF8.GetBytes(
            "socks5h://owned-subscription.invalid:1081#Fixture%20subscription\n"+
            "http://user:synthetic@ignored.invalid:2128\nhttps://link.invalid"));
        Func<IReadOnlyList<SavedProxyProfile>> read=()=>settings.SavedProxies;
        Func<IReadOnlyList<SpaceState>> spaces=()=>session.Spaces;
        Func<IReadOnlyList<SavedHttpProxyChain>> pairs=()=>settings.SavedHttpChains;
        Func<IReadOnlyList<SavedProxyProfile>,IReadOnlyList<SavedHttpProxyChain>,bool> save=(nodes,presets)=>
        {
            saves++;
            settings.SavedProxies=[..nodes];
            settings.SavedHttpChains=[..presets];
            store.SaveSettings(settings);
            return true;
        };

        await SavedProxySourceFixture.RunAsync(owner);
        await RemoteTrialAsync();
        Need(saves==0 && store.LoadSettings().SavedProxies.SequenceEqual([existing]),
            "Canceling remote subscription left no persisted URL or new node.");
        Console.WriteLine("PASS native remote subscription dialog requires explicit fetch, refuses a local address, clears masked token and cancels without Save");
        await TrialAsync(confirmDraft:false,saveCatalog:true);
        Need(saves==0 && store.LoadSettings().SavedProxies.SequenceEqual([existing]),
            "Canceling a subscription preview left no settings write or new node.");
        await TrialAsync(confirmDraft:true,saveCatalog:false);
        Need(saves==0 && store.LoadSettings().SavedProxies.SequenceEqual([existing]),
            "Canceling the catalog after accepting a preview left no settings write.");
        await TrialAsync(confirmDraft:true,saveCatalog:true);
        var stored=store.LoadSettings();
        Need(saves==1 && stored.SavedProxies.Count==2 && stored.SavedHttpChains.Count==0 &&
            stored.SavedProxies.Any(p=>p.Name=="Fixture subscription" && p.Endpoint=="socks5://owned-subscription.invalid:1081") &&
            SavedProxyProfiles.Resolve(store.LoadSession().Spaces.Single().Preferences,stored.SavedProxies)==existing.Endpoint,
            "Explicit Save imported just the supported node and did not change the current Space route.");
        Console.WriteLine("PASS native local subscription preview, cancel boundaries and explicit catalog Save without route activation");

        async Task RemoteTrialAsync()
        {
            var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
            Exception? innerError=null;
            var automate=owner.Dispatcher.InvokeAsync(()=>{
                var outer=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window)&&window.IsVisible);
                try
                {
                    var inspect=owner.Dispatcher.InvokeAsync(()=>{
                        var dialog=outer.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                        try
                        {
                            var url=Find<PasswordBox>(dialog,"RemoteSubscriptionUrl");
                            var fetch=Find<Button>(dialog,"RemoteSubscriptionFetch");
                            var confirm=Find<Button>(dialog,"RemoteSubscriptionConfirm");
                            Need(!fetch.IsEnabled && !confirm.IsEnabled,"Remote input opens without automatic fetch.");
                            url.Password="https://127.0.0.1/path?token=synthetic";
                            Need(fetch.IsEnabled && !confirm.IsEnabled,"Typing a remote URL must not begin fetching or create a draft.");
                            Click(fetch);
                            // Validation rejects this local IP before any network.
                            Need(url.Password.Length==0 && !confirm.IsEnabled && !fetch.IsEnabled && saves==0,
                                "Rejected remote fetch retained a token, wrote settings, or offered a draft.");
                            Click(Descendants(dialog).OfType<Button>().Single(button=>button.IsCancel));
                        }
                        catch(Exception error) {innerError=error;}
                        finally {if(dialog.IsVisible) dialog.Close();}
                    },DispatcherPriority.Background);
                    try {Click(Find<Button>(outer,"ProxyRemoteSubscription"));}
                    finally {if(inspect.Status==DispatcherOperationStatus.Pending) inspect.Abort();}
                    inspect.Task.GetAwaiter().GetResult();
                    if(innerError is not null) throw innerError;
                    Click(Find<Button>(outer,"ProxyCatalogCancel"));
                }
                finally {if(outer.IsVisible) outer.Close();}
            },DispatcherPriority.Background);
            try {edit.Invoke(null,[owner,read,spaces,pairs,save]);}
            finally {if(automate.Status==DispatcherOperationStatus.Pending) automate.Abort();}
            await automate.Task;
        }

        async Task TrialAsync(bool confirmDraft,bool saveCatalog)
        {
            var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
            Exception? innerError=null;
            var automate=owner.Dispatcher.InvokeAsync(()=>
            {
                var outer=owner.OwnedWindows.Cast<Window>().Single(w=>!before.Contains(w) && w.IsVisible);
                try
                {
                    var handle=owner.Dispatcher.InvokeAsync(()=>
                    {
                        var inner=outer.OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
                        try
                        {
                            var mode=Find<CheckBox>(inner,"ProxySubscriptionContent");
                            var input=Find<TextBox>(inner,"ProxyImportInput");
                            var accept=Find<Button>(inner,"ProxyImportConfirm");
                            var preview=Find<Button>(inner,"ProxyImportPreview");
                            mode.IsChecked=true;
                            input.Text="https://not-a-node.invalid:443/path?token=synthetic";
                            Click(preview);
                            Need(!accept.IsEnabled,"A website source URL was offered as a saved endpoint.");
                            input.Text=payload;
                            Need(!accept.IsEnabled,"Entering subscription text immediately offered an unreviewed draft.");
                            Click(preview);
                            Need(accept.IsEnabled && saves==0,"Preview did not offer the supported candidate without saving.");
                            Click(confirmDraft?accept:Find<Button>(inner,"ProxyImportCancel"));
                        }
                        catch(Exception error) {innerError=error;}
                        finally {if(inner.IsVisible) inner.Close();}
                    },DispatcherPriority.Background);
                    try {Click(Find<Button>(outer,"ProxyCatalogImport"));}
                    finally {if(handle.Status==DispatcherOperationStatus.Pending) handle.Abort();}
                    handle.Task.GetAwaiter().GetResult();
                    if(innerError is not null) throw innerError;
                    Need(saves==0,"Adding a subscription preview wrote without Save.");
                    Click(Find<Button>(outer,saveCatalog?"ProxyCatalogSave":"ProxyCatalogCancel"));
                }
                finally {if(outer.IsVisible) outer.Close();}
            },DispatcherPriority.Background);
            try {edit.Invoke(null,[owner,read,spaces,pairs,save]);}
            finally {if(automate.Status==DispatcherOperationStatus.Pending) automate.Abort();}
            await automate.Task;
        }
    }

    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject
    {
        var matches=Descendants(root).OfType<T>().Where(control=>AutomationProperties.GetAutomationId(control)==id);
        return matches.Single();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var nested in Descendants(child)) yield return nested;
    }

    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Need(bool condition,string message) {if(!condition)throw new InvalidOperationException(message);}
}
