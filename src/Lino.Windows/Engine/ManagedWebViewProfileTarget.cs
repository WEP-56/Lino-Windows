using System.IO;
using System.Text.Json;
using System.Windows;
using Lino.Core.Privacy;
using Lino.Windows.Privacy;
using Microsoft.Data.Sqlite;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Lino.Windows.Engine;

// No path-taking API for persistent managed targets. Product activation is
// staged behind the actual app's durable reservation and existing UDF.
internal sealed class ManagedWebViewProfileTarget
{
    private const string TemporaryPrefix="Lino-Managed-Temporary-";
    private const string FixturePrefix="Lino-Managed-Persistent-Fixture-";
    // The real App dispatcher's thread owns the set; the app mutex covers
    // cooperating windows/processes for this Windows user's durable profile.
    private static readonly HashSet<Guid> persistentLeases=[];
    private readonly string? fixtureRoot;
    private readonly BrowserProfile? persistentProfile;
    private readonly Guid persistentSpace;
    private readonly ManagedStartupRoute? persistentRoute;
    private bool hasPersistentLease;

    private ManagedWebViewProfileTarget(string folder,string? fixtureRoot=null,BrowserProfile? profile=null,
        Guid space=default,ManagedStartupRoute? route=null)
    {
        Folder=Normalize(folder);
        this.fixtureRoot=fixtureRoot;
        persistentProfile=profile;
        persistentSpace=space;
        persistentRoute=route;
    }

    internal string Folder { get; }
    internal bool IsPersistentFixture=>fixtureRoot is not null;
    internal Guid FixtureSpaceId=>IsPersistentFixture ? persistentSpace : throw new InvalidOperationException("Expected a synthetic persistent target.");
    internal string FixtureProfileRoot=>fixtureRoot is { } root && PlainDirectory(root) ? root :
        throw new InvalidOperationException("Expected the owned synthetic fixture root.");
    internal string FixtureDatabasePath
    {
        get
        {
            string path=Path.Combine(FixtureProfileRoot,"synthetic-browser.db");
            if (Directory.Exists(path) || File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("The synthetic database path cannot be redirected.");
            return path;
        }
    }
    internal bool InPrivate=>fixtureRoot is null && persistentProfile is null;
    internal bool DeleteOnRetirement=>InPrivate;
    // The ordinary controller leaves its option name empty. "Default" is a
    // physical profile directory, not a named profile to set in the option.
    internal string? RequiredProfileName=>persistentProfile is null?null:string.Empty;

    internal static (ManagedWebViewProfileTarget Target,SavedProxyProfile Route) ReservePersistent(Guid spaceId)
    {
        var reserved=ReservePersistentPlan(spaceId,allowChain:false);
        return (reserved.Target,reserved.Route.First);
    }

    internal static (ManagedWebViewProfileTarget Target,ManagedStartupRoute Route) ReservePersistentPlan(Guid spaceId,
        bool allowChain,bool allowAdvanced=false,bool allowMixed=false)
    {
        if(spaceId==Guid.Empty || Application.Current is not App app)
            throw new InvalidOperationException("A reserved Space in the running browser is required.");
        app.Dispatcher.VerifyAccess();
        var profile=app.Profile;
        var route=ResolveReservation(profile,spaceId,allowChain,allowAdvanced,allowMixed)
            ?? throw new InvalidOperationException("The reserved Space no longer has its exact saved managed route.");
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!Path.IsPathFullyQualified(local))
            throw new InvalidOperationException("The durable browser profile requires local application data.");
        // Match normal TabSurface.ProfileRoot and SpaceProfileFolder(Guid).
        string root=Path.Combine(local,"LinoBrowser","WebView2");
        var target=new ManagedWebViewProfileTarget(Path.Combine(root,spaceId.ToString("N")),
            profile:profile,space:spaceId,route:route);
        target.RequirePersistentPath();
        if(!persistentLeases.Add(spaceId))
            throw new InvalidOperationException("The reserved Space already has a managed browser.");
        target.hasPersistentLease=true;
        return (target,route);
    }

    internal bool IsReservationCurrent()
    {
        if(persistentProfile is null) return true;
        return Application.Current is App app && app.Dispatcher.CheckAccess() && hasPersistentLease &&
            ReferenceEquals(app.Profile,persistentProfile) &&
            ResolveReservation(persistentProfile,persistentSpace,persistentRoute?.Second is not null,persistentRoute?.AdvancedNode is not null,persistentRoute?.MixedChain is not null) is { } route && route==persistentRoute;
    }

    internal void ReleasePersistentLease()
    {
        if(!hasPersistentLease) return;
        Application.Current.Dispatcher.VerifyAccess();
        hasPersistentLease=false;
        persistentLeases.Remove(persistentSpace);
    }

    internal bool HasReservedPersistentLease=>persistentProfile is not null && hasPersistentLease;
    internal bool OwnsReservedPersistentSpace(Guid spaceId)=>hasPersistentLease && persistentSpace==spaceId;

    private static ManagedStartupRoute? ResolveReservation(BrowserProfile profile,Guid spaceId,bool allowChain,bool allowAdvanced=false,bool allowMixed=false)
    {
        if(!profile.IsCurrentForManagedStartup || profile.HasRequestedSpaceEnvironment(spaceId) ||
           profile.HasPendingNativeSpaceWork(spaceId)) return null;
        try
        {
            return profile.Store.ReadManagedStartupRoutePlan(profile.Session,profile.Settings,spaceId,allowChain,allowAdvanced,allowMixed);
        }
        catch(Exception error) when(error is SqliteException or IOException or UnauthorizedAccessException or
            InvalidOperationException or FormatException or JsonException or InvalidCastException or OverflowException)
        {
            // A durable read failure is a denial, not a reason to use the
            // cached route, clear the reservation, or start a normal renderer.
            return null;
        }
    }

    internal static string FreshTemporaryFolder() =>
        Path.Combine(Path.GetTempPath(),TemporaryPrefix+Guid.NewGuid().ToString("N"));

    internal static ManagedWebViewProfileTarget Temporary(string folder)
    {
        if(!Path.IsPathFullyQualified(folder)) throw new ArgumentException("A dedicated temporary path is required.");
        return new ManagedWebViewProfileTarget(folder);
    }

    internal static ManagedWebViewProfileTarget AllocatePersistentFixture(Guid spaceId)
    {
        if(spaceId==Guid.Empty) throw new ArgumentException("A nonempty synthetic Space GUID is required.",nameof(spaceId));
        string root=Normalize(Directory.CreateTempSubdirectory(FixturePrefix).FullName);
        return new ManagedWebViewProfileTarget(Path.Combine(root,spaceId.ToString("N")),root,space:spaceId);
    }

    internal void RequireStartPath()
    {
        if(persistentProfile is not null)
        {
            if(!IsReservationCurrent()) throw new InvalidOperationException("The reserved managed route changed.");
            RequirePersistentPath();
            return;
        }
        string temp=Normalize(Path.GetTempPath());
        string name=Path.GetFileName(Folder);
        if(fixtureRoot is null)
        {
            if(string.Equals(Path.GetDirectoryName(Folder),temp,StringComparison.OrdinalIgnoreCase) &&
               name.StartsWith(TemporaryPrefix,StringComparison.Ordinal) &&
               Guid.TryParseExact(name[TemporaryPrefix.Length..],"N",out _) &&
               !Directory.Exists(Folder) && !File.Exists(Folder)) return;
            throw new InvalidOperationException("The managed WebView UDF must be a fresh dedicated temporary path.");
        }

        if(!string.Equals(Path.GetDirectoryName(fixtureRoot),temp,StringComparison.OrdinalIgnoreCase) ||
           !Path.GetFileName(fixtureRoot).StartsWith(FixturePrefix,StringComparison.Ordinal) ||
           !string.Equals(Path.GetDirectoryName(Folder),fixtureRoot,StringComparison.OrdinalIgnoreCase) ||
           !Guid.TryParseExact(name,"N",out _) || !PlainDirectory(fixtureRoot) || !PlainDirectory(Folder))
            throw new InvalidOperationException("The normal managed fixture requires its already seeded, non-reparse synthetic Space UDF.");
    }

    internal bool Matches(CoreWebView2Environment environment) =>
        string.Equals(Normalize(environment.UserDataFolder),Folder,StringComparison.OrdinalIgnoreCase);

    internal bool Matches(CoreWebView2 core) =>
        persistentProfile is null
            ? core.Profile.IsInPrivateModeEnabled==InPrivate && Matches(core.Environment)
            : MatchesOrdinaryProfile(core,Folder);

    internal static string ExpectedOrdinaryProfilePath(string udf) =>
        Path.Combine(Normalize(udf),"EBWebView","Default");

    internal static bool MatchesOrdinaryProfile(CoreWebView2 core,string udf)
    {
        var profile=core.Profile;
        return core.BrowserProcessId!=0 && !profile.IsInPrivateModeEnabled && profile.ProfileName==string.Empty &&
            Path.IsPathFullyQualified(core.Environment.UserDataFolder) && Path.IsPathFullyQualified(profile.ProfilePath) &&
            string.Equals(Normalize(core.Environment.UserDataFolder),Normalize(udf),StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Normalize(profile.ProfilePath),ExpectedOrdinaryProfilePath(udf),StringComparison.OrdinalIgnoreCase);
    }

    internal static bool HasExistingOrdinaryProfile(string udf)
    {
        if(!Path.IsPathFullyQualified(udf) || Path.GetPathRoot(udf) is not {Length:3} drive || drive[1]!=':' ||
           new DriveInfo(drive).DriveType!=DriveType.Fixed) return false;
        var chain=new Stack<string>();
        for(DirectoryInfo? part=new(ExpectedOrdinaryProfilePath(udf));part is not null;part=part.Parent)
            chain.Push(part.FullName);
        foreach(string path in chain)
            if(!PlainDirectory(path)) return false;
        return true;
    }

    private void RequirePersistentPath()
    {
        WebViewIsolation.RequireCompatibleConfiguration(fixedProxy:true);
        if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER")))
            throw new InvalidOperationException("A WebView2 executable override blocks managed Space activation.");
        string executable=Path.GetFileName(Environment.ProcessPath)??"LinoBrowser.exe";
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,RegistryView.Default);
            using var policy=registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\BrowserExecutableFolder");
            if(policy?.GetValue(executable) is string {Length:>0} || policy?.GetValue("*") is string {Length:>0})
                throw new InvalidOperationException("A WebView2 executable policy blocks managed Space activation.");
        }
        if(!HasExistingOrdinaryProfile(Folder))
            throw new InvalidOperationException("The exact existing Default profile must be local and have no reparse ancestors.");
    }

    private static bool PlainDirectory(string path) =>
        Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;

    private static string Normalize(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
