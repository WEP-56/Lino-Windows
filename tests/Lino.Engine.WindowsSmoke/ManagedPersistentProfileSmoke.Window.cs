using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedPersistentProfileSmoke
{
    internal static async Task RunMainWindowAsync(string archivePath,Fixture origin,Window fixtureHost)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(110));
        var token=deadline.Token;
        var target=ManagedWebViewProfileTarget.AllocatePersistentFixture(Guid.NewGuid());
        string seedMarker="held-window";
        string storageAddress=origin.Url+"probe?managed-window-seed";
        string nonce=Guid.NewGuid().ToString("N");
        var destination=new Uri($"http://lino-held-window-{nonce}.invalid/route?run={nonce}");
        const string title="Owned normal MainWindow upstream marker";
        using var upstream=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        upstream.Start();
        var proxy=new SavedProxyProfile(Guid.NewGuid(),"Owned held-window upstream",$"http://{upstream.LocalEndpoint}");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? service=null;
        var tab=new TabState{Title="Saved logical managed tab",Url=destination.AbsoluteUri};

        using (var seed=new BrowserStore(target.FixtureDatabasePath))
        {
            var settings=seed.LoadSettings();
            settings.OnboardingComplete=true;
            settings.SavedProxies.Add(proxy);
            seed.SaveSettings(settings);
            var session=seed.LoadSession();
            var space=session.Spaces.Single();
            space.Id=target.FixtureSpaceId;
            space.Name="Owned held normal Space fixture";
            session.SelectedSpaceId=space.Id;
            space.Tabs.Add(tab);
            space.SelectedTabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=proxy.Id.ToString("D");
            seed.SaveSession(session);
            seed.RecordVisit(space.Id,storageAddress,"Prior owned loopback history");
            seed.ReserveManagedSpaceOnRestart(session,settings,space.Id,proxy);
        }
        await using (var seed=new ExclusivePersistentSpaceSmoke.View())
        {
            await seed.OpenAsync(target.Folder,storageAddress,token);
            await ExclusivePersistentSpaceSmoke.SeedAsync(seed.Core,seedMarker,token);
            await ExclusivePersistentSpaceSmoke.CheckAsync(seed.Core,seedMarker,storageAddress,token);
        }

        var resources=new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        };
        Application.Current.Resources.MergedDictionaries.Add(resources);
        bool wasVisible=fixtureHost.IsVisible;
        fixtureHost.Hide();
        try
        {
            Console.WriteLine("Managed persistent MainWindow fixture: reject an invalid archive on the exact held Space.");
            string invalid=Path.Combine(target.FixtureProfileRoot,"invalid-pinned-fixture.zip");
            await File.WriteAllTextAsync(invalid,"owned synthetic invalid archive",token);
            await WithHeldWindowAsync(async (window,profile,surface) =>
            {
                bool rejected=false;
                try { await window.StartHeldManagedSpaceFixtureAsync(target,invalid,token,RequireNoUpstream); }
                catch (InvalidDataException error) when(error.Message.Contains("pinned sing-box",StringComparison.Ordinal))
                { rejected=true; }
                if(!rejected || !window.HasManagedPersistentLatch ||
                    await surface.ShowAsync(target.FixtureSpaceId.ToString(),tab.Id.ToString(),destination.AbsoluteUri) ||
                    window.ManagedTemporaryPortForFixture!=null ||
                    profile.HasRequestedSpaceEnvironment(target.FixtureSpaceId) ||
                    ((Grid)surface.Content).Children.Count!=0)
                    throw new InvalidOperationException("Invalid archive did not leave the exact normal MainWindow held without any renderer.");
                RequireNoUpstream();
                RequirePrivateBoundary(window);
                VerifyLogicalAndHistory(profile,expectedNewVisit:false);
                Console.WriteLine("PASS invalid archive leaves the original normal MainWindow held with exactly its old logical tab and history");
            });

            Console.WriteLine("Managed persistent MainWindow fixture: reopen same synthetic catalog and attach the real managed tab.");
            await WithHeldWindowAsync(async (window,profile,surface) =>
            {
                var page=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool browserTabStarted=false;
                void Observe(TabPageState state)
                {
                    if(state.TabId!=tab.Id.ToString() || state.SpaceId!=target.FixtureSpaceId.ToString()) return;
                    if(state.IsLoading && !browserTabStarted)
                    {
                        RequireNoUpstream();
                        browserTabStarted=true;
                        service=ServeMarkerAsync(upstream,destination,title,stop.Token);
                    }
                    else if(!state.IsLoading && state.Error is { Length:>0 } error)
                        page.TrySetException(new InvalidOperationException("Managed normal tab failed: "+error));
                    else if(state.Url==destination.AbsoluteUri && state.Title==title) page.TrySetResult();
                }

                surface.PageChanged+=Observe;
                try
                {
                    if(!await window.StartHeldManagedSpaceFixtureAsync(target,archivePath,token,RequireNoUpstream))
                        throw new InvalidOperationException("The real held MainWindow refused its exact synthetic startup.");
                    await page.Task.WaitAsync(token);
                    if(service is null || !browserTabStarted) throw new InvalidOperationException("The real tab never started its owned upstream request.");
                    await service.WaitAsync(token);
                    var guest=((Grid)surface.Content).Children.OfType<WebView2>().Single(view=>view.IsVisible);
                    var core=guest.CoreWebView2 ?? throw new InvalidOperationException("No native controller for the real normal managed tab.");
                    if(!target.Matches(core) || !window.HasManagedPersistentLatch || window.IsPrivateWindow ||
                        profile.HasRequestedSpaceEnvironment(target.FixtureSpaceId) || window.ManagedTemporaryPortForFixture is null)
                        throw new InvalidOperationException("The managed marker did not use the original non-InPrivate Space UDF via managed-only admission.");
                    await ExclusivePersistentSpaceSmoke.CheckCookieAsync(core,seedMarker,storageAddress,token);
                    RequirePrivateBoundary(window);
                    VerifyLogicalAndHistory(profile,expectedNewVisit:true);
                    Console.WriteLine("PASS actual held MainWindow restored its original tab and reached only the owned marker, kept normal history/cookie, and excluded public activation and Agent");
                }
                finally { surface.PageChanged-=Observe; }
            });

            await using (var reopened=new ExclusivePersistentSpaceSmoke.View())
            {
                await reopened.OpenAsync(target.Folder,origin.Url+"probe?managed-window-reopen",token);
                await ExclusivePersistentSpaceSmoke.CheckAsync(reopened.Core,seedMarker,storageAddress,token);
            }
            using(var verifyProfile=new BrowserProfile(target)) VerifyLogicalAndHistory(verifyProfile,expectedNewVisit:true);
            Console.WriteLine("PASS exact retirement of the real normal MainWindow leaves the same UDF, browser storage, logical tab and history after reopen");
        }
        finally
        {
            stop.Cancel();
            try { if(service is not null) await WebViewFrontendGateSmoke.DrainServerAsync(service,stop.Token); }
            finally
            {
                if(wasVisible) fixtureHost.Show();
                Application.Current.Resources.MergedDictionaries.Remove(resources);
            }
        }

        void RequireNoUpstream()
        {
            // No Accept is issued until the real TabSurface reports navigation
            // started for its original selected tab; even silent TCP is visible.
            if(upstream.Pending()) throw new InvalidOperationException("The held MainWindow reached its upstream before a real tab navigation.");
        }

        void VerifyLogicalAndHistory(BrowserProfile profile,bool expectedNewVisit)
        {
            var space=profile.Session.Spaces.Single();
            var history=profile.Store.GetHistory(space.Id);
            if(space.Id!=target.FixtureSpaceId || space.SelectedTabId!=tab.Id || space.Tabs.Single().Id!=tab.Id ||
                !ManagedSpaceIntent.ReservesOrdinaryRenderer(space.Preferences) ||
                !history.Any(entry=>entry.Url==storageAddress) ||
                history.Any(entry=>entry.Url==destination.AbsoluteUri)!=expectedNewVisit)
                throw new InvalidOperationException("The original Space selection, logical tab, held intent or scoped normal history changed unexpectedly.");
        }

        void RequirePrivateBoundary(MainWindow window)
        {
            var exposed=(IEnumerable<MainWindow>)typeof(MainWindow).GetMethod("PublicAgentWindows",
                BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
            if(exposed.Contains(window) || window.IsLocalAgentListening || !window.ExcludesPublicIntegrations)
                throw new InvalidOperationException("The latched normal managed window was exposed to the local Agent.");
            var cursor=(WindowSessions.View)typeof(MainWindow).GetField("cursor",BindingFlags.Instance|BindingFlags.NonPublic)!
                .GetValue(window)!;
            window.OpenExternalAddress(destination.AbsoluteUri+"&unexpected-external=1");
            if(cursor.SpaceId!=target.FixtureSpaceId || cursor.SelectedTab(target.FixtureSpaceId)!=tab.Id)
                throw new InvalidOperationException("External activation changed the managed window's logical tab.");
        }

        async Task WithHeldWindowAsync(Func<MainWindow,BrowserProfile,TabSurface,Task> run)
        {
            using var profile=new BrowserProfile(target);
            var window=new MainWindow(profile);
            var surface=(TabSurface)window.FindName("Surface");
            surface.ConfigureProfileRoot(target.FixtureProfileRoot);
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(profile.HasRequestedSpaceEnvironment(target.FixtureSpaceId) ||
                    ((Grid)surface.Content).Children.Count!=0)
                    throw new InvalidOperationException("The ordinary held-window restore constructed a renderer.");
                RequireNoUpstream();
                await run(window,profile,surface);
            }
            finally
            {
                window.Close();
                await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
                if(window.HasManagedPersistentLatch && profile.HasRequestedSpaceEnvironment(target.FixtureSpaceId))
                    throw new InvalidOperationException("The held MainWindow attempted ordinary environment creation.");
            }
        }
    }
}
