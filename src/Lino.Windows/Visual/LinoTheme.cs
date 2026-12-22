using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace Lino.Windows;

/// <summary>Applies the same effective Windows theme to stock Fluent and app-owned chrome.</summary>
internal static class LinoTheme
{
    internal static bool IsDark { get; private set; }

    internal static void Apply(string? appearance)
    {
        if (Application.Current is not { } app) return;
        bool highContrast = SystemParameters.HighContrast;
        IsDark = highContrast
            ? LinoPalette.Luminance(Rgb(SystemColors.WindowColor)) < .45
            : appearance switch { "Light" => false, "Dark" => true, _ => SystemPrefersDark() };
#pragma warning disable WPF0001 // The WPF theme API remains experimental in .NET 10.
        var mode = highContrast ? ThemeMode.System : IsDark ? ThemeMode.Dark : ThemeMode.Light;
        if (app.ThemeMode != mode) app.ThemeMode = mode;
#pragma warning restore WPF0001

        // Do not bind a Brush.Color to framework resources. Some framework paints are overlays
        // with alpha; a SolidColorBrush in a local resource dictionary can also resolve a
        // different theme's color than a Window with a DWM backdrop. Publish opaque face/ink
        // pairs to App.Resources before building the first window and on each preference change.
        var p = IsDark ? LinoPalette.Dark : LinoPalette.Light;
        var resources = app.Resources;
        int accent = highContrast ? Rgb(SystemColors.HighlightColor) : p.ResolveAccent(Rgb(SystemColors.AccentColor));
        Set(p.Window, SystemColors.WindowColor, "LinoSurfaceWindow", "Shell", "BrowserBar");
        Set(p.Canvas, SystemColors.WindowColor, "LinoSurfaceCanvas", "Canvas");
        Set(p.Raised, SystemColors.WindowColor, "LinoSurfaceRaised", "Panel");
        Set(p.Inset, SystemColors.WindowColor, "LinoSurfaceInset", "AddressWell");
        // Address chrome is a recessed translucent neutral wash, not a raised opaque card.
        // Its tint follows the real Mica (and also composes correctly over solid fallback).
        SetColorBrush("LinoAddressRecessFill", highContrast ? SystemColors.WindowColor :
            Color.FromArgb(IsDark ? (byte)52 : (byte)17, 0, 0, 0));
        SetColorBrush("LinoAddressRecessHover", highContrast ? SystemColors.WindowColor :
            Color.FromArgb(IsDark ? (byte)38 : (byte)10, 0, 0, 0));
        SetColorBrush("LinoAddressRecessFocus", highContrast ? SystemColors.WindowColor :
            Color.FromArgb(IsDark ? (byte)28 : (byte)7, 0, 0, 0));
        if (highContrast) SetColorBrush("LinoAddressRecessEdge", SystemColors.WindowTextColor);
        else
        {
            // Dark inner lip, light lower rim: a one-pixel inset edge, no external effect.
            var top = Color.FromArgb(IsDark ? (byte)101 : (byte)53, 0, 0, 0);
            var middle = Color.FromArgb(IsDark ? (byte)27 : (byte)19, 0, 0, 0);
            var bottom = Color.FromArgb(IsDark ? (byte)27 : (byte)154, 255, 255, 255);
            if (resources["LinoAddressRecessEdge"] is not LinearGradientBrush old ||
                old.GradientStops.Count != 3 || old.GradientStops[0].Color != top ||
                old.GradientStops[1].Color != middle || old.GradientStops[2].Color != bottom)
            {
                var edge = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
                edge.GradientStops.Add(new GradientStop(top, 0));
                edge.GradientStops.Add(new GradientStop(middle, .52));
                edge.GradientStops.Add(new GradientStop(bottom, 1));
                edge.Freeze();
                resources["LinoAddressRecessEdge"] = edge;
            }
        }
        Set(p.Card, SystemColors.WindowColor, "LinoSurfaceCard");
        Set(p.Flyout, SystemColors.WindowColor, "LinoSurfaceFlyout");
        LinoMenuMaterial.Apply(resources,p,highContrast);
        Set(p.Hover, SystemColors.ControlColor, "LinoStateHover", "Hover");
        Set(p.Selected, SystemColors.HighlightColor, "LinoStateSelected", "Selected", "ActiveTab");
        Set(p.Ink, SystemColors.WindowTextColor, "LinoTextPrimary", "Ink", "WhiteInk");
        Set(p.Ink, SystemColors.HighlightTextColor, "ActiveTabInk");
        Set(p.Secondary, SystemColors.WindowTextColor, "LinoTextSecondary", "Secondary");
        Set(p.Tertiary, SystemColors.WindowTextColor, "LinoTextTertiary");
        Set(p.Edge, SystemColors.WindowTextColor, "LinoSeparator", "LinoCardStroke", "Faint", "Edge", "OmniboxEdge");
        Set(p.DropOutline, SystemColors.WindowTextColor, "DropOutline");
        Set(p.Inset, SystemColors.WindowColor, "DropWell");
        Set(accent, SystemColors.HighlightColor, "LinoFocus", "Accent", "LinoAccent");
        Set(LinoPalette.OnAccent(accent), SystemColors.HighlightTextColor, "LinoOnAccent");
        Set(LinoPalette.CaptionDanger, SystemColors.HighlightColor, "CaptionDanger");
        Set(0xFFFFFF, SystemColors.HighlightTextColor, "CaptionDangerInk");
        Set(p.DangerText, SystemColors.WindowTextColor, "LinoDangerText");

        if (highContrast && !resources.Contains("LinoHighContrastAliases"))
        {
            resources["LinoHighContrastAliases"] = true;
            resources["LinoOverlayShadow"] = new DropShadowEffect { Opacity = 0 };
            resources["LinoWorkspaceShadow"] = new DropShadowEffect { Opacity = 0 };
        }
        else if (!highContrast && resources.Contains("LinoHighContrastAliases"))
        {
            resources.Remove("LinoOverlayShadow");
            resources.Remove("LinoWorkspaceShadow");
            resources.Remove("LinoHighContrastAliases");
        }

        void SetColorBrush(string key, Color color)
        {
            if (resources[key] is SolidColorBrush current && current.Color == color) return;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }

        void Set(int rgb, Color contrast, params string[] keys)
        {
            var color = highContrast ? contrast : Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            foreach (string key in keys)
                if (resources[key] is not SolidColorBrush current || current.Color != color)
                    resources[key] = brush;
        }
    }

    private static int Rgb(Color color) => (color.R << 16) | (color.G << 8) | color.B;

    private static bool SystemPrefersDark()
    {
        try
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            return Registry.GetValue(key, "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return LinoPalette.Luminance(Rgb(SystemColors.WindowColor)) < .45;
        }
    }
}
