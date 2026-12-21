using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shell;
using Lino.Windows;

internal static class ToolWindowSmokeFixture
{
    internal static void Run(MainWindow owner)
    {
        const BindingFlags StaticInternal = BindingFlags.Static | BindingFlags.NonPublic;
        var assembly = typeof(MainWindow).Assembly;
        var tools = assembly.GetType("Lino.Windows.ToolWindow", throwOnError: true)!;
        ValidateSecondaryLayout(owner, tools);
        var appearance = assembly.GetType("Lino.Windows.ToolWindowAppearance", throwOnError: true)!;
        var window = new Window { Owner=owner, ShowInTaskbar=false, Width=450, Height=330, Title="Fluent tool window fixture" };
        try
        {
            appearance.GetMethod("Apply", StaticInternal)!.Invoke(null, [window]);
            var rows = new StackPanel();
            var input = (TextBox)tools.GetMethod("Entry", StaticInternal)!.Invoke(null, ["Search", "fixture text"])!;
            rows.Children.Add(input);
            var toggle = new CheckBox { Content="Toggle fixture", IsChecked=true };
            tools.GetMethod("SwitchStyle", StaticInternal)!.Invoke(null, [toggle]);
            rows.Children.Add(toggle);
            var picker=new ComboBox { ItemsSource=new[]{"System","Saved"}, SelectedIndex=0 };
            AutomationProperties.SetName(picker,"Proxy option");
            rows.Children.Add(picker);
            for (int i=0; i<24; i++) rows.Children.Add(new TextBlock{Text="Row "+i,Height=32});
            var scroll = (ScrollViewer)tools.GetMethod("Scroller", StaticInternal)!.Invoke(null, [rows])!;
            window.Content=scroll;
            window.Show();
            window.UpdateLayout();

            Check(input.Template.FindName("PART_ContentHost",input) is FrameworkElement, "Fluent input must retain the WPF text editing host");
            Check(input.Template.FindName("Field",input) is null, "Legacy tool input template should be gone");
            Check(AutomationProperties.GetName(input)=="Search" && input.Text=="fixture text", "Accessible name and text value must survive styling");
            var switchPeer=(IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle);
            Check(switchPeer.ToggleState==ToggleState.On, "Checked tool switch must report the standard on state");
            switchPeer.Toggle();
            Check(switchPeer.ToggleState==ToggleState.Off && toggle.IsChecked==false, "Tool switch must retain keyboard/automation semantics");
            Check(picker.Template.FindName("PART_Popup",picker) is Popup, "Native choice owns an anchored dropdown");
            Check(AutomationProperties.GetName(picker)=="Proxy option", "Native choice keeps its accessible name");
            picker.SelectedIndex=1;
            Check((string)picker.SelectedItem=="Saved", "Native choice must write the selected value");
            Check(scroll.ScrollableHeight>0, "Stock scroller must expose overflow");
            scroll.ScrollToVerticalOffset(180);
            window.UpdateLayout();
            Check(scroll.VerticalOffset>0, "Stock scroller must scroll to the requested offset");
        }
        finally { window.Close(); }
    }

    private static void ValidateSecondaryLayout(MainWindow owner, Type tools)
    {
        const BindingFlags InstanceInternal = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags StaticInternal = BindingFlags.Static | BindingFlags.NonPublic;
        var panel = (Window)tools.GetConstructors(InstanceInternal).Single().Invoke([owner,"Settings"]);
        try
        {
            var add = tools.GetMethod("AddSection",InstanceInternal)!;
            var section = tools.GetMethod("Section",InstanceInternal)!;
            add.Invoke(panel,["General","Settings",(Action)(()=>{})]);
            add.Invoke(panel,["Search","Search",(Action)(()=>{})]);
            section.Invoke(panel,["General","Appearance and everyday browsing"]);
            var body = (DockPanel)tools.GetField("Body",InstanceInternal)!.GetValue(panel)!;
            var card = (Border)tools.GetMethod("SettingsCard",StaticInternal)!.Invoke(null,[new TextBlock { Text="Theme" },new ComboBox(),"Appearance"])!;
            body.Children.Add(card);
            panel.Width=560;
            panel.Show();
            panel.UpdateLayout();

            var grid=(Grid)panel.Content;
            Check(grid.Children[1] is DockPanel,"Settings details retain their normal layout");
            Check(grid.Children[2] is Border { Background: SolidColorBrush { Color.A: 255 }, IsHitTestVisible:false } detailSurface&&
                    detailSurface.CornerRadius==new CornerRadius(8)&&detailSurface.Effect is not null,
                "Settings detail surface stays opaque with an independent rounded seam");
            Check(WindowChrome.GetWindowChrome(panel) is null && panel.WindowStyle == WindowStyle.SingleBorderWindow,
                "Material is limited to a system-caption window with no custom caption");
            if (SystemParameters.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
                Check(panel.Background is SolidColorBrush { Color.A: 255 },
                    "Unsupported or high-contrast tool windows keep their solid surface");
            Check(grid.ColumnDefinitions[0].Width.Value==148 && card.ActualWidth>200,
                "Compact layout must leave usable space for settings controls");
            Check(card.BorderThickness == new Thickness(SystemParameters.HighContrast?1:0),
                "Cards only need a separating stroke when system contrast overrides tonal fills");
            var rail=(StackPanel)tools.GetField("Rail",InstanceInternal)!.GetValue(panel)!;
            var current=(Button)rail.Children[0];
            var other=(Button)rail.Children[1];
            Check(AutomationProperties.GetItemStatus(current).Length>0 &&
                    string.IsNullOrEmpty(AutomationProperties.GetItemStatus(other)),
                "Selection should stay available to assistive technology");
            if (SystemParameters.HighContrast)
                Check(current.Foreground is System.Windows.Media.SolidColorBrush foreground && foreground.Color==SystemColors.HighlightTextColor,
                    "Contrast selection must use the paired system selection ink");
        }
        finally { panel.Close(); }
    }

    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
