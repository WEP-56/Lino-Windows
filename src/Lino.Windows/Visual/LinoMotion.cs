using System.Windows;
using System.Windows.Media.Animation;

namespace Lino.Windows;

/// <summary>Shared Fluent chrome timings for control, popup and panel interactions.</summary>
internal static class LinoMotion
{
    internal const int Control = 105;
    internal const int Reveal = 220;
    internal const int Dismiss = 140;
    internal const int PanelReveal = 220;
    internal const int PanelDismiss = 140;
    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    internal static Duration Ms(double milliseconds) => new(TimeSpan.FromMilliseconds(milliseconds));

    // The caller sets the final base value so no completed clock pins visual state.
    internal static DoubleAnimation Tween(double from, double to, int milliseconds) => new(from,to,Ms(milliseconds))
    {
        FillBehavior = FillBehavior.Stop,
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };

    internal static void FadeTo(UIElement element, double final)
    {
        double from=element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty,null);
        element.SetCurrentValue(UIElement.OpacityProperty,final);
        if(Enabled && Math.Abs(from-final)>.001)
            element.BeginAnimation(UIElement.OpacityProperty,Tween(from,final,final>from?Control:Dismiss));
    }

    internal static void RevealOpacity(UIElement element, double initial, int milliseconds = Reveal)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if(Enabled) element.BeginAnimation(UIElement.OpacityProperty,Tween(initial,element.Opacity,milliseconds));
    }
}
