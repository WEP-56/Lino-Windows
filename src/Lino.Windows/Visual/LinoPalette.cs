namespace Lino.Windows;

// Opaque, neutral counterparts to Fluent's base, content and control layers.
// Only interaction accents carry a hue; these surfaces also work without a system backdrop.
internal sealed record LinoPalette(
    int Window, int Canvas, int Raised, int Inset, int Card, int Flyout,
    int Hover, int Selected, int Ink, int Secondary, int Tertiary, int Edge,
    int DropOutline, int DefaultAccent, int DangerText)
{
    internal static readonly LinoPalette Light = new(
        0xF3F3F3, 0xF9F9F9, 0xFFFFFF, 0xEDEDED, 0xFCFCFC, 0xFCFCFC,
        0xE9E9E9, 0xE3E3E3, 0x1B1B1B, 0x4C4C4C, 0x5B5B5B, 0xD8D8D8,
        0x848484, 0x005FB8, 0x98221D);
    internal static readonly LinoPalette Dark = new(
        0x202020, 0x262626, 0x303030, 0x2B2B2B, 0x2D2D2D, 0x2C2C2C,
        0x303030, 0x383838, 0xF5F5F5, 0xC8C8C8, 0xB5B5B5, 0x404040,
        0x777777, 0x60CDFF, 0xFFA69F);
    internal const int CaptionDanger = 0xB32427;

    internal int ResolveAccent(int preferred) =>
        Contrast(preferred, Window) >= 3 && Contrast(preferred, Canvas) >= 3 &&
        Contrast(preferred, Raised) >= 3 && Contrast(preferred, Inset) >= 3 &&
        Contrast(preferred, Card) >= 3 && Contrast(preferred, Flyout) >= 3 &&
        Contrast(preferred, Hover) >= 3 && Contrast(preferred, Selected) >= 3
            ? preferred : DefaultAccent;

    internal static int OnAccent(int accent) =>
        Contrast(accent, 0xFFFFFF) >= Contrast(accent, 0x000000) ? 0xFFFFFF : 0x000000;

    internal static double Luminance(int rgb)
    {
        static double Linear(int n)
        {
            double s = (n & 255) / 255.0;
            return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(rgb >> 16) + .7152 * Linear(rgb >> 8) + .0722 * Linear(rgb);
    }

    internal static double Contrast(int first, int second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a,b) + .05) / (Math.Min(a,b) + .05);
    }
}
