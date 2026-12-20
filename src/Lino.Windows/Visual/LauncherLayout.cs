namespace Lino.Windows;

internal readonly record struct LauncherLayout(double Inset,double Width,double Top,double ResultsHeight,double HeroTop,double ShortcutsTop)
{
    internal const double MaxLauncherWidth=560;

    internal static LauncherLayout Measure(double width,double height,bool home)
    {
        width=double.IsFinite(width)?Math.Max(0,width):0;
        height=double.IsFinite(height)?Math.Max(0,height):0;
        double inset=width<360?12:24;
        double top=home?Math.Clamp(height*.30,128,232):Math.Clamp(height-190,24,236);
        double hero=home?top-96:0;
        return new LauncherLayout(inset,Math.Clamp(width-2*inset,0,MaxLauncherWidth),top,
            Math.Clamp(height-top-68,28,320),hero,top+64);
    }
}
