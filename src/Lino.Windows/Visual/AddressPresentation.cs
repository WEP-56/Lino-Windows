namespace Lino.Windows;

internal readonly record struct AddressPresentation(string Primary,string? Title)
{
    internal static AddressPresentation Format(string url,string? title,bool showFullUrl)
    {
        if(showFullUrl)return new(url,null);
        var host=Uri.TryCreate(url,UriKind.Absolute,out var parsed)&&parsed.Host.Length>0?parsed.Host:url;
        if(host.StartsWith("www.",StringComparison.OrdinalIgnoreCase))host=host[4..];
        var trimmed=title?.Trim();
        return new(host,string.IsNullOrEmpty(trimmed)?null:trimmed);
    }
}

internal static class AddressCapsuleLayout
{
    internal static double MaxAddressWidth(bool expandedSidebar) => expandedSidebar ? 560 : 620;

    internal static (double Left,double Right) Insets(double row,double navigation,double actions,double caption,bool expandedSidebar=false)
    {
        const double gap=6, usableWidth=210;
        // Navigation, address and menu now share one centered group. Only the
        // native caption is outside the group. Do not sacrifice editing width.
        double spare=Math.Max(0,row-navigation-actions-2*gap-usableWidth);
        double balance=expandedSidebar?0:Math.Min(Math.Max(0,caption),spare);
        return (gap+balance,gap);
    }
}
