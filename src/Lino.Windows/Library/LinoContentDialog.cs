using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Lino.Windows;

// A native owned window, not a WPF layer over a WebView2 child HWND.
// Sensitive prompts keep the platform path and remain out of this helper.
internal static class LinoContentDialog
{
    internal static void Notice(Window owner,string title,string message) =>
        ShowCore(owner,title,message,confirmLabel:null);

    internal static bool Confirm(Window owner,string title,string message,string confirmLabel) =>
        ShowCore(owner,title,message,confirmLabel);

    private static bool ShowCore(Window owner,string title,string message,string? confirmLabel)
    {
        if (!owner.IsVisible) return false;
        var window=new Window {
            Title=title, Owner=owner, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false, ResizeMode=ResizeMode.NoResize, SizeToContent=SizeToContent.Height,
            Width=Math.Clamp(owner.ActualWidth-40,320,474), MaxHeight=Math.Min(SystemParameters.WorkArea.Height-32,620)
        };
        ToolWindowAppearance.Apply(window);
        var layout=new DockPanel();
        var footer=new Border { Padding=new Thickness(20,10,20,10) };
        footer.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceInset");
        DockPanel.SetDock(footer,Dock.Bottom);
        layout.Children.Add(footer);

        var body=new StackPanel { Margin=new Thickness(20,18,20,18) };
        var heading=ToolWindow.Label(title,20,true);
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);
        body.Children.Add(heading);
        var detail=ToolWindow.Label(message,14);
        detail.Margin=new Thickness(0,8,0,0);
        body.Children.Add(detail);
        layout.Children.Add(new ScrollViewer {
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            Content=body
        });
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        footer.Child=buttons;
        string finish=confirmLabel is null ? MainWindow.L("OK","确定") : MainWindow.L("Cancel","取消");
        var safe=new Button {
            Content=finish, MinWidth=88, MinHeight=32, IsDefault=true, IsCancel=true
        };
        AutomationProperties.SetName(safe,finish);
        safe.Click+=(_,_)=>window.DialogResult=confirmLabel is null;
        if (confirmLabel is not null)
        {
            var confirm=new Button { Content=confirmLabel, MinWidth=88, MinHeight=32, Margin=new Thickness(0,0,8,0) };
            AutomationProperties.SetName(confirm,confirmLabel);
            confirm.Click+=(_,_)=>window.DialogResult=true;
            buttons.Children.Add(confirm);
        }
        else if (window.TryFindResource("AccentButtonStyle") is Style accent)
            safe.Style=accent;
        buttons.Children.Add(safe);
        window.Content=layout;
        window.Loaded+=(_,_)=>safe.Focus();
        return window.ShowDialog()==true;
    }
}
