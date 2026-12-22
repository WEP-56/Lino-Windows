using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Lino.Windows.Extensions;

namespace Lino.Windows;

internal enum ExtensionChangeResult { Failed, Applied, RestartRequired }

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
        session.Spaces.Contains(target)&&CanWriteWindowSpace(target.Id)&&!profile.IsManagedSpaceReserved(target.Id)&&
        !profile.ExtensionLifecycleFailed(target.Id);

    MainWindow[] ExtensionLifecycleWindows()=>Application.Current.Windows.OfType<MainWindow>()
        .Where(window=>window.profile==profile&&!window.ExcludesPublicIntegrations).ToArray();

    bool TryCollectExtensionLifecycleTarget(Guid id,out TabSurface.ExtensionLifecycleTarget? target)
    {
        target=null;
        if(profile.HasPendingNativeSpaceWork(id))return false;
        foreach(var window in ExtensionLifecycleWindows())
        {
            if(!window.Surface.TryGetExtensionLifecycleTarget(id.ToString(),out var candidate))return false;
            if(candidate==null)continue;
            if(target!=null&&(candidate.BrowserProcessId!=target.BrowserProcessId||
                !StringComparer.OrdinalIgnoreCase.Equals(candidate.ProfilePath,target.ProfilePath)))return false;
            target??=candidate;
        }
        return target!=null;
    }

    async Task RefreshExtensionLifecycleWindowsAsync()
    {
        foreach(var window in ExtensionLifecycleWindows())
            await window.RefreshExtensionPresentationAsync();
    }

    // Preferences remain the next-start intent. Only an exact live native
    // profile (already extension-capable) may update the shared current set.
    internal async Task<ExtensionChangeResult> TrySetControlledExtensionAsync(SpaceState target,string packageId,bool enabled)
    {
        VerifyAccess();
        if(!CanChangeControlledExtension(target)||ExtensionStore is not { } store)return ExtensionChangeResult.Failed;
        if(enabled&&(BrowserWebRtcPolicy.IsEnabled(target.Preferences)||store.GetInstalledExtension(packageId) is null))
            return ExtensionChangeResult.Failed;
        var id=target.Id;
        var key=id.ToString();
        var beforeIntent=BrowserControlledExtensions.EnabledPackageIds(target.Preferences);
        var beforeActive=profile.ExtensionPackageIdsAtStartup(id);
        var draft=new Dictionary<string,string>(target.Preferences,StringComparer.Ordinal);
        BrowserControlledExtensions.SetEnabled(draft,packageId,enabled);
        var desired=BrowserControlledExtensions.EnabledPackageIds(draft);

        bool SaveIntent()
        {
            if(!CanChangeControlledExtension(target)||!beforeIntent.SetEquals(BrowserControlledExtensions.EnabledPackageIds(target.Preferences))||
                desired.Count>0&&BrowserWebRtcPolicy.IsEnabled(target.Preferences))return false;
            BrowserControlledExtensions.SetEnabled(target.Preferences,packageId,enabled);
            profile.Flush();
            if(profile.IsCurrentForManagedStartup)return true;
            BrowserControlledExtensions.SetEnabled(target.Preferences,packageId,beforeIntent.Contains(packageId));
            return false;
        }

        if(beforeActive.SetEquals(desired))
        {
            if(!SaveIntent())return ExtensionChangeResult.Failed;
            ProfileChanged();
            return ExtensionChangeResult.Applied;
        }

        if(profile.TryBlockSpaceRenderers(id) is not { } lease)return ExtensionChangeResult.Failed;
        ExtensionChangeResult result=ExtensionChangeResult.Failed;
        bool actionGate=false, nativeStarted=false;
        TabSurface.ExtensionLifecycleTarget? native=null;
        try
        {
            if(!TryCollectExtensionLifecycleTarget(id,out native))
            {
                // No compatible live controller. Never start one just for a
                // settings edit, or change the environment capability mid-process.
                if(SaveIntent())result=ExtensionChangeResult.RestartRequired;
            }
            else
            {
                foreach(var window in ExtensionLifecycleWindows())window.Surface.CloseExtensionPresentation(key);
                actionGate=await TabSurface.WaitExtensionActionGateAsync(CancellationToken.None);
                if(actionGate && CanChangeControlledExtension(target) &&
                    beforeIntent.SetEquals(BrowserControlledExtensions.EnabledPackageIds(target.Preferences)) &&
                    TryCollectExtensionLifecycleTarget(id,out var recaptured) && recaptured!=null &&
                    recaptured.BrowserProcessId==native!.BrowserProcessId &&
                    StringComparer.OrdinalIgnoreCase.Equals(recaptured.ProfilePath,native.ProfilePath))
                {
                    native=recaptured;
                    nativeStarted=true;
                    var sync=store.ReconcileProfileAsync(native.Profile,desired,CancellationToken.None);
                    profile.TrackNativeSpaceWork(id,sync);
                    var confirmed=await sync;
                    if(!desired.SetEquals(confirmed.Keys))
                        throw new InvalidOperationException("The verified extension inventory does not match.");
                    foreach(var window in ExtensionLifecycleWindows())window.Surface.ApplyExtensionInventory(key,confirmed);
                    if(!SaveIntent())throw new InvalidOperationException("The verified extension settings could not be committed.");
                    profile.SetActiveExtensionPackages(id,desired);
                    result=ExtensionChangeResult.Applied;
                }
            }
        }
        catch(Exception e) when(ExtensionFailure(e)||e is COMException or OperationCanceledException)
        {
            // Native operations are not transactional. Restore the prior exact
            // enabled inventory before permitting any tab to resume navigation.
            if(nativeStarted&&native!=null)
            {
                try
                {
                    var restore=store.ReconcileProfileAsync(native.Profile,beforeActive,CancellationToken.None);
                    profile.TrackNativeSpaceWork(id,restore);
                    var restored=await restore;
                    if(!beforeActive.SetEquals(restored.Keys))throw new InvalidOperationException("Extension rollback mismatch.");
                    profile.SetActiveExtensionPackages(id,beforeActive);
                    foreach(var window in ExtensionLifecycleWindows())window.Surface.ApplyExtensionInventory(key,restored);
                }
                catch(Exception rollback) when(ExtensionFailure(rollback)||rollback is COMException or OperationCanceledException)
                {
                    profile.BlockFailedExtensionLifecycle(id);
                    foreach(var window in ExtensionLifecycleWindows())window.Surface.FailExtensionLifecycle(key);
                }
            }
        }
        finally
        {
            if(actionGate)TabSurface.ReleaseExtensionActionGate();
            lease.Dispose();
        }
        if(result!=ExtensionChangeResult.Failed)
        {
            if(ready)ProfileChanged();
            await RefreshExtensionLifecycleWindowsAsync();
        }
        return result;
    }

    internal bool HasExtensionProfileBinding(Guid id,string packageId)
    {
        if(ExtensionStore is not { } store)return false;
        try{return store.HasPackageBinding(Path.Combine(Surface.ProfileRoot,id.ToString("N")),packageId);}
        catch(Exception ex) when(ExtensionFailure(ex)){return true;}
    }

    // Explicit destructive cleanup only, separate from ordinary disable.
    internal async Task<ExtensionChangeResult> TryRemoveDisabledExtensionCopyAsync(SpaceState target,string packageId)
    {
        VerifyAccess();
        if(!CanChangeControlledExtension(target)||ExtensionStore is not {} store||
            BrowserControlledExtensions.IsEnabled(target.Preferences,packageId)||
            IsExtensionActiveSinceStartup(target.Id,packageId))return ExtensionChangeResult.Failed;
        if(!HasExtensionProfileBinding(target.Id,packageId))return ExtensionChangeResult.Applied;
        var id=target.Id;
        var key=id.ToString();
        if(profile.TryBlockSpaceRenderers(id) is not {} lease)return ExtensionChangeResult.Failed;
        bool gate=false;
        try
        {
            if(!TryCollectExtensionLifecycleTarget(id,out var native)||native==null)
                return ExtensionChangeResult.RestartRequired; // Open this Space with extensions-capable native environment and retry.
            foreach(var window in ExtensionLifecycleWindows())window.Surface.CloseExtensionPresentation(key);
            gate=await TabSurface.WaitExtensionActionGateAsync(CancellationToken.None);
            if(!gate||!CanChangeControlledExtension(target)||BrowserControlledExtensions.IsEnabled(target.Preferences,packageId)||
                IsExtensionActiveSinceStartup(id,packageId))return ExtensionChangeResult.Failed;
            if(!TryCollectExtensionLifecycleTarget(id,out var recaptured)||recaptured==null||
                recaptured.BrowserProcessId!=native.BrowserProcessId||
                !StringComparer.OrdinalIgnoreCase.Equals(recaptured.ProfilePath,native.ProfilePath))return ExtensionChangeResult.Failed;
            var work=store.RemoveDisabledProfileExtensionAsync(recaptured.Profile,packageId,CancellationToken.None);
            profile.TrackNativeSpaceWork(id,work);
            await work;
            return store.HasPackageBinding(Path.Combine(Surface.ProfileRoot,id.ToString("N")),packageId)?
                ExtensionChangeResult.Failed:ExtensionChangeResult.Applied;
        }
        catch(Exception e) when(ExtensionFailure(e)||e is COMException or OperationCanceledException)
        {return ExtensionChangeResult.Failed;}
        finally
        {
            if(gate)TabSurface.ReleaseExtensionActionGate();
            lease.Dispose();
        }
    }

    internal bool CanRemoveExtension(string packageId)
    {
        if(ExcludesPublicIntegrations||!ready||!profile.IsCurrentForManagedStartup||ExtensionStore is not {} store||
            !session.Spaces.All(s=>!BrowserControlledExtensions.IsEnabled(s.Preferences,packageId)&&
                !IsExtensionActiveSinceStartup(s.Id,packageId)))return false;
        try{return !store.HasPackageBinding(packageId);}
        catch(Exception ex) when(ExtensionFailure(ex)){return false;}
    }
    private bool CanDeleteSpaceWithExtensions(Guid id)
    {
        if(privateMode)return true;
        if(profile.IsSpaceRendererBlocked(id)||profile.HasPendingNativeSpaceWork(id))return false;
        try { return ExtensionStore?.HasProfileBinding(Path.Combine(Surface.ProfileRoot,id.ToString("N")))!=true; }
        catch(Exception ex) when(ExtensionFailure(ex)){return false;}
    }
}