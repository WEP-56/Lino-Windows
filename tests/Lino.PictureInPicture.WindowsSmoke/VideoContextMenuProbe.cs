using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Lino.PasswordAutofill.WindowsSmoke;

namespace Lino.PictureInPicture.WindowsSmoke;

// Only observes default commands supplied by the real renderer context event.
// Does not guess a CommandId or select anything, and changes no product menu.
internal static class VideoContextMenuProbe
{
    internal sealed record Item(string Name, string Label, bool Enabled);

    internal static Task<Item[]> Observe(CoreWebView2 core, string document, string video)
    {
        var menu = new TaskCompletionSource<Item[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.ContextMenuRequested += (_, args) =>
        {
            if (core.Source != document ||
                args.ContextMenuTarget.Kind != CoreWebView2ContextMenuTargetKind.Video ||
                !args.ContextMenuTarget.IsRequestedForMainFrame || args.ContextMenuTarget.PageUri != document ||
                !args.ContextMenuTarget.HasSourceUri ||
                args.ContextMenuTarget.SourceUri != video) return;
            menu.TrySetResult(Read(args.MenuItems).ToArray());
            // The native click supplied these entries. Suppress showing the
            // fixture popup after capture; don't set SelectedCommandId.
            args.Handled = true;
        };
        return menu.Task;
    }

    private static IEnumerable<Item> Read(IEnumerable<CoreWebView2ContextMenuItem> items)
    {
        foreach (var item in items)
        {
            if (item.Kind == CoreWebView2ContextMenuItemKind.Separator) continue;
            yield return new Item(item.Name, item.Label, item.IsEnabled);
            if (item.Kind == CoreWebView2ContextMenuItemKind.Submenu)
                foreach (var child in Read(item.Children)) yield return child;
        }
    }

    internal static async Task Check(WebView2 view, nint hwnd, Task<Item[]> observed)
    {
        // Page CSS fixes the bare owned video at x:0..320 and y:0..180.
        // Require the point to hit an actual child HWND of this fixture's view.
        Point p = view.PointToScreen(new Point(160, 90));
        var point = new ScreenPoint((int)Math.Round(p.X), (int)Math.Round(p.Y));
        if (!OwnedDesktop.IsForeground(hwnd) || !IsOwnedChildAtPoint(hwnd, point) || !SetCursorPos(point.X, point.Y) ||
            !GetCursorPos(out var cursor) || (cursor.X != point.X || cursor.Y != point.Y) || !IsOwnedChildAtPoint(hwnd, cursor) ||
            !OwnedDesktop.IsForeground(hwnd))
            throw new FixtureUnsupported("could not target the exact owned foreground video point");
        Input[] click = [Mouse(0x0008), Mouse(0x0010)]; // RIGHTDOWN, RIGHTUP
        if (SendInput((uint)click.Length, click, Marshal.SizeOf<Input>()) != (uint)click.Length)
            throw new FixtureUnsupported("hosted desktop rejected fixture-owned right-click");
        Console.WriteLine("Context menu phase: sent native right-click on owned video");

        Item[] items;
        try { items = await observed.WaitAsync(TimeSpan.FromSeconds(7)); }
        catch (TimeoutException) { throw new FixtureUnsupported("no matching native video context menu was delivered"); }
        foreach (var item in items)
            Console.WriteLine($"Native video menu item: {item.Name} | {item.Label} | enabled={item.Enabled}");

        static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var candidates = items.Where(item => Normalize(item.Name) is "pictureinpicture" or "enterpictureinpicture" ||
            Normalize(item.Label) is "pictureinpicture" or "enterpictureinpicture").ToArray();
        Console.WriteLine(candidates.Length == 0
            ? "OBSERVED: no identifiable built-in Picture-in-Picture item in this runtime's synthetic video menu."
            : candidates.Any(item => item.Enabled)
                ? "OBSERVED: enabled built-in Picture-in-Picture item. Command was not invoked."
                : "OBSERVED: a built-in Picture-in-Picture item was present but unavailable.");
    }

    private static bool IsOwnedChildAtPoint(nint hwnd, ScreenPoint point)
    {
        var hit = WindowFromPoint(point);
        return hit != 0 && hit != hwnd && GetAncestor(hit, 2) == hwnd; // GA_ROOT
    }

    private static Input Mouse(uint flags) => new() { Kind = 0, Data = new() { Flags = flags } };

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint(int x, int y) { public int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Kind; public MouseInput Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
