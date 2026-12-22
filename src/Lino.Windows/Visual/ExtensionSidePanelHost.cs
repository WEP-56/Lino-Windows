using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Lino.Windows.Extensions;

namespace Lino.Windows.Visual;

/// <summary>A second native controller docked beside the browser page, never layered over it.</summary>
internal sealed class ExtensionSidePanelHost : IDisposable
{
    readonly Grid host;
    readonly FrameworkElement? sizingParent;
    readonly Border shell;
    readonly Grid content = new();
    bool disposed;

    internal ExtensionSidePanelHost(Grid host, WebView2 view, InstalledControlledExtension package, Action close)
    {
        this.host=host;
        sizingParent=host.Parent as FrameworkElement;
        string name=string.IsNullOrWhiteSpace(package.Name)?package.PackageId:package.Name;
        var layout=new DockPanel{LastChildFill=true};
        var header=new DockPanel{LastChildFill=true,Margin=new Thickness(10,3,4,3)};
        var dismiss=MainWindow.IconButton("Close",MainWindow.L("Close extension side panel","关闭扩展侧边栏"),close);
        DockPanel.SetDock(dismiss,Dock.Right);header.Children.Add(dismiss);
        var title=MainWindow.Label(name,13,"LinoTextPrimary");
        title.FontWeight=FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level2);
        header.Children.Add(title);
        var headerFrame=new Border{Child=header,BorderThickness=new Thickness(0,0,0,1)};
        headerFrame.SetResourceReference(Border.BorderBrushProperty,"LinoSeparator");
        DockPanel.SetDock(headerFrame,Dock.Top);layout.Children.Add(headerFrame);
        var loading=MainWindow.Label(MainWindow.L("Verifying extension…","正在验证扩展…"),12,"LinoTextSecondary");
        loading.HorizontalAlignment=HorizontalAlignment.Center;loading.VerticalAlignment=VerticalAlignment.Center;
        content.Children.Add(loading);
        view.HorizontalAlignment=HorizontalAlignment.Stretch;
        view.VerticalAlignment=VerticalAlignment.Stretch;
        view.Margin=new Thickness(0);
        view.Width=double.NaN;view.Height=double.NaN;
        view.MaxWidth=double.PositiveInfinity;view.MaxHeight=double.PositiveInfinity;
        content.Children.Add(view);
        layout.Children.Add(content);
        shell=new Border{Child=layout,BorderThickness=new Thickness(1,0,0,0)};
        shell.SetResourceReference(Border.BorderBrushProperty,"LinoSeparator");
        shell.SetResourceReference(Border.BackgroundProperty,"LinoSurfaceCanvas");
        host.Children.Add(shell);
        host.Visibility=Visibility.Visible;
        if(sizingParent!=null)sizingParent.SizeChanged+=ParentSized;
        Resize();
    }

    private void ParentSized(object sender,SizeChangedEventArgs e)=>Resize();
    private void Resize()
    {
        if(disposed)return;
        double available=sizingParent?.ActualWidth??800;
        host.Width=double.IsFinite(available)&&available>0?Math.Min(380,Math.Max(120,available*.37)):340;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(sizingParent!=null)sizingParent.SizeChanged-=ParentSized;
        content.Children.Clear();
        host.Children.Remove(shell);
        host.Visibility=Visibility.Collapsed;
    }
}
