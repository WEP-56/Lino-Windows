using Lino.Core.Privacy;

namespace Lino.Windows;

internal sealed partial class BrowserProfile
{
    private readonly ProxyTimeZoneSessionCache proxyTimeZones=new();

    internal string? CachedFixedProxyZone(Guid id)
    {
        var space=Session.Spaces.FirstOrDefault(s=>s.Id==id);
        if(space==null||disposed||stale||IsSpaceRendererBlocked(id)||
           !BrowserTimeDisplay.IsFollowingProxy(space.Preferences)||!BrowserTimeDisplay.CanFollowProxy(space.Preferences,Settings.SavedProxies))return null;
        try{return SavedProxyProfiles.Resolve(space.Preferences,Settings.SavedProxies) is {} route?proxyTimeZones.TryGet(id,route):null;}
        catch(FormatException){return null;}
    }

    internal async Task<string> ResolveFixedProxyTimeZoneAsync(Guid id,string endpoint)
    {
        save.Dispatcher.VerifyAccess();
        void RequireCurrent()
        {
            var space=Session.Spaces.FirstOrDefault(s=>s.Id==id);
            if(disposed||stale||space==null||IsSpaceRendererBlocked(id) ||
                !BrowserTimeDisplay.IsFollowingProxy(space.Preferences) ||
                !BrowserTimeDisplay.CanFollowProxy(space.Preferences,Settings.SavedProxies) ||
                SavedProxyProfiles.Resolve(space.Preferences,Settings.SavedProxies)!=endpoint)
                throw new InvalidOperationException("The opted-in fixed proxy route is no longer current.");
        }
        RequireCurrent();
        string zone=await proxyTimeZones.Resolve(id,endpoint,
            route=>ProxyTimeZoneProbe.ResolveAsync(route,CancellationToken.None));
        // An old connection result cannot be applied to a changed Space.
        RequireCurrent();
        return zone;
    }
}
