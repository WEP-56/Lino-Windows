using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

// The only non-InPrivate target is an internally allocated native test UDF.
// There is no constructor accepting a normal profile or caller-supplied root.
internal sealed class ManagedWebViewProfileTarget
{
    private const string TemporaryPrefix="Lino-Managed-Temporary-";
    private const string FixturePrefix="Lino-Managed-Persistent-Fixture-";
    private readonly string? fixtureRoot;

    private ManagedWebViewProfileTarget(string folder,string? fixtureRoot=null)
    {
        Folder=Normalize(folder);
        this.fixtureRoot=fixtureRoot;
    }

    internal string Folder { get; }
    internal bool InPrivate=>fixtureRoot is null;
    internal bool DeleteOnRetirement=>InPrivate;

    internal static string FreshTemporaryFolder() =>
        Path.Combine(Path.GetTempPath(),TemporaryPrefix+Guid.NewGuid().ToString("N"));

    internal static ManagedWebViewProfileTarget Temporary(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("A dedicated temporary path is required.");
        return new ManagedWebViewProfileTarget(folder);
    }

    internal static ManagedWebViewProfileTarget AllocatePersistentFixture(Guid spaceId)
    {
        if (spaceId==Guid.Empty) throw new ArgumentException("A nonempty synthetic Space GUID is required.",nameof(spaceId));
        string root=Normalize(Directory.CreateTempSubdirectory(FixturePrefix).FullName);
        return new ManagedWebViewProfileTarget(Path.Combine(root,spaceId.ToString("N")),root);
    }

    internal void RequireStartPath()
    {
        string temp=Normalize(Path.GetTempPath());
        string name=Path.GetFileName(Folder);
        if (fixtureRoot is null)
        {
            if (string.Equals(Path.GetDirectoryName(Folder),temp,StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith(TemporaryPrefix,StringComparison.Ordinal) &&
                Guid.TryParseExact(name[TemporaryPrefix.Length..],"N",out _) &&
                !Directory.Exists(Folder) && !File.Exists(Folder)) return;
            throw new InvalidOperationException("The managed WebView UDF must be a fresh dedicated temporary path.");
        }

        if (!string.Equals(Path.GetDirectoryName(fixtureRoot),temp,StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(fixtureRoot).StartsWith(FixturePrefix,StringComparison.Ordinal) ||
            !string.Equals(Path.GetDirectoryName(Folder),fixtureRoot,StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(name,"N",out _) || !PlainDirectory(fixtureRoot) || !PlainDirectory(Folder))
            throw new InvalidOperationException("The normal managed fixture requires its already seeded, non-reparse synthetic Space UDF.");
    }

    internal bool Matches(CoreWebView2Environment environment) =>
        string.Equals(Normalize(environment.UserDataFolder),Folder,StringComparison.OrdinalIgnoreCase);

    internal bool Matches(CoreWebView2 core) =>
        core.Profile.IsInPrivateModeEnabled==InPrivate && Matches(core.Environment);

    private static bool PlainDirectory(string path) =>
        Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;

    private static string Normalize(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
