using System.Windows;
using System.Windows.Media;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lino.MenuAcrylic.ProductWindowsSmoke")]

namespace Lino.Windows;

/// <summary>
/// Opaque Fluent flyout material fallback. WPF's stock ContextMenu owns a
/// per-pixel (layered) Popup, not a WinUI DesktopAcrylicBackdrop surface.
/// Keep that native popup and its built-in keyboard, focus, layout and automation.
/// </summary>
internal static class LinoMenuMaterial
{
    private static readonly string[] SurfaceKeys = ["ContextMenuBackground","FlyoutBackground"];
    private static readonly string[] EdgeKeys = ["ContextMenuBorderBrush","FlyoutBorderBrush"];

    internal static void Apply(ResourceDictionary resources,LinoPalette palette,bool highContrast)
    {
        if (highContrast)
        {
            // Let WPF's stock high-contrast theme resolve its own native brushes.
            foreach (var key in SurfaceKeys.Concat(EdgeKeys)) resources.Remove(key);
            return;
        }
        // Both root ContextMenu and stock submenu use the same raised opaque
        // surface; the framework retains its own item, separator and input styles.
        Publish(palette.Flyout,SurfaceKeys);
        Publish(palette.Edge,EdgeKeys);

        void Publish(int rgb,string[] keys)
        {
            var color=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
            var brush=new SolidColorBrush(color);
            brush.Freeze();
            foreach(var key in keys)
                if(resources[key] is not SolidColorBrush current || current.Color!=color)
                    resources[key]=brush;
        }
    }
}
