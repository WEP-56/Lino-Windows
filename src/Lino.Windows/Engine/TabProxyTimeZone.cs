using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lino.ProxyTimeZone.WindowsSmoke")]

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal Func<string,string,Task<string>>? ResolveProxyTimezoneAsync {get;set;}
    internal Func<string,string,string?>? LanguageForResolvedProxyZone {get;set;}
    private readonly Dictionary<string,(string Endpoint,string Zone)> preparedProxyZones=new();

    private async Task PrepareProxyTimeZoneAsync(string spaceId,string? route,string? exceptions,CoreWebView2EnvironmentOptions options)
    {
        preparedProxyZones.Remove(spaceId);
        if(TimeDisplayZoneForSpace?.Invoke(spaceId)!=BrowserTimeDisplay.FollowProxyExit)return;
        if(IsEphemeralSpace?.Invoke(spaceId)==true || IsSpaceRendererBlocked?.Invoke(spaceId)==true ||
            !BrowserTimeDisplay.IsEligibleProxy(route,exceptions) || route is null ||
            ResolveProxyTimezoneAsync is null)
            throw new InvalidOperationException("Following exit time requires an opted-in fixed HTTP or SOCKS5 proxy without direct exceptions.");
        var probe=ResolveProxyTimezoneAsync(spaceId,route);
        TrackNativeWork(spaceId,probe);
        string zone=await probe;
        if(!BrowserTimeDisplay.IsResolvedProxyZoneSupported(zone) || IsSpaceRendererBlocked?.Invoke(spaceId)==true ||
            TimeDisplayZoneForSpace?.Invoke(spaceId)!=BrowserTimeDisplay.FollowProxyExit ||
            ProxyForSpace?.Invoke(spaceId)!=route || FixedProxyExceptionsForSpace?.Invoke(spaceId)!=null)
            throw new InvalidOperationException("The selected proxy time zone is not available for this Space.");
        preparedProxyZones[spaceId]=(route,zone);
        if(LanguageForResolvedProxyZone?.Invoke(spaceId,zone) is {} language)options.Language=language;
    }

    private Task ApplyPreparedTimeZoneAsync(CoreWebView2 core,string spaceId,string requested,CancellationToken token,Action targetFailure)
    {
        string zone=ResolvePreparedTimeZone(spaceId,requested);
        return WebsiteTimeDisplay.ApplyAsync(core,zone,token,requested==BrowserTimeDisplay.FollowProxyExit,targetFailure);
    }

    private string ResolvePreparedTimeZone(string spaceId,string requested)
    {
        if(requested!=BrowserTimeDisplay.FollowProxyExit)return requested;
        if(preparedProxyZones.TryGetValue(spaceId,out var result) &&
            ProxyForSpace?.Invoke(spaceId)==result.Endpoint && FixedProxyExceptionsForSpace?.Invoke(spaceId)==null &&
            BrowserTimeDisplay.IsResolvedProxyZoneSupported(result.Zone))return result.Zone;
        throw new InvalidOperationException("The current fixed proxy exit time zone is unavailable.");
    }
}
