using System.Windows;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Extensions;

namespace Lino.Windows;

public partial class MainWindow
{
    private void BindControlledExtensionSettings()
    {
        if(privateMode)return;
        Surface.ControlledExtensions=profile.ControlledExtensions;
        Surface.UserExtensionsEnabledForSpace=raw=>!ExcludesPublicIntegrations &&
            Guid.TryParse(raw,out var id)&&profile.ExtensionPackageIdsAtStartup(id).Count>0&&!profile.IsManagedSpaceReserved(id);
        Surface.UserExtensionPackagesForSpace=raw=>!ExcludesPublicIntegrations &&
            Guid.TryParse(raw,out var id)&&!profile.IsManagedSpaceReserved(id)?profile.ExtensionPackageIdsAtStartup(id):[];
    }

    internal ControlledExtensionStore? ExtensionStore=>ExcludesPublicIntegrations?null:profile.ControlledExtensions;
    internal bool IsExtensionActiveSinceStartup(Guid id,string packageId)=>!ExcludesPublicIntegrations&&profile.ExtensionPackageIdsAtStartup(id).Contains(packageId);
    internal bool CanChangeControlledExtension(SpaceState target)=>
        ready&&!ExcludesPublicIntegrations&&profile.IsCurrentForManagedStartup&&
        session.Spaces.Contains(target)&&CanWriteWindowSpace(target.Id)&&!profile.IsManagedSpaceReserved(target.Id);

    internal bool TrySetControlledExtension(SpaceState target,string packageId,bool enabled)
    {
        if(!CanChangeControlledExtension(target)||ExtensionStore is not { } store)return false;
        if(enabled&&(BrowserWebRtcPolicy.IsEnabled(target.Preferences)||store.GetInstalledExtension(packageId) is null))return false;
        BrowserControlledExtensions.SetEnabled(target.Preferences,packageId,enabled);
        ProfileChanged();profile.Flush();return profile.IsCurrentForManagedStartup;
    }

    internal bool CanRemoveExtension(string packageId)=>
        !ExcludesPublicIntegrations && ready && profile.IsCurrentForManagedStartup &&
        session.Spaces.All(s=>!BrowserControlledExtensions.IsEnabled(s.Preferences,packageId)&&
            !IsExtensionActiveSinceStartup(s.Id,packageId));
}
