using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Lino.Windows;

internal static class ToolWindowAppearance
{
    internal static void Apply(Window window)
    {
        // Leave the native window's theme, frame, and backdrop to Application.ThemeMode.
        // Only the Lino-specific toggle lives in this window's resource scope.
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LinoBrowser;component/Library/ToolWindowChrome.xaml")
        });
        TextElement.SetFontFamily(window,new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"));
        window.UseLayoutRounding = true;
        ToolWindowBackdrop.Attach(window);
    }
}
