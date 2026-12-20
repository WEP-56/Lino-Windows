using System.Windows;
using System.Windows.Controls;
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
            new(Guid.NewGuid(),"Fixture HTTPS","https://127.0.0.1:18303")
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
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if(dialog.IsVisible) dialog.Close(); }
        },DispatcherPriority.Background);

        ManagedTemporarySpaceDialog.Selection? selection;
        try { selection=ManagedTemporarySpaceDialog.Choose(owner,profiles); }
        finally { if(verify.Status==DispatcherOperationStatus.Pending) verify.Abort(); }

        await verify.Task;
        Require(selection is null,"native Cancel leaves no managed launch selection");
        Console.WriteLine(expectedEnabled
            ? "PASS native managed chain chooser lists eligible exits, resets selection and cancels without an archive"
            : "PASS native managed chooser keeps the disabled chain controls absent and cancels without an archive");

        static void Require(bool condition,string detail)
        {
            if(!condition) throw new InvalidOperationException("Managed chooser: "+detail);
        }

        static IEnumerable<DependencyObject> Tree(DependencyObject root)
        {
            yield return root;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var nested in Tree(child)) yield return nested;
        }
    }
}
