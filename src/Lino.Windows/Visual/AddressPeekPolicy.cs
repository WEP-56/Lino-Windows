namespace Lino.Windows;

internal static class AddressPeekPolicy
{
    internal const double Band = 14, HoldDepth = 50, Slack = 8;
    internal const long DwellMs = 90, LeaveMs = 140;
    internal static bool IsAvailable(bool activeTab,bool toolbarShown,bool rightSidebar,bool fullscreen,bool ready)
        =>ready&&activeTab&&!toolbarShown&&rightSidebar&&!fullscreen;
    internal static bool AtTop(double x,double y,double width,double height)
        =>x>=0&&x<width&&y>=0&&y<Math.Min(height,Band);
    internal static bool InReach(double x,double y,double width,double height)
        =>x>=-Slack&&x<width+Slack&&y>=-Slack&&y<Math.Min(height,HoldDepth+Slack);
}
