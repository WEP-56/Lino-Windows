namespace Lino.Windows;

internal static class RailPeekPolicy
{
    internal const double Inset = 6, Edge = 10, Slack = 8, MinWidth = 260, MaxWidth = 480;
    internal const long DwellMs = 90, LeaveMs = 140;
    internal static double Width(double requested,double available)
    {
        if(!double.IsFinite(requested))requested=MinWidth;
        if(!double.IsFinite(available))available=MinWidth;
        return Math.Clamp(requested,MinWidth,Math.Max(MinWidth,Math.Min(MaxWidth,available*.35)));
    }
    internal static double X(double available,double width,bool right)=>right?Math.Max(Inset,available-width-Inset):Inset;
    internal static bool AtEdge(double x,double y,double width,double height,bool right)
        =>y>=0&&y<height&&(right?x>=width-Edge&&x<width:x>=0&&x<Edge);
    internal static bool InReach(double x,double y,double width,double height,double railWidth,bool right)
        =>y>=-Slack&&y<height+Slack&&(right?x>=width-railWidth-Inset-Slack&&x<width+Slack:x>=-Slack&&x<railWidth+Inset+Slack);
    internal static bool Elapsed(long? since,long now,long interval)=>since.HasValue&&now-since.Value>=interval;
}
