using System.Globalization;

namespace Lino.Core;

public enum DownloadDateGroup { Today, Yesterday, ThisWeek, LastWeek, TwoWeeks, LastMonth, TwoMonths, ThreeMonths, SixMonths, LastYear, Older }

public static class DownloadHistory
{
    public static string FileName(string? path)
    {
        if(string.IsNullOrEmpty(path))return "";
        return path[(Math.Max(path.LastIndexOf('/'),path.LastIndexOf('\\'))+1)..];
    }

    public static DownloadDateGroup DateGroup(DateTime localTime,DateTime today,DayOfWeek weekStart)
    {
        today=today.Date;
        var week=today.AddDays(-((int)today.DayOfWeek-(int)weekStart+7)%7);
        if(localTime>=today)return DownloadDateGroup.Today;
        if(localTime>=today.AddDays(-1))return DownloadDateGroup.Yesterday;
        if(localTime>=week)return DownloadDateGroup.ThisWeek;
        if(localTime>=week.AddDays(-7))return DownloadDateGroup.LastWeek;
        if(localTime>=week.AddDays(-14))return DownloadDateGroup.TwoWeeks;
        if(localTime>=today.AddMonths(-1))return DownloadDateGroup.LastMonth;
        if(localTime>=today.AddMonths(-2))return DownloadDateGroup.TwoMonths;
        if(localTime>=today.AddMonths(-3))return DownloadDateGroup.ThreeMonths;
        if(localTime>=today.AddMonths(-6))return DownloadDateGroup.SixMonths;
        return localTime>=today.AddYears(-1)?DownloadDateGroup.LastYear:DownloadDateGroup.Older;
    }

    public static double Fraction(long bytes,long? total)=>total is >0?Math.Clamp((double)bytes/total.Value,0,1):0;

    public static string FormatBytes(long bytes)
    {
        double v=Math.Max(0,bytes);
        string[] units=["B","KB","MB","GB","TB"];
        int unit=0;
        for(; v>=1024 && unit<units.Length-1;unit++)v/=1024;
        return v.ToString(unit==0?"0":"0.#",CultureInfo.CurrentCulture)+" "+units[unit];
    }
}
