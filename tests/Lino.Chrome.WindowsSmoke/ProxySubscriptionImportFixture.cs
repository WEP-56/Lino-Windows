using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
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
                    try {AssertCatalog(outer,[(existing.Name,existing.Endpoint)]);ClickCatalogCommand(outer,"ProxyRemoteSubscription");}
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
                    try {AssertCatalog(outer,[(existing.Name,existing.Endpoint)]);ClickCatalogCommand(outer,"ProxyCatalogImport");}
                    finally {if(handle.Status==DispatcherOperationStatus.Pending) handle.Abort();}
                    handle.Task.GetAwaiter().GetResult();
                    if(innerError is not null) throw innerError;
                    Need(saves==0,"Adding a subscription preview wrote without Save.");
                    AssertCatalog(outer,confirmDraft?[(existing.Name,existing.Endpoint),("Fixture subscription","socks5://owned-subscription.invalid:1081")]:[(existing.Name,existing.Endpoint)]);
                    Click(Find<Button>(outer,saveCatalog?"ProxyCatalogSave":"ProxyCatalogCancel"));
                }
                finally {if(outer.IsVisible) outer.Close();}
            },DispatcherPriority.Background);
            try {edit.Invoke(null,[owner,read,spaces,pairs,save]);}
            finally {if(automate.Status==DispatcherOperationStatus.Pending) automate.Abort();}
            await automate.Task;
        }
    }

    internal static void AssertCatalog(DependencyObject root,IReadOnlyList<(string Name,string Endpoint)> expected)
    {
        var list=Find<ListBox>(root,"ProxyCatalogList");
        Need(list.IsVisible&&list.IsEnabled,"Proxy catalog must render a real visible, enabled node list instead of a selector.");
        Need(list.Items.Count==expected.Count,"Proxy catalog list exposes the wrong draft count (including any synthetic route choices).");
        var found=new List<(string,string)>();
        foreach(var item in list.Items)
        {
            list.ScrollIntoView(item);
            list.UpdateLayout();
            var row=list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem
                ?? throw new InvalidOperationException("Proxy list row was not realized.");
            var texts=VisualDescendants(row).OfType<TextBlock>().Select(text=>text.Text).ToArray();
            var match=expected.SingleOrDefault(node=>texts.Contains(node.Name)&&texts.Contains(node.Endpoint));
            Need(match.Name is not null,"Proxy node row did not display its exact saved name and endpoint.");
            Need(row.ActualHeight<=48,"Proxy catalog rows must be compact even with two lines.");
            found.Add(match);
        }
        Need(found.Count==expected.Count&&found.Distinct().Count()==expected.Count,"Proxy node rows did not exactly match the catalog.");
        var import=Find<Button>(root,"ProxyCatalogAdd");
        Need(import.IsVisible&&import.IsEnabled&&import.ActualHeight<=36&&import.ActualWidth<=160&&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(import)),
            "Proxy add menu must remain a compact, accessible real action.");
        Need(list.ContextMenu?.Items.OfType<MenuItem>().Count()>=2,"Proxy rows lost their edit/remove context menu.");
    }

    internal static void ClickCatalogCommand(DependencyObject root,string id)
    {
        var add=Find<Button>(root,"ProxyCatalogAdd");
        Click(add);
        var menu=add.ContextMenu ?? throw new InvalidOperationException("Proxy Add has no native context menu.");
        try
        {
            Need(menu.IsOpen&&menu.PlacementTarget==add,"Clicking Add did not open its anchored native context menu.");
            var items=menu.Items.OfType<MenuItem>().ToArray();
            Need(items.Length==3&&items.Any(item=>Equals(item.Header,"New node")||Equals(item.Header,"\u65b0\u5efa\u8282\u70b9"))&&
                items.Count(item=>AutomationProperties.GetAutomationId(item)=="ProxyCatalogImport")==1&&
                items.Count(item=>AutomationProperties.GetAutomationId(item)=="ProxyRemoteSubscription")==1,
                "The Add menu must expose exactly New, Bulk import and Fetch subscription commands.");
            var choice=items.Single(item=>AutomationProperties.GetAutomationId(item)==id);
            Need(choice.IsEnabled&&choice.Visibility==Visibility.Visible,"The selected catalog command is inaccessible.");
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        finally {menu.IsOpen=false;}
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        yield return root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in VisualDescendants(VisualTreeHelper.GetChild(root,i)))yield return child;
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
