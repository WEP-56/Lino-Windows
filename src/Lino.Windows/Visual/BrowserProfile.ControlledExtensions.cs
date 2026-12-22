using System.IO;
using Lino.Core.Privacy;
using Lino.Windows.Extensions;

namespace Lino.Windows;

internal sealed partial class BrowserProfile
{
    // One shared admitted package set across normal windows. A running browser
    // process must not change its environment options; native-compatible hot changes update only this set after verification.
    private readonly Dictionary<Guid,IReadOnlySet<string>> extensionSpacesAtStartup=[];
    internal ControlledExtensionStore? ControlledExtensions { get; private set; }

    private void InitializeControlledExtensions(string databasePath)
    {
        if(databasePath==":memory:")return;
        var data=Path.GetDirectoryName(Path.GetFullPath(databasePath))
            ?? throw new InvalidOperationException("Browser data directory is unavailable.");
        ControlledExtensions=new ControlledExtensionStore(Path.Combine(data,"ControlledExtensions"));
        foreach(var space in Session.Spaces)
            extensionSpacesAtStartup[space.Id]=BrowserControlledExtensions.EnabledPackageIds(space.Preferences);
    }
    internal IReadOnlySet<string> ExtensionPackageIdsAtStartup(Guid id)=>
        extensionSpacesAtStartup.GetValueOrDefault(id) ?? System.Collections.Frozen.FrozenSet<string>.Empty;
    internal bool ExtensionEnabledAtStartup(Guid id)=>ExtensionPackageIdsAtStartup(id).Count>0;
    private readonly HashSet<Guid> failedExtensionLifecycles=[];
    internal void SetActiveExtensionPackages(Guid spaceId,IReadOnlyCollection<string> packages)
    {
        System.Windows.Application.Current.Dispatcher.VerifyAccess();
        extensionSpacesAtStartup[spaceId]=packages.ToHashSet(StringComparer.Ordinal);
    }
    internal bool ExtensionLifecycleFailed(Guid id)=>failedExtensionLifecycles.Contains(id);
    internal void BlockFailedExtensionLifecycle(Guid id)=>failedExtensionLifecycles.Add(id);
}