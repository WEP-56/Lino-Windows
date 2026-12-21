using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Windows;

namespace Lino.Chrome.WindowsSmoke;

internal static class MenuChromeFixture
{
    public static async Task Verify(Window window)
    {
        var anchor=LinoPopupChrome.Trail(new Size(248,180),new Size(30,30),new Point(0,0));
        Need(anchor.Length==2 && anchor[0].Point.X+248==30 && anchor[0].Point.Y>30
            && anchor[1].Point.Y+180<0,"toolbar menu aligns its visible edge and can fall back above");

        var chord = new MenuItem { Header = "Copy URL", InputGestureText = "Ctrl+Shift+C",
            Icon=new TextBlock{ Text="↗" } };
        var divider = new Separator();
        var child = new MenuItem { Header = "Disabled Space", IsEnabled = false };
        var parent = new MenuItem { Header = "Move to Space" };
        parent.Items.Add(child);

        var menu = new ContextMenu { PlacementTarget = window, Placement = PlacementMode.Relative, HorizontalOffset = 20, VerticalOffset = 48 };
        menu.Items.Add(chord);
        menu.Items.Add(divider);
        menu.Items.Add(parent);
        try
        {
            menu.IsOpen = true;
            await window.Dispatcher.InvokeAsync(() => menu.UpdateLayout(), DispatcherPriority.ContextIdle);
            Need(menu.IsOpen && PresentationSource.FromVisual(menu) is { } menuSource &&
                !ReferenceEquals(menuSource,PresentationSource.FromVisual(window)),
                "the menu opens in its own native popup, independently of the WebView host");
            if (!SystemParameters.HighContrast)
            {
                UsesStockTemplate(menu,"DefaultContextMenuStyle");
                var fallback=menu.TryFindResource("LinoSurfaceFlyout") as SolidColorBrush;
                var stroke=menu.TryFindResource("LinoCardStroke") as SolidColorBrush;
                Need(fallback is {Color.A:255} && menu.Background is SolidColorBrush menuFace &&
                    menuFace.Color==fallback.Color && stroke is {Color.A:255} &&
                    menu.BorderBrush is SolidColorBrush menuEdge && menuEdge.Color==stroke.Color,
                    "stock ContextMenu resolves the opaque effective-theme flyout and border");
                Need(menu.Foreground is SolidColorBrush foreground &&
                    Contrast(foreground.Color,fallback!.Color)>=4.5,
                    "opaque menu fallback has readable foreground contrast");
            }
            Need(VisibleText(chord,"Ctrl+Shift+C") && VisibleText(chord,"↗") && divider.IsVisible,
                 "stock menu displays its gesture, icon and separator");
            parent.IsSubmenuOpen = true;
            await window.Dispatcher.InvokeAsync(() => menu.UpdateLayout(), DispatcherPriority.ContextIdle);
            Need(parent.IsSubmenuOpen && child.IsVisible && !child.IsEnabled &&
                PresentationSource.FromVisual(child) is { } childSource &&
                !ReferenceEquals(childSource,PresentationSource.FromVisual(menu)),
                 "native submenu has a separate popup and retains disabled-item state");
            if (!SystemParameters.HighContrast)
            {
                var fallback=menu.TryFindResource("LinoSurfaceFlyout") as SolidColorBrush;
                Need(fallback is { Color.A:255 } &&
                    menu.TryFindResource("FlyoutBackground") is SolidColorBrush submenuFace &&
                    submenuFace.Color==fallback.Color &&
                    HasBackgroundAncestor(child,fallback.Color),
                    "stock submenu uses the same opaque theme flyout surface");
            }
            parent.IsSubmenuOpen=false;
            Escape(menu);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            Need(!parent.IsSubmenuOpen && !menu.IsOpen && !child.IsVisible,
                "Escape closes the native menu and leaves its submenu closed");
        }
        finally
        {
            parent.IsSubmenuOpen = false;
            menu.IsOpen = false;
        }

        var picker=new ComboBox{ItemsSource=new[]{"System","Work"},SelectedIndex=1,Width=180,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(picker,"Proxy profile");
        var host=new Window{Owner=window,Content=picker,Width=260,Height=160,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        string? selection=null;
        picker.SelectionChanged+=(_,_)=>selection=picker.SelectedItem as string;
        try
        {
            host.Show();
            picker.IsDropDownOpen=true;
            await window.Dispatcher.InvokeAsync(() => host.UpdateLayout(),DispatcherPriority.ContextIdle);
            if (!SystemParameters.HighContrast)
                UsesStockTemplate(picker,"DefaultComboBoxStyle");
            Need(picker.IsDropDownOpen && picker.Template.FindName("PART_Popup",picker) is Popup { IsOpen: true } popup &&
                popup.Child is { } childVisual && PresentationSource.FromVisual(childVisual) is { } popupSource &&
                !ReferenceEquals(popupSource,PresentationSource.FromVisual(host)) && Equals(picker.SelectedItem,"Work"),
                "native selector opens a separate dropdown without changing the current choice");
            Escape(picker);
            Need(!picker.IsDropDownOpen && Equals(picker.SelectedItem,"Work") && selection is null,
                "Escape closes the stock dropdown without committing another choice");
            picker.IsDropDownOpen=true;
            picker.SelectedIndex=0;
            picker.IsDropDownOpen=false;
            Need(Equals(picker.SelectionBoxItem,"System") && selection=="System" && !picker.IsDropDownOpen &&
                AutomationProperties.GetName(picker)=="Proxy profile",
                "native selector retains the accessible name and dispatches selection after closure");
        }
        finally { host.Close(); }
    }

    private static void Escape(UIElement element)
    {
        var source=PresentationSource.FromVisual(element) ?? throw new InvalidOperationException("No native input source.");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape)
            { RoutedEvent=Keyboard.KeyDownEvent };
        element.RaiseEvent(key);
        Need(key.Handled,"the stock control handles the routed Escape key");
    }

    // Resource contract, not an implementation detail of a stock control template.
    private static void UsesStockTemplate(Control control,string stockStyle)
    {
        var style=control.TryFindResource(stockStyle) as Style;
        Need(style?.Setters.OfType<Setter>().Any(setter=>
                setter.Property==Control.TemplateProperty && ReferenceEquals(setter.Value,control.Template))==true,
            $"{control.GetType().Name} uses the framework Fluent template");
    }

    private static double Contrast(Color first,Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte x)
            {
                double v=x/255.0;
                return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
            }
            return .2126*Linear(color.R)+.7152*Linear(color.G)+.0722*Linear(color.B);
        }
        double a=Luminance(first),b=Luminance(second);
        return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }

    private static bool HasBackgroundAncestor(DependencyObject item,Color color)
    {
        for(DependencyObject? current=item;current is not null;current=VisualTreeHelper.GetParent(current))
            if(current is Border { Background:SolidColorBrush fill } && fill.Color==color) return true;
        return false;
    }

    private static bool VisibleText(DependencyObject root,string text)
    {
        if (root is TextBlock { IsVisible: true } block && block.Text==text) return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if (VisibleText(VisualTreeHelper.GetChild(root,i),text)) return true;
        return false;
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
