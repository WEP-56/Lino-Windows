using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

internal static class SavedProxySourceFixture
{
    internal static async Task RunAsync(MainWindow owner)
    {
        var directory=Directory.CreateTempSubdirectory("Lino-Source-Vault-Fixture-");
        string database=Path.Combine(directory.FullName,"source-fixture.sqlite");
        string token="owned-synthetic-"+Guid.NewGuid().ToString("N");
        string url="https://example.com/subscription?token="+token;
        var route=SavedProxyProfiles.Create("Existing node","http://existing-source-fixture.invalid:8080",[]);
        Func<IReadOnlyList<SavedProxyProfile>> readNodes=()=>[route];
        var assembly=typeof(MainWindow).Assembly;
        var dialogType=assembly.GetType("Lino.Windows.Privacy.SavedProxySubscriptionsDialog",throwOnError:true)!;
        var choose=dialogType.GetMethod("Choose",BindingFlags.Static|BindingFlags.NonPublic)!;
        var dpapi=assembly.GetType("Lino.Windows.Privacy.VaultDpapi",throwOnError:true)!;
        var open=dpapi.GetMethod("OpenSubscriptionUrl",BindingFlags.Static|BindingFlags.NonPublic)!;
        var vaultOpen=dpapi.GetMethod("Open",BindingFlags.Static|BindingFlags.NonPublic)!;
        var vaultProtect=dpapi.GetMethod("Protect",BindingFlags.Static|BindingFlags.NonPublic)!;
        ProxySubscriptionSource source;
        try
        {
            using(var store=new BrowserStore(database))
            {
                await TrialAddAsync(store,saveSource:false);
                Need(store.LoadProxySubscriptionSources().Sources.Count==0,"Cancel after protected source draft wrote settings.");
                await TrialAddAsync(store,saveSource:true);
                source=store.LoadProxySubscriptionSources().Sources.Single();
                Need(source.Name=="Protected fixture" && !source.ProtectedUrl.Contains(token,StringComparison.Ordinal),
                    "Source metadata did not keep the URL protected.");
            }
            // Reopen the exact disposable SQLite database: real DPAPI and
            // ciphertext at rest, not the user's browser database.
            using(var store=new BrowserStore(database))
            {
                var stored=store.LoadProxySubscriptionSources();
                Need(stored.Sources.SequenceEqual([source]),"Protected source did not survive reopening.");
                Need((string?)open.Invoke(null,[source.ProtectedUrl,source.Id])==url,"Exact DPAPI source did not reopen.");
                Need(Reject(()=>open.Invoke(null,[source.ProtectedUrl,Guid.NewGuid()])),"Copied source ciphertext opened for a different ID.");
                byte[] tampered=Convert.FromBase64String(source.ProtectedUrl);
                tampered[tampered.Length/2]^=0x80;
                Need(Reject(()=>open.Invoke(null,[Convert.ToBase64String(tampered),source.Id])),"Tampered source ciphertext opened.");
                Need(Reject(()=>vaultOpen.Invoke(null,[Convert.FromBase64String(source.ProtectedUrl),source.Id,source.Id,true])),
                    "Subscription blob crossed the vault purpose boundary.");
                var protectedVault=(byte[])vaultProtect.Invoke(null,[url,source.Id,source.Id,true])!;
                Need(Reject(()=>open.Invoke(null,[Convert.ToBase64String(protectedVault),source.Id])),
                    "Ordinary vault blob crossed the subscription purpose boundary.");

                var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
                var inspect=owner.Dispatcher.InvokeAsync(()=>{
                    var outer=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window)&&window.IsVisible);
                    try
                    {
                        var list=Find<ListBox>(outer,"SavedSubscriptionList");
                        Need(list.Items.Count==1 && list.SelectedIndex==-1,"Opening sources automatically selected one for refresh.");
                        list.SelectedIndex=0;
                        var refresh=Find<Button>(outer,"SavedSubscriptionRefresh");
                        Need(refresh.IsEnabled,"Explicit refresh not available for the durable source.");
                        var inner=owner.Dispatcher.InvokeAsync(()=>{
                            var modal=outer.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                            try
                            {
                                Need(Find<Button>(modal,"RemoteSubscriptionFetch").IsEnabled &&
                                    !Find<Button>(modal,"RemoteSubscriptionConfirm").IsEnabled &&
                                    !Tree(modal).OfType<PasswordBox>().Any(),
                                    "Saved refresh revealed the URL or offered a draft before Fetch.");
                                Click(Tree(modal).OfType<Button>().Single(button=>button.IsCancel));
                            }
                            finally {if(modal.IsVisible)modal.Close();}
                        },DispatcherPriority.Background);
                        try {Click(refresh);}
                        finally {if(inner.Status==DispatcherOperationStatus.Pending)inner.Abort();}
                        inner.Task.GetAwaiter().GetResult();
                        Click(Find<Button>(outer,"SavedSubscriptionCancel"));
                    }
                    finally {if(outer.IsVisible)outer.Close();}
                },DispatcherPriority.Background);
                object? result=null;
                try {result=choose.Invoke(null,[owner,store,readNodes]);}
                finally {if(inspect.Status==DispatcherOperationStatus.Pending)inspect.Abort();}
                await inspect.Task;
                Need(result is null && store.LoadProxySubscriptionSources().Sources.SequenceEqual([source]) &&
                    readNodes().SequenceEqual([route]),"Canceling a saved refresh changed sources or routes.");
            }
            foreach(var path in Directory.EnumerateFiles(directory.FullName))
            {
                var bytes=await File.ReadAllBytesAsync(path);
                Need(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(token))<0 &&
                    bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(token))<0,
                    "Synthetic subscription token persisted in plaintext in the disposable DB.");
            }
            Console.WriteLine("PASS persisted Windows DPAPI subscription URL, wrong ID/purpose/tamper refusal, native Add/Save/Cancel and refresh cancel, no plaintext or route change");
        }
        finally {directory.Delete(recursive:true);}

        async Task TrialAddAsync(BrowserStore store,bool saveSource)
        {
            var baseline=owner.OwnedWindows.Cast<Window>().ToHashSet();
            var automate=owner.Dispatcher.InvokeAsync(()=>{
                var outer=owner.OwnedWindows.Cast<Window>().Single(window=>!baseline.Contains(window)&&window.IsVisible);
                try
                {
                    var inner=owner.Dispatcher.InvokeAsync(()=>{
                        var editor=outer.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                        try
                        {
                            Find<TextBox>(editor,"SubscriptionSourceName").Text="Protected fixture";
                            Find<PasswordBox>(editor,"SubscriptionSourceUrl").Password=url;
                            Click(Find<Button>(editor,"SubscriptionSourceDraft"));
                        }
                        finally {if(editor.IsVisible)editor.Close();}
                    },DispatcherPriority.Background);
                    try {Click(Find<Button>(outer,"SavedSubscriptionAdd"));}
                    finally {if(inner.Status==DispatcherOperationStatus.Pending)inner.Abort();}
                    inner.Task.GetAwaiter().GetResult();
                    Need(store.LoadProxySubscriptionSources().Sources.Count==0 &&
                        !Find<Button>(outer,"SavedSubscriptionRefresh").IsEnabled,
                        "Unsaved source draft became visible to persistent refresh.");
                    Click(Find<Button>(outer,saveSource?"SavedSubscriptionSave":"SavedSubscriptionCancel"));
                }
                finally {if(outer.IsVisible)outer.Close();}
            },DispatcherPriority.Background);
            try {choose.Invoke(null,[owner,store,readNodes]);}
            finally {if(automate.Status==DispatcherOperationStatus.Pending)automate.Abort();}
            await automate.Task;
        }
    }

    private static bool Reject(Action action)
    {
        try {action();return false;}
        catch(TargetInvocationException error) when(error.InnerException is CryptographicException or FormatException or ArgumentException){return true;}
    }
    private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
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
