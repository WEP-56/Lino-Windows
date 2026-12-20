using Lino.Windows;

int count = 0;
void Need(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    count++;
}
foreach (var (name,p) in new[] { ("Light",LinoPalette.Light), ("Dark",LinoPalette.Dark) })
{
    int[] surfaces = [p.Window, p.Canvas, p.Raised, p.Inset, p.Card, p.Flyout, p.Hover, p.Selected];
    Need(LinoPalette.Luminance(p.Window) < LinoPalette.Luminance(p.Canvas), $"{name}: window and content layers are inverted");
    Need(LinoPalette.Contrast(p.Window, p.Canvas) is > 1.02 and < 1.2, $"{name}: canvas must subtly distinguish from its window");
    Need(LinoPalette.Contrast(p.Window, p.Selected) > LinoPalette.Contrast(p.Window, p.Hover), $"{name}: selection must have stronger fill than hover");
    foreach (int surface in surfaces)
        foreach (int ink in new[] { p.Ink, p.Secondary, p.Tertiary, p.DangerText })
            Need(LinoPalette.Contrast(ink,surface) >= 4.5, $"{name}: insufficient text contrast {ink:X6}/{surface:X6}");
    foreach (int os in new[] { 0, 0xFFFFFF, 0x0078D4, 0xDFFC5C, 0x551170, p.Window, p.Selected })
    {
        int a = p.ResolveAccent(os);
        foreach (int surface in surfaces)
            Need(LinoPalette.Contrast(a,surface) >= 3, $"{name}: accent invisible on {surface:X6}");
        Need(LinoPalette.Contrast(a,LinoPalette.OnAccent(a)) >= 4.5, $"{name}: accent fill has unreadable ink");
    }
}
Need(LinoPalette.Luminance(LinoPalette.Light.Window)>LinoPalette.Luminance(LinoPalette.Dark.Window), "light/dark order");
Need(LinoPalette.Contrast(LinoPalette.CaptionDanger,0xFFFFFF)>=4.5, "white close glyph legibility");
Console.WriteLine($"{count} palette contrast checks passed.");
