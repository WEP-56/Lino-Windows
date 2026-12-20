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
    internal static (double Left,double Right) Insets(double row,double navigation,double actions,double caption)
    {
        const double gap=6, usableWidth=210;
        // Menu belongs to the centered group; only caption and navigation sit outside it.
        double imbalance=caption-navigation;
        double spare=Math.Max(0,row-navigation-actions-2*gap-usableWidth);
        double balance=Math.Min(Math.Abs(imbalance),spare);
        return (gap+(imbalance>0?balance:0),gap+(imbalance<0?balance:0));
    }
}
