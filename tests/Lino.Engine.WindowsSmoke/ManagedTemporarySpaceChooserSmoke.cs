using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Lino.Windows.Engine;
using System.Windows.Threading;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    private static async Task CheckManagedChainChooserAsync(MainWindow owner,bool expectedEnabled=false)
    {
        SavedProxyProfile[] profiles=
        [
            new(Guid.NewGuid(),"Fixture first","http://127.0.0.1:18301"),
            new(Guid.NewGuid(),"Fixture exit","http://127.0.0.1:18302"),
            new(Guid.NewGuid(),"Fixture HTTPS","https://127.0.0.1:18303"),
            new(Guid.NewGuid(),"Fixture SOCKS","socks5://127.0.0.1:18304")
        ];
        var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
        var verify=owner.Dispatcher.InvokeAsync(() =>
        {
            var dialog=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window));
            try
            {
                var controls=Tree(dialog).ToArray();
                var first=controls.OfType<ComboBox>().Single(box=>box.IsVisible);
                first.SelectedIndex=0;
                var cancel=controls.OfType<Button>().Single(button=>button.IsCancel);
                var availableChecks=controls.OfType<CheckBox>().Where(box=>box.IsEnabled).ToArray();
                if (!expectedEnabled)
                {
                    // A separate HTTPS-auth checkbox, if present, remains disabled for HTTP.
                    Require(controls.OfType<ComboBox>().Count()==1 && availableChecks.Length==0,
                        "the disabled chain gate offers neither a chain checkbox nor an exit picker");
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                var advanced=controls.OfType<Button>().Single(button=>AutomationProperties.GetAutomationId(button)=="ManagedAdvancedRoute");
                Require(!advanced.IsEnabled,"advanced protocol selection stays disabled until the runtime is explicitly chosen");
                var runtime=controls.OfType<Button>().Single(button=>AutomationProperties.GetAutomationId(button)=="ManagedRuntimePicker");
                var inspectRuntime=owner.Dispatcher.InvokeAsync(()=>{
                    var picker=dialog.OwnedWindows.Cast<Window>().Single(window=>window.IsVisible);
                    try
                    {
                        var choices=Tree(picker).OfType<Button>().ToArray();
                        var get=choices.Single(button=>AutomationProperties.GetAutomationId(button)=="RuntimeArchiveGet");
                        var local=choices.Single(button=>AutomationProperties.GetAutomationId(button)=="RuntimeArchiveLocal");
                        var dismiss=choices.Single(button=>button.IsCancel);
                        Require(get.IsEnabled && local.IsEnabled && dismiss.IsDefault,
                            "runtime picker offers explicit choices and defaults to Cancel, with no automatic acquisition");
                        dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally {if(picker.IsVisible) picker.Close();}
                },DispatcherPriority.Background);
                try {runtime.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                finally {if(inspectRuntime.Status==DispatcherOperationStatus.Pending) inspectRuntime.Abort();}
                inspectRuntime.Task.GetAwaiter().GetResult();
                Require(!advanced.IsEnabled,"Canceling runtime acquisition leaves the launch unavailable");
                var chain=availableChecks.Single();
                chain.IsChecked=true;
                var exit=controls.OfType<ComboBox>().Single(box=>box!=first);
                Require(exit.Visibility==Visibility.Visible && exit.SelectedIndex==-1 && exit.Items.Count==1 &&
                    exit.Items.Cast<object>().Single().ToString()!.Contains(profiles[1].Endpoint,StringComparison.Ordinal),
                    "the second picker offers the distinct saved HTTP exit, not the first or HTTPS endpoints");
                exit.SelectedIndex=0;
                chain.IsChecked=false;
                Require(exit.Visibility==Visibility.Collapsed && exit.SelectedIndex==-1,"turning off the chain clears its exit");
                chain.IsChecked=true;
                Require(exit.Visibility==Visibility.Visible && exit.SelectedIndex==-1,"turning it back on requires an explicit exit");
                exit.SelectedIndex=0;
                first.SelectedIndex=1;
                Require(chain.IsChecked==false && exit.SelectedIndex==-1,"changing the first proxy clears the whole chain selection");
                first.SelectedIndex=3;
                var auth=controls.OfType<CheckBox>().Single(box=>box.IsEnabled);
                Require(auth!=chain && auth.IsChecked==false,"SOCKS5 credentials are an explicit default-off option");
                auth.IsChecked=true;
                first.SelectedIndex=2;
                Require(!auth.IsEnabled && auth.IsChecked==false,"switching to HTTPS clears credentials and preserves its disabled auth gate");
                first.SelectedIndex=3;
                Require(auth.IsEnabled && auth.IsChecked==false,"returning to SOCKS5 requires renewed credential selection");
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if(dialog.IsVisible) dialog.Close(); }
        },DispatcherPriority.Background);

        ManagedTemporarySpaceDialog.Selection? selection;
        try { selection=ManagedTemporarySpaceDialog.Choose(owner,profiles,[]); }
        finally { if(verify.Status==DispatcherOperationStatus.Pending) verify.Abort(); }

        await verify.Task;
        Require(selection is null,"native Cancel leaves no managed launch selection");
        Console.WriteLine(expectedEnabled
            ? "PASS native managed chain chooser lists eligible exits, resets selection and cancels without an archive"
            : "PASS native managed chooser keeps the disabled chain controls absent and cancels without an archive");

        if(expectedEnabled)
        {
            await CheckPlaintextCredentialConsentAsync(owner,profiles[3]);
            await CheckAdvancedProtocolChooserAsync(owner);
            await CheckSavedManagedNodeCatalogAsync(owner);
            var pair=SavedHttpProxyChains.Create("Fixture named pair",profiles[0],profiles[1],profiles,[]);
            var unavailable=pair with
            {
                Id=Guid.NewGuid(),Name="Fixture unavailable",Second=new(Guid.NewGuid(),profiles[1].Endpoint)
            };
            var verifyPreset=owner.Dispatcher.InvokeAsync(() =>
            {
                var dialog=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window) && window.IsVisible);
                try
                {
                    var controls=Tree(dialog).ToArray();
                    var presets=controls.OfType<ComboBox>().Single(box=>box.Items.Count==3 &&
                        box.Items[1]?.ToString()?.Contains(pair.Name,StringComparison.Ordinal)==true);
                    var entry=controls.OfType<ComboBox>().Single(box=>box!=presets && box.IsVisible);
                    var cancel=controls.OfType<Button>().Single(button=>button.IsCancel);
                    entry.SelectedIndex=0;
                    var manual=controls.OfType<CheckBox>().Single(box=>box.IsEnabled);
                    Require(presets.Items[1]?.ToString()?.Contains("Fixture first → Fixture exit",StringComparison.Ordinal)==true,
                        "a named preset displays the entry and exit in order");
                    Require(presets.Items[2]?.ToString()?.StartsWith(unavailable.Name,StringComparison.Ordinal)==true,
                        "the unavailable preset remains distinguishable from the live entry");
                    presets.SelectedIndex=1;
                    Require(!entry.IsEnabled && !manual.IsEnabled,"choosing a named pair disables manual route changes");
                    presets.SelectedIndex=0;
                    Require(entry.IsEnabled && manual.IsEnabled,"returning to manual restores the original controls");
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally {if(dialog.IsVisible) dialog.Close();}
            },DispatcherPriority.Background);
            try {selection=ManagedTemporarySpaceDialog.Choose(owner,profiles,[pair,unavailable]);}
            finally {if(verifyPreset.Status==DispatcherOperationStatus.Pending) verifyPreset.Abort();}
            await verifyPreset.Task;
            Require(selection is null,"a selected named pair can be canceled without starting a window");
            Console.WriteLine("PASS native chooser shows ordered named HTTP pair and restores manual controls");
        }

    }

    private static void Require(bool condition,string detail)
    {
        if(!condition) throw new InvalidOperationException("Managed chooser: "+detail);
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var nested in Tree(child)) yield return nested;
    }
    private static async Task CheckPlaintextCredentialConsentAsync(MainWindow owner,SavedProxyProfile socks)
    {
        var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
        var verify=owner.Dispatcher.InvokeAsync(()=>{
            var dialog=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window)&&window.IsVisible);
            try
            {
                var controls=Tree(dialog).ToArray();
                var acknowledgement=controls.OfType<CheckBox>().Single();
                var continueButton=controls.OfType<Button>().Single(button=>!button.IsCancel);
                var cancelButton=controls.OfType<Button>().Single(button=>button.IsCancel);
                Require(acknowledgement.IsChecked==false && !continueButton.IsEnabled,
                    "plaintext credential consent is required before Continue");
                acknowledgement.IsChecked=true;
                Require(continueButton.IsEnabled,"explicit acknowledgement admits the one-shot draft");
                acknowledgement.IsChecked=false;
                Require(!continueButton.IsEnabled,"withdrawn acknowledgement disables Continue");
                cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(dialog.IsVisible) dialog.Close();}
        },DispatcherPriority.Background);
        object? credentials=null;
        try
        {
            credentials=typeof(ManagedTemporarySpaceDialog).GetMethod("PromptCredentials",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.Invoke(null,[owner,socks]);
        }
        finally
        {
            if(verify.Status==DispatcherOperationStatus.Pending) verify.Abort();
            (credentials as IDisposable)?.Dispose();
        }
        await verify.Task;
        Require(credentials is null,"native credential Cancel creates no credential object");
        Console.WriteLine("PASS native SOCKS5 plaintext risk acknowledgement default off, reversible and Cancel returned no credentials");
    }
    private static async Task CheckAdvancedProtocolChooserAsync(MainWindow owner)
    {
        Require(ManagedProtocolDialog.Enabled.SequenceEqual(new[]{ManagedProtocol.Vless,ManagedProtocol.VMess,ManagedProtocol.Shadowsocks,ManagedProtocol.Trojan,ManagedProtocol.Hysteria2}),
            "all five fully verified advanced protocol options are enabled");
        var before=owner.OwnedWindows.Cast<Window>().ToHashSet();
        foreach(bool acceptDraft in new[]{false,true})
        {
            var verify=owner.Dispatcher.InvokeAsync(()=>{
                var dialog=owner.OwnedWindows.Cast<Window>().Single(window=>!before.Contains(window)&&window.IsVisible);
                try
                {
                    var controls=Tree(dialog).ToArray();
                    T Control<T>(string id) where T:DependencyObject =>
                        controls.OfType<T>().Single(item=>AutomationProperties.GetAutomationId(item)==id);
                    var kind=Control<ComboBox>("ManagedProtocolKind");
                    var server=Control<TextBox>("ManagedProtocolServer");
                    var secret=Control<PasswordBox>("ManagedProtocolSecret");
                    var confirm=Control<Button>("ManagedProtocolConfirm");
                    var cancel=controls.OfType<Button>().Single(button=>button.IsCancel);
                    Require(kind.SelectedIndex==-1 && kind.Items.Count==ManagedProtocolDialog.Enabled.Count && !confirm.IsEnabled,
                        "no advanced route defaults or starts by opening its editor");
                    kind.SelectedIndex=0; // VLESS UUID
                    secret.Password=Guid.NewGuid().ToString("D");
                    kind.SelectedIndex=1; // VMess UUID, old secret must disappear
                    Require(secret.Password.Length==0,"switching the protocol clears its previous credentials");
                    kind.SelectedIndex=0;
                    server.Text="127.0.0.1:18222";
                    secret.Password=Guid.NewGuid().ToString("D");
                    (acceptDraft?confirm:cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally {if(dialog.IsVisible) dialog.Close();}
            },DispatcherPriority.Background);
            ManagedProtocolRoute? route;
            try {route=ManagedProtocolDialog.Choose(owner);}
            finally {if(verify.Status==DispatcherOperationStatus.Pending) verify.Abort();}
            using(route)
            {
                await verify.Task;
                Require(acceptDraft==(route is not null),"Cancel creates no advanced route; explicit valid confirmation creates its transient draft");
                if(route is not null)
                {
                    Require(route.Profile.Name=="VLESS" && route.Profile.Endpoint=="https://127.0.0.1:18222",
                        "explicit VLESS draft preserves the exact non-secret endpoint");
                    route.RequireFor(route.Profile);
                }
            }
        }
        Console.WriteLine("PASS native advanced chooser has no default route, clears credentials on protocol changes, cancels and returns only an explicit transient VLESS draft");
    }
}
