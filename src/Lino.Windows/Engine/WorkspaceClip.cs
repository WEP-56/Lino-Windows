using System.Windows;
using System.Windows.Media;

namespace Lino.Windows.Engine;

/// <summary>Clips WPF-only Home and error children to the outer frame.
/// Native WebView2 and its Find junction use an unclipped square workspace.</summary>
public static class WorkspaceClip
{
    public static readonly DependencyProperty RadiusProperty=DependencyProperty.RegisterAttached(
        "Radius",typeof(double),typeof(WorkspaceClip),new PropertyMetadata(0d,Changed));
    public static void SetRadius(FrameworkElement element,double value)=>element.SetValue(RadiusProperty,value);
    public static double GetRadius(FrameworkElement element)=>(double)element.GetValue(RadiusProperty);

    private static void Changed(DependencyObject d,DependencyPropertyChangedEventArgs e)
    {
        if(d is not FrameworkElement element)return;
        element.SizeChanged-=SizeChanged;
        if(GetRadius(element)>0)element.SizeChanged+=SizeChanged;
        Update(element);
    }

    private static void SizeChanged(object sender,SizeChangedEventArgs e)=>Update((FrameworkElement)sender);
    private static void Update(FrameworkElement element)
    {
        double r=Math.Min(GetRadius(element),Math.Min(element.ActualWidth,element.ActualHeight)*.5);
        if(r<=0) { element.Clip=null;return; }
        var clip=new RectangleGeometry(new Rect(new Point(),element.RenderSize),r,r);
        clip.Freeze();
        element.Clip=clip;
    }
}
