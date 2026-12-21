using System.IO;
using System.Security.Cryptography;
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

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    private static async Task CheckSavedManagedNodeCatalogAsync(MainWindow owner)
    {
        var directory=Directory.CreateTempSubdirectory("Lino-Protected-Nodes-Fixture-");
        string database=Path.Combine(directory.FullName,"managed-node-fixture.sqlite");
        string synthetic=Guid.NewGuid().ToString("D");
        SavedManagedProxyNode node;
        try
        {
            using(var store=new BrowserStore(database))
            {
                await AddTrialAsync(store,save:false);
                Require(store.LoadManagedProxyNodes().Nodes.Count==0,"Canceling protected node draft did not leave the store empty");
                await AddTrialAsync(store,save:true);
                node=store.LoadManagedProxyNodes().Nodes.Single();
                Require(node.Name=="Owned protected fixture" && node.Protocol=="Vless" &&
                    node.Endpoint=="https://127.0.0.1:18224" && !node.ProtectedPayload.Contains(synthetic,StringComparison.Ordinal),
                    "Explicit Save did not store exclusively protected data and exact public metadata");
            }
            using(var store=new BrowserStore(database))
            {
                var loaded=store.LoadManagedProxyNodes().Nodes;
                Require(loaded.SequenceEqual([node]),"Protected node did not survive SQLite reopen");
                NeedCryptoFailure(()=>ManagedProtocolRoute.OpenSaved(node with {Id=Guid.NewGuid()}));
                NeedCryptoFailure(()=>ManagedProtocolRoute.OpenSaved(node with {Endpoint="https://127.0.0.1:18225"}));
                NeedCryptoFailure(()=>ManagedProtocolRoute.OpenSaved(node with {TlsServerName="different.invalid"}));
                byte[] changed=Convert.FromBase64String(node.ProtectedPayload);
                changed[changed.Length/2]^=1;
                NeedCryptoFailure(()=>ManagedProtocolRoute.OpenSaved(node with {ProtectedPayload=Convert.ToBase64String(changed)}));
                try
                {
                    _=VaultDpapi.OpenSubscriptionUrl(node.ProtectedPayload,node.Id);
                    throw new InvalidOperationException("Advanced node ciphertext crossed into subscription purpose.");
                }
                catch(CryptographicException) {}

                var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
                var chooseInspect=owner.Dispatcher.InvokeAsync(()=>{
                    var dialog=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window)&&window.IsVisible);
                    try
                    {
                        var button=Find<Button>(dialog,"ManagedSavedAdvancedRoute");
                        Require(!button.IsEnabled,"Saved advanced launch remained unavailable until explicit runtime choice");
                        Click(Tree(dialog).OfType<Button>().Single(button=>button.IsCancel));
                    }
                    finally {if(dialog.IsVisible) dialog.Close();}
                },DispatcherPriority.Background);
                ManagedTemporarySpaceDialog.Selection? noLaunch;
                try {noLaunch=ManagedTemporarySpaceDialog.Choose(owner,[],[],loaded);}
                finally {if(chooseInspect.Status==DispatcherOperationStatus.Pending)chooseInspect.Abort();}
                await chooseInspect.Task;
                Require(noLaunch is null,"Canceling outer saved advanced chooser created no route");

                foreach(bool confirm in new[]{false,true})
                {
                    var known=owner.OwnedWindows.Cast<Window>().ToHashSet();
                    var inspect=owner.Dispatcher.InvokeAsync(()=>{
                        var picker=owner.OwnedWindows.Cast<Window>().Single(window=>!known.Contains(window)&&window.IsVisible);
                        try
                        {
                            var list=Find<ListBox>(picker,"SavedManagedLaunchList");
                            var use=Find<Button>(picker,"SavedManagedLaunchConfirm");
                            Require(list.Items.Count==1 && list.SelectedIndex==-1 && !use.IsEnabled,
                                "Saved advanced picker had no default node and no decryption on open");
                            list.SelectedIndex=0;
                            Require(use.IsEnabled,"Explicit saved node selection enabled Use");
                            Click(confirm?use:Tree(picker).OfType<Button>().Single(button=>button.IsCancel));
                        }
                        finally {if(picker.IsVisible)picker.Close();}
                    },DispatcherPriority.Background);
                    ManagedProtocolRoute? route;
                    try {route=SavedManagedProxyNodesDialog.ChooseForLaunch(owner,loaded);}
                    finally {if(inspect.Status==DispatcherOperationStatus.Pending)inspect.Abort();}
                    using(route)
                    {
                        await inspect.Task;
                        Require(confirm==(route is not null),"Saved node Cancel returns no decrypted route; Use creates one transient route");
                        if(route is not null)
                        {
                            Require(route.SavedNodeOrigin==node && route.Profile.Endpoint==node.Endpoint,
                                "Selected protected node origin and actual authority were preserved");
                            route.RequireFor(route.Profile);
                        }
                    }
                }
                Require(store.LoadManagedProxyNodes().Nodes.SequenceEqual([node]),"Use/Cancel did not mutate saved protected nodes");
            }
            foreach(var file in Directory.EnumerateFiles(directory.FullName))
            {
                byte[] bytes=await File.ReadAllBytesAsync(file);
                Require(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(synthetic))<0 &&
                    bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(synthetic))<0,
                    "Disposable protected node database contained no plaintext UUID");
            }
            Console.WriteLine("PASS native protected node Add/Cancel/Save and SQLite reopen, DPAPI wrong ID/authority/SNI/tamper/purpose refused; saved picker explicit/no default and no plaintext");
        }
        finally {directory.Delete(recursive:true);}

        async Task AddTrialAsync(BrowserStore store,bool save)
        {
            var known=owner.OwnedWindows.Cast<Window>().ToHashSet();
            var manage=owner.Dispatcher.InvokeAsync(()=>{
                var outer=owner.OwnedWindows.Cast<Window>().Single(window=>!known.Contains(window)&&window.IsVisible);
                try
                {
                    var nameStep=owner.Dispatcher.InvokeAsync(()=>{
                        var naming=outer.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                        try
                        {
                            Find<TextBox>(naming,"ManagedNodeName").Text="Owned protected fixture";
                            var configure=owner.Dispatcher.InvokeAsync(()=>{
                                var editor=naming.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                                try
                                {
                                    Find<ComboBox>(editor,"ManagedProtocolKind").SelectedIndex=0;
                                    Find<TextBox>(editor,"ManagedProtocolServer").Text="127.0.0.1:18224";
                                    Find<PasswordBox>(editor,"ManagedProtocolSecret").Password=synthetic;
                                    Click(Find<Button>(editor,"ManagedProtocolConfirm"));
                                }
                                finally {if(editor.IsVisible)editor.Close();}
                            },DispatcherPriority.Background);
                            try {Click(Find<Button>(naming,"ManagedNodeConfigure"));}
                            finally {if(configure.Status==DispatcherOperationStatus.Pending) configure.Abort();}
                            configure.Task.GetAwaiter().GetResult();
                        }
                        finally {if(naming.IsVisible)naming.Close();}
                    },DispatcherPriority.Background);
                    try {Click(Find<Button>(outer,"SavedManagedNodeAdd"));}
                    finally {if(nameStep.Status==DispatcherOperationStatus.Pending)nameStep.Abort();}
                    nameStep.Task.GetAwaiter().GetResult();
                    Require(store.LoadManagedProxyNodes().Nodes.Count==0 && Find<ListBox>(outer,"SavedManagedNodeList").Items.Count==1,
                        "Creating a protected node draft did not write before Save");
                    Click(Find<Button>(outer,save?"SavedManagedNodeSave":"SavedManagedNodeCancel"));
                }
                finally {if(outer.IsVisible)outer.Close();}
            },DispatcherPriority.Background);
            try {SavedManagedProxyNodesDialog.Manage(owner,store);}
            finally {if(manage.Status==DispatcherOperationStatus.Pending)manage.Abort();}
            await manage.Task;
        }
    }

    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject=>
        Tree(root).OfType<T>().Single(control=>AutomationProperties.GetAutomationId(control)==id);
    private static void Click(Button control)=>control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void NeedCryptoFailure(Func<ManagedProtocolRoute> open)
    {
        try
        {
            using var route=open();
            throw new InvalidOperationException("Changed protected node metadata/ciphertext opened a usable route.");
        }
        catch(CryptographicException) {}
    }
}
