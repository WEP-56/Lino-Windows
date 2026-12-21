using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Lino.Windows;

// Window-local view helpers. All colors refer to the same theme dictionary as the browser.
internal sealed class ToolWindow : Window
{
    internal readonly StackPanel Rail = new();
    internal readonly DockPanel Body = new();
    private readonly TextBlock title = Label("",30,true), subtitle = Label("",13,muted:true);
    private readonly Dictionary<Button,Border> indicators = [];

    internal ToolWindow(MainWindow owner, string name)
    {
        Owner = owner;
        ToolWindowAppearance.Apply(this);
        Title = name + " · Lino";
        Width = Math.Min(980, SystemParameters.WorkArea.Width);
        Height = Math.Min(640, SystemParameters.WorkArea.Height);
        MinWidth = 500; MinHeight = 360; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var railScroll = Scroller(Rail);
        railScroll.Margin = new Thickness(12,20,0,16);
        layout.Children.Add(railScroll);
        var details = new DockPanel { Margin=new Thickness(24,20,24,18), MaxWidth=868, ClipToBounds=true };
        var header = new StackPanel();
        header.Children.Add(title); subtitle.Margin = new Thickness(0,4,0,0); header.Children.Add(subtitle);
        header.Margin = new Thickness(0,0,0,20);
        AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level1);
        TextOptions.SetTextFormattingMode(title,TextFormattingMode.Ideal);
        DockPanel.SetDock(header, Dock.Top);
        details.Children.Add(header); details.Children.Add(Body);
        Grid.SetColumn(details,1); layout.Children.Add(details);
        // Separate native material from the opaque details surface without a hard stroke.
        var contentBase = new Border { IsHitTestVisible=false, Margin=new Thickness(3,0,5,5), CornerRadius=new CornerRadius(8) };
        contentBase.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceCanvas");
        contentBase.SetResourceReference(UIElement.EffectProperty,"LinoWorkspaceShadow");
        Panel.SetZIndex(contentBase, -1);
        Grid.SetColumn(contentBase, 1);
        layout.Children.Add(contentBase);
        layout.SizeChanged+=(_,e)=>{
            bool compact=e.NewSize.Width<690;
            layout.ColumnDefinitions[0].Width=new GridLength(compact?148:196);
            details.Margin=compact?new Thickness(14,18,14,14):new Thickness(24,20,24,18);
        };
        Content = layout;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled || Keyboard.Modifiers != ModifierKeys.None || HasOpenPicker(layout)) return;
            Close(); e.Handled = true;
        };
    }

    internal void Section(string name, string description)
    {
        title.Text = name; subtitle.Text = description; Body.Children.Clear();
        foreach(var (button,indicator) in indicators)
        {
            bool selected = Equals(button.Tag,name);
            indicator.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button,selected ? MainWindow.L("Selected","已选") : "");
            if (selected)
            {
                button.SetResourceReference(BackgroundProperty,"LinoStateSelected");
                button.SetResourceReference(ForegroundProperty,"ActiveTabInk");
            }
            else
            {
                button.Background=Brushes.Transparent;
                button.SetResourceReference(ForegroundProperty,"LinoTextPrimary");
            }
        }
        LinoMotion.RevealOpacity(Body,.84,200);
        if (LinoMotion.Enabled)
        {
            var motion=new TranslateTransform();
            Body.RenderTransform=motion;
            motion.BeginAnimation(TranslateTransform.YProperty,LinoMotion.Tween(10,0,200));
        }
        else Body.RenderTransform=Transform.Identity;
    }

    internal void AddSection(string name, string glyph, Action action)
    {
        var label = new DockPanel { LastChildFill=true };
        var indicator = new Border { Width=3,Height=16,CornerRadius=new CornerRadius(1.5),
            VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,7,0), Visibility=Visibility.Hidden };
        indicator.SetResourceReference(Border.BackgroundProperty,SystemParameters.HighContrast ? "ActiveTabInk" : "LinoAccent");
        label.Children.Add(indicator);
        FrameworkElement icon;
        if (glyph is "\uE765" or "\uE7F4") // Native keyboard and command symbols.
            icon=new TextBlock { Text=glyph, FontSize=18, Width=20, TextAlignment=TextAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center, FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
        else
        {
            icon=MainWindow.Glyph(glyph);
            icon.ClearValue(ForegroundProperty); // Inherit the button's selected/contrast ink.
        }
        icon.Margin=new Thickness(0,0,8,0);
        label.Children.Add(icon);
        label.Children.Add(new TextBlock {Text=name, TextTrimming=TextTrimming.CharacterEllipsis, VerticalAlignment=VerticalAlignment.Center});
        var b = Button(name, action);
        b.Content=label; b.Tag=name; b.Padding=new Thickness(6,5,8,5); b.BorderThickness=new Thickness(0);
        b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Margin=new Thickness(0,0,0,3); b.MinHeight=36;
        b.Background=Brushes.Transparent;
        indicators[b]=indicator; Rail.Children.Add(b);
    }

    private static bool HasOpenPicker(DependencyObject node)
    {
        if (node is ComboBox { IsDropDownOpen:true }) return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if (HasOpenPicker(VisualTreeHelper.GetChild(node,i))) return true;
        return false;
    }

    internal static ScrollViewer Scroller(UIElement content) => new()
    {
        Content=content, Padding=new Thickness(0,0,6,0), VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
    };

    internal static void SwitchStyle(CheckBox toggle)
    {
        toggle.SetResourceReference(FrameworkElement.StyleProperty,"LinoToggleSwitch");
        void Move(bool animate)
        {
            if (!toggle.IsLoaded || toggle.Template?.FindName("Thumb",toggle) is not FrameworkElement thumb ||
                thumb.RenderTransform is not TranslateTransform transform) return;
            if(transform.IsFrozen)
            {
                transform=transform.CloneCurrentValue();
                thumb.RenderTransform=transform;
            }
            double offset=toggle.IsChecked==true?20:0, current=transform.X;
            transform.BeginAnimation(TranslateTransform.XProperty,null);
            transform.X=offset;
            if (animate && LinoMotion.Enabled && current!=offset)
                transform.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(current,offset,new Duration(TimeSpan.FromMilliseconds(167)))
                { EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }, FillBehavior=FillBehavior.Stop });
        }
        toggle.Loaded+=(_,_)=>Move(false);
        toggle.Checked+=(_,_)=>Move(true);
        toggle.Unchecked+=(_,_)=>Move(true);
        if(toggle.IsLoaded) Move(false);
    }

    internal static Border SettingsCard(UIElement title, FrameworkElement? trailing = null, string? glyph = null)
    {
        var row = new DockPanel { LastChildFill=true,MinHeight=30 };
        if (trailing is not null)
        {
            trailing.VerticalAlignment=VerticalAlignment.Center;
            trailing.Margin=new Thickness(10,0,0,0);
            DockPanel.SetDock(trailing,Dock.Right); row.Children.Add(trailing);
        }
        if (glyph is not null)
        {
            var icon=MainWindow.Glyph(glyph,20,"LinoTextSecondary");
            icon.Margin=new Thickness(0,0,12,0);
            DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
        }
        if(title is FrameworkElement label) label.VerticalAlignment=VerticalAlignment.Center;
        row.Children.Add(title);
        var card=new Border { Child=row, Padding=new Thickness(14,8,14,8), Margin=new Thickness(0,0,0,4),
            CornerRadius=new CornerRadius(6) };
        card.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceCard");
        // Tonal grouping collapses to the same system surface in a contrast theme.
        if (SystemParameters.HighContrast)
        {
            card.BorderThickness=new Thickness(1);
            card.SetResourceReference(Border.BorderBrushProperty,"LinoSeparator");
        }
        return card;
    }

    internal static Border Surface(UIElement child)
    {
        var b=new Border { Child=child, Padding=new Thickness(12,8,12,8), Margin=new Thickness(0,3,0,6) };
        b.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceCard");
        b.CornerRadius=new CornerRadius(6);
        return b;
    }

    internal static DockPanel DetailRow(UIElement label, FrameworkElement trailing)
    {
        var row=new DockPanel { MinHeight=36 };
        trailing.VerticalAlignment=VerticalAlignment.Center;
        trailing.Margin=new Thickness(12,0,0,0);
        DockPanel.SetDock(trailing,Dock.Right);
        row.Children.Add(trailing);row.Children.Add(label);
        return row;
    }

    internal static StackPanel FormField(string caption, Control input)
    {
        var group=new StackPanel { Margin=new Thickness(0,0,0,11) };
        var label=Label(caption,13); label.Margin=new Thickness(0,0,0,6);
        AutomationProperties.SetLabeledBy(input,label);
        group.Children.Add(label); group.Children.Add(input);
        return group;
    }

    internal static TextBlock Label(string value, double size = 13, bool bold = false, bool muted = false)
    {
        var t = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "LinoTextSecondary" : "LinoTextPrimary"); return t;
    }

    internal static Button Button(string caption, Action action)
    {
        var b = new Button { Content=caption, MinHeight=32 };
        AutomationProperties.SetName(b, caption);
        b.Click += (_, _) => action(); return b;
    }

    // The native owned window is the dialog surface: no inset second window.
    internal static Border DialogContent(UIElement child)
    {
        var surface=new Border { Child=child, Padding=new Thickness(24) };
        surface.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceWindow");
        return surface;
    }

    internal static void Accent(Button button) => button.SetResourceReference(FrameworkElement.StyleProperty,"AccentButtonStyle");

    internal static Border Box(UIElement child, double padding = 8)
    {
        var b = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(padding), Child = child };
        b.SetResourceReference(Border.BackgroundProperty,"Hover"); return b;
    }

    internal static TextBox Entry(string label, string value)
    {
        var input = new TextBox { Text=value, MinWidth=100, MinHeight=32, VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(input, label);
        return input;
    }
}
