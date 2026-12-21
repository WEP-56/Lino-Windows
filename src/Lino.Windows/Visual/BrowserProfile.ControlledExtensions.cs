using System.IO;
using Lino.Core.Privacy;
using Lino.Windows.Extensions;

namespace Lino.Windows;

internal sealed partial class BrowserProfile
{
    // One frozen snapshot shared by all normal windows. A running browser
    // process must not change its environment options.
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
}