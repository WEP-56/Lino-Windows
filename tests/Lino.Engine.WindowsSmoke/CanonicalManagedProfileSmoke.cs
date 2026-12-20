using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;

namespace Lino.Engine.WindowsSmoke;

// Test assembly only. Never starts product App.OnStartup or a managed helper.
internal static partial class CanonicalManagedProfileSmoke
{
    internal const string Switch="--canonical-managed-profile";

    internal static int Run()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("LINO_CANONICAL_PROOF_RUNNER")!="github-hosted")
                throw new InvalidOperationException("Canonical smoke requires its disposable GitHub-hosted Windows job.");
            if (string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()))
                throw new InvalidOperationException("The hosted runner must already have Evergreen WebView2.");
            var app=new FixtureApp(ClaimEmptyCanonicalRoot()) { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            return app.Run();
        }
        catch (Exception error) { Console.Error.WriteLine(error);return 1; }
    }

    private sealed class FixtureApp(string root) : App
    {
        // WPF queues this override when the dispatcher runs. Do not call base:
        // it would initialize the product activation pipe and normal window.
        protected override async void OnStartup(StartupEventArgs args)
        {
            int result=0;
            try { await VerifyAsync(this,root); }
            catch (Exception error) { Console.Error.WriteLine(error);result=1; }
            finally { Shutdown(result); }
        }
    }

    private static async Task VerifyAsync(App app,string root)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token=budget.Token;
        using var origin=new Fixture();
        using var proxy=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        proxy.Start(); // This owned listener must receive no connections.
        var selected=new SavedProxyProfile(Guid.NewGuid(),"Canonical synthetic HTTP upstream",$"http://{proxy.LocalEndpoint}");
        Guid id;
        string database=Path.Combine(root,"browser.db");
        using (var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();
            settings.OnboardingComplete=true;
            settings.RestoreSession=true;
            settings.SavedProxies.Add(selected);
            seed.SaveSettings(settings);
            var session=seed.LoadSession();
            var space=session.Spaces.Single();
            id=space.Id;
            space.Name="Canonical held fixture Space";
            var tab=new TabState { Url="about:blank", Title="Prior fixture tab" };
            space.Tabs.Add(tab);
            space.SelectedTabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=selected.Id.ToString("D");
            seed.SaveSession(session);
            seed.ReserveManagedSpaceOnRestart(session,settings,id,selected);
        }

        string udf=Path.Combine(root,"WebView2",id.ToString("N"));
        string browserFolder,profileName,observedProfilePath;
        using (var ordinaryDefaults=new TabSurface())
        {
            if (!SamePath(ordinaryDefaults.ProfileRoot,Path.GetDirectoryName(udf)!))
                throw new InvalidOperationException("Ordinary TabSurface root and expected canonical Space root differ.");
        }
        await using (var before=new ExclusivePersistentSpaceSmoke.View())
        {
            await before.OpenAsync(udf,origin.Url+"probe?canonical-owned-fixture",token);
            var core=before.Core;
            browserFolder=core.Environment.UserDataFolder;
            profileName=core.Profile.ProfileName;
            var defaultOptions=core.Environment.CreateCoreWebView2ControllerOptions();
            bool exactUdf=SamePath(browserFolder,udf);
            observedProfilePath=core.Profile.ProfilePath;
            bool profileUnderUdf=!string.IsNullOrWhiteSpace(observedProfilePath) && Path.IsPathFullyQualified(observedProfilePath) && IsDescendant(observedProfilePath,udf);
            bool exactProfilePath=profileUnderUdf && SamePath(observedProfilePath,Path.Combine(udf,"EBWebView","Default"));
            bool exactNames=profileName=="" && defaultOptions.ProfileName=="";
            string? syntheticRelative=profileUnderUdf ? Path.GetRelativePath(udf,observedProfilePath) : null;
            bool matchesProduction=ManagedWebViewProfileTarget.MatchesOrdinaryProfile(core,udf);
            Console.WriteLine($"Canonical native profile: name={JsonSerializer.Serialize(profileName)}, " +
                $"fresh option name={JsonSerializer.Serialize(defaultOptions.ProfileName)}, synthetic relative profile path={JsonSerializer.Serialize(syntheticRelative)}, " +
                $"inPrivate={core.Profile.IsInPrivateModeEnabled}, exactUdf={exactUdf}, exactProfilePath={exactProfilePath}, " +
                $"exactNames={exactNames}, nativePidPresent={core.BrowserProcessId!=0}, matchesProduction={matchesProduction}.");
            if (core.Profile.IsInPrivateModeEnabled || !exactNames || !exactUdf || !exactProfilePath || !matchesProduction)
                throw new InvalidOperationException("The normal exclusive fixture did not open the exact canonical unnamed Default profile (see native profile diagnostics).");
        } // Exact ordinary browser retirement before taking the ownership lease.

        var profile=app.Profile; // The unmodified production App.Profile provider.
        if (!profile.IsManagedSpaceReserved(id) || !profile.IsSpaceRendererBlocked(id) ||
            profile.HasRequestedSpaceEnvironment(id) || app.Windows.OfType<MainWindow>().Any())
            throw new InvalidOperationException("The canonical App profile did not load held state, or product startup leaked.");
        await CheckHeldPanelAsync(app,profile,id,proxy,expectedEnabled:true);
        var (target,route)=ManagedWebViewProfileTarget.ReservePersistent(id);
        try
        {
            bool exactTargetUdf=SamePath(target.Folder,browserFolder);
            bool exactTargetName=target.RequiredProfileName=="" && profileName=="";
            bool exactTargetPath=SamePath(ManagedWebViewProfileTarget.ExpectedOrdinaryProfilePath(target.Folder),observedProfilePath);
            bool owns=target.OwnsReservedPersistentSpace(id), bindingCurrent=target.IsReservationCurrent();
            Console.WriteLine($"Canonical reserved target: exactTargetUdf={exactTargetUdf}, expectedNameMatch={exactTargetName}, exactTargetPath={exactTargetPath}, " +
                $"inPrivate={target.InPrivate}, deleteOnRetirement={target.DeleteOnRetirement}, exactRoute={route==selected}, owns={owns}, current={bindingCurrent}.");
            if (route!=selected || !exactTargetUdf || !exactTargetName || !exactTargetPath || target.InPrivate || target.DeleteOnRetirement ||
                !owns || !bindingCurrent)
                throw new InvalidOperationException("Production did not reserve the exact canonical normal profile and saved binding.");
            bool duplicateDenied=false;
            try
            {
                var (duplicate,_)=ManagedWebViewProfileTarget.ReservePersistent(id);
                duplicate.ReleasePersistentLease();
            }
            catch (InvalidOperationException error) when(error.Message.Contains("already has a managed browser",StringComparison.Ordinal))
            { duplicateDenied=true; }
            if (!duplicateDenied || !target.IsReservationCurrent())
                throw new InvalidOperationException("A competing lease was not denied without disturbing its owner.");
            Console.WriteLine("PASS real App.Profile reserves canonical normal Default browser folder; duplicate ownership denied");

            using var other=new BrowserStore(database);
            using var replacement=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            replacement.Start();
            var current=other.LoadSettings();
            current.SavedProxies[0]=selected with { Endpoint=$"http://{replacement.LocalEndpoint}" };
            other.SaveSettings(current);
            if (target.IsReservationCurrent() || !profile.IsSpaceRendererBlocked(id) || proxy.Pending() ||
                replacement.Pending() || profile.HasRequestedSpaceEnvironment(id))
                throw new InvalidOperationException("A same-ID edit did not stay held without ordinary renderer or proxy activity.");
            Console.WriteLine("PASS same-ID durable proxy edit denies canonical startup with no renderer or route traffic");
        }
        finally { target.ReleasePersistentLease(); } // No managed browser was opened.
    }

    private static async Task CheckHeldPanelAsync(App app,BrowserProfile profile,Guid id,TcpListener proxy,bool expectedEnabled)
    {
        var chrome=new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        };
        app.Resources.MergedDictionaries.Add(chrome);
        MainWindow? held=null;
        try
        {
            held=new MainWindow(profile);
            held.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var error=(FrameworkElement)held.FindName("ErrorBox");
            var panel=(FrameworkElement)held.FindName("HeldManagedStartPanel");
            var recovery=(FrameworkElement)held.FindName("ManagedSpaceRecovery");
            var choose=(Button)held.FindName("PickHeldManagedArchive");
            var start=(Button)held.FindName("StartHeldManagedButton");
            var ordinaryRoute=(ComboBox)held.FindName("ManagedSpaceRecoveryRoute");
            if (!error.IsVisible || panel.IsVisible!=expectedEnabled || recovery.IsVisible!=expectedEnabled ||
                choose.IsVisible!=expectedEnabled || start.IsVisible!=expectedEnabled ||
                (expectedEnabled && (!choose.IsEnabled || start.IsEnabled || start.IsDefault ||
                                    ordinaryRoute.SelectedIndex!=-1)))
                throw new InvalidOperationException("The real held panel did not match the explicit Start/recovery gate.");
            var surface=(TabSurface)held.FindName("Surface");
            if (surface.IsVisible || surface.HasPendingNativeWork(id.ToString()) ||
                profile.HasRequestedSpaceEnvironment(id) || proxy.Pending())
                throw new InvalidOperationException("Showing the held screen unexpectedly woke the native renderer or proxy.");
            Console.WriteLine($"PASS canonical held window shows no renderer or proxy traffic; Start/recovery offered={expectedEnabled}");
        }
        finally
        {
            try { held?.Close(); }
            finally { app.Resources.MergedDictionaries.Remove(chrome); }
        }
    }

    private static string ClaimEmptyCanonicalRoot()
    {
        string known=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(known)) throw new InvalidOperationException("LocalAppData must be absolute.");
        string local=Path.TrimEndingDirectorySeparator(Path.GetFullPath(known));
        if (Path.GetPathRoot(local) is not { Length:3 } drive || drive[1]!=':' ||
            new DriveInfo(drive).DriveType!=DriveType.Fixed)
            throw new InvalidOperationException("A fixed local canonical profile ancestor is required.");
        for (DirectoryInfo? directory=new(local);directory is not null;directory=directory.Parent)
        {
            var attributes=File.GetAttributes(directory.FullName);
            if ((attributes&FileAttributes.Directory)==0 || (attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("A canonical profile ancestor is missing or redirected.");
        }
        string root=Path.Combine(local,"LinoBrowser");
        try
        {
            _=File.GetAttributes(root);
            throw new InvalidOperationException("The canonical profile already exists; this fixture will not touch it.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        // Exclusively create the same-volume sibling; rename without
        // replacement. Even a destination race cannot overwrite prior state.
        string staging=Path.Combine(local,"Lino-canonical-owned-"+Guid.NewGuid().ToString("N"));
        if (!CreateDirectory(staging,IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not exclusively create the hosted fixture sibling.");
        Directory.Move(staging,root);
        return root; // Leave cleanup to the freshly hosted VM's disposal.
    }

    private static bool IsDescendant(string path,string root)
    {
        string relative=Path.GetRelativePath(Path.GetFullPath(root),Path.GetFullPath(path));
        return relative!="." && relative!=".." && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }

    private static bool SamePath(string left,string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);

    [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path,IntPtr securityAttributes);
}
