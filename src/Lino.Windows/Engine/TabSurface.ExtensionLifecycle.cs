using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal sealed record ExtensionLifecycleTarget(CoreWebView2Profile Profile,string ProfilePath,uint BrowserProcessId);

    // Caller holds the shared BrowserProfile renderer lease. Every live
    // ordinary controller for this Space must agree on one native profile/PID.
    // No environment is created merely to perform a settings operation.
    internal bool TryGetExtensionLifecycleTarget(string spaceId,out ExtensionLifecycleTarget? target) =>
        TryGetExtensionLifecycleTargetCore(spaceId,out target,false);
    internal bool TryGetExtensionLifecycleTargetForCleanup(string spaceId,out ExtensionLifecycleTarget? target) =>
        TryGetExtensionLifecycleTargetCore(spaceId,out target,true);
    bool TryGetExtensionLifecycleTargetCore(string spaceId,out ExtensionLifecycleTarget? target,bool protectedCleanup)
    {
        VerifyAccess();
        target=null;
        if(disposed||managedOnly||IsEphemeralSpace?.Invoke(spaceId)==true||HasPendingNativeWork(spaceId))return false;
        if(!extensionModes.TryGetValue(spaceId,out var mode))return true;
        if(mode!=SpaceExtensionMode.ControlledUser&&!(protectedCleanup&&mode==SpaceExtensionMode.WebRtcGuard))return false;
        var expected=NormalizedPath(SpaceProfileFolder(spaceId));
        foreach(var page in pages.Values.Where(p=>p.SpaceId==spaceId&&!p.PrivateMode&&!p.Closed))
        {
            if(page.Core is not { } core)continue;
            var path=NormalizedPath(core.Profile.ProfilePath);
            if(core.Profile.IsInPrivateModeEnabled||core.BrowserProcessId==0||
                !StringComparer.OrdinalIgnoreCase.Equals(expected,NormalizedPath(core.Environment.UserDataFolder))||
                !(StringComparer.OrdinalIgnoreCase.Equals(path,expected)||
                  path.StartsWith(expected+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))return false;
            if(target!=null&&(target.BrowserProcessId!=core.BrowserProcessId||
                !StringComparer.OrdinalIgnoreCase.Equals(target.ProfilePath,path)))return false;
            target??=new(core.Profile,path,core.BrowserProcessId);
        }
        return true;
    }

    internal void ApplyExtensionInventory(string spaceId,IReadOnlyDictionary<string,string> enabled)
    {
        VerifyAccess();
        if(disposed||managedOnly)return;
        foreach(var page in pages.Values.Where(p=>p.SpaceId==spaceId&&!p.PrivateMode&&!p.Closed).ToArray())
        {
            page.ControlledExtensionIds=enabled;
            if(page.OptionsPackageId is { } options&&!enabled.ContainsKey(options))
            {
                // A disabled extension must not keep an executing options page.
                // Leave its tab model intact; retry after enabling can reopen it.
                page.NativeInvalid=true;
                page.Loading=false;
                page.Error="This extension is disabled in this Space.";
                try{page.View.Dispose();}catch(COMException){}
                if(ReferenceEquals(page,selected))Emit(page);
            }
        }
    }

    internal void FailExtensionLifecycle(string spaceId)
    {
        VerifyAccess();
        if(disposed||managedOnly)return;
        foreach(var page in pages.Values.Where(p=>p.SpaceId==spaceId&&!p.PrivateMode&&!p.Closed).ToArray())
        {
            page.ControlledExtensionIds=new Dictionary<string,string>();
            page.NativeInvalid=true;
            page.Loading=false;
            page.Error="Extension synchronization could not be verified. Restart Lino before reopening this Space.";
            try{page.View.Dispose();}catch(COMException){}
            if(ReferenceEquals(page,selected))Emit(page);
        }
    }
}
