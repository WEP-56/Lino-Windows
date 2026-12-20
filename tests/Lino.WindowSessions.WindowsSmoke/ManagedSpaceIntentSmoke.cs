using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Engine.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.WindowSessionsSmoke;

internal static class ManagedSpaceIntentSmoke
{
    private const BindingFlags Internal=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    internal static async Task RunAsync(string existingFixtureRoot)
    {
        using var proxy=new ProxyFixture("Ordinary unreserved Space marker");
        string database=Path.Combine(existingFixtureRoot,"managed-intent-smoke.db");
        string restoredAddress=ProxyFixture.Origin+"/route?intent=restore";
        string externalAddress=ProxyFixture.Origin+"/route?intent=external";
        string allowedAddress=ProxyFixture.Origin+"/route?intent=ordinary";
        string cachedAddress=ProxyFixture.Origin+"/route?intent=cached-navigation-"+Guid.NewGuid().ToString("N");
        string recoveredAddress=ProxyFixture.Origin+"/route?intent=ordinary-control-"+Guid.NewGuid().ToString("N");
        Guid reservedId,ordinaryId,unknownId;
        using(var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();
            settings.OnboardingComplete=true;
            seed.SaveSettings(settings);
            var data=seed.LoadSession();
            var reserved=data.Spaces.Single();
            reservedId=reserved.Id;
            reserved.Name="Synthetic reserved Space";
            reserved.Preferences[ManagedSpaceIntent.Preference]=ManagedSpaceIntent.ReservedV1;
            reserved.Preferences[ProxyEndpoint.Preference]=proxy.Endpoint;
            reserved.Tabs.Add(new TabState { Url=restoredAddress });
            reserved.Tabs.Add(new TabState { Url=ProxyFixture.Origin+"/route?intent=held-alternate" });
            reserved.SelectedTabId=reserved.Tabs[0].Id;
            var ordinary=new SpaceState { Name="Synthetic ordinary Space",Preferences={ [ProxyEndpoint.Preference]=proxy.Endpoint }};
            var unknown=new SpaceState { Name="Synthetic future reservation",Preferences={ [ManagedSpaceIntent.Preference]="future-value",
                [ProxyEndpoint.Preference]=proxy.Endpoint },Tabs={ new TabState { Url=restoredAddress }}};
            unknown.SelectedTabId=unknown.Tabs.Single().Id;
            ordinaryId=ordinary.Id;
            unknownId=unknown.Id;
            data.Spaces.AddRange([ordinary,unknown]);
            seed.SaveSession(data);
            var duplicate=seed.DuplicateSpace(data,reservedId,"Copy does not inherit a reservation");
            Check(!ManagedSpaceIntent.ReservesOrdinaryRenderer(duplicate.Preferences),"duplicating a reserved fixture Space does not copy managed intent");
        }

        var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",throwOnError:true)!;
        using var profile=(IDisposable)profileType.GetConstructor(Internal,null,[typeof(string),typeof(BrowserSettings)],null)!.Invoke([database,null]);
        var window=(MainWindow)typeof(MainWindow).GetConstructor(Internal,null,[profileType],null)!.Invoke([profile]);
        var surface=(TabSurface)window.FindName("Surface");
        var grid=(Grid)surface.Content;
        surface.ConfigureProfileRoot(Path.Combine(existingFixtureRoot,"managed-intent-webview"));
        var session=(BrowserSession)profileType.GetProperty("Session",Internal)!.GetValue(profile)!;
        var reservedState=session.Spaces.Single(space=>space.Id==reservedId);
        var unknownState=session.Spaces.Single(space=>space.Id==unknownId);
        var ordinaryState=session.Spaces.Single(space=>space.Id==ordinaryId);
        var requested=profileType.GetMethod("HasRequestedSpaceEnvironment",Internal)!;
        var popup=typeof(MainWindow).GetMethod("CreatePopupTarget",Internal)!;
        var external=typeof(MainWindow).GetMethod("OpenExternalAddress",Internal)!;
        var switchSpace=typeof(MainWindow).GetMethod("SwitchSpace",Internal)!;
        bool Requested(Guid id)=>(bool)requested.Invoke(profile,[id])!;

        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(session.SelectedSpaceId==reservedId &&
                reservedState.Preferences[ManagedSpaceIntent.Preference]==ManagedSpaceIntent.ReservedV1 &&
                unknownState.Preferences[ManagedSpaceIntent.Preference]=="future-value",
                "managed reservation and unrecognized value survive a fresh browser profile load");
            Check(!Requested(reservedId) && grid.Children.Count==0 && proxy.RequestCount==0,
                "ordinary window restoration did not construct a renderer for the reserved saved tab");
            var staged=typeof(MainWindow).GetMethod("StartHeldManagedSpaceAsync",Internal)!;
            Check(!await (Task<bool>)staged.Invoke(window,[reservedId,Path.Combine(existingFixtureRoot,"not-a-real-archive.zip"),CancellationToken.None])! &&
                !Requested(reservedId) && grid.Children.Count==0 && proxy.RequestCount==0,
                "production persistent entry rejects the noncanonical fixture window before any archive or WebView use");
            external.Invoke(window,[externalAddress]);
            Check(await (Task<string?>)popup.Invoke(window,[reservedId.ToString()])! is null &&
                !await surface.ShowAsync(reservedId.ToString(),reservedState.Tabs[0].Id.ToString(),null) &&
                reservedState.Tabs.Count==2 && !Requested(reservedId) && grid.Children.Count==0 && proxy.RequestCount==0,
                "external activation, popup and direct TabSurface admission cannot open the reserved Space");
            var cursor=(WindowSessions.View)typeof(MainWindow).GetField("cursor",Internal)!.GetValue(window)!;
            var cursors=(WindowSessions)profileType.GetProperty("Windows",Internal)!.GetValue(profile)!;
            cursors.Focus(cursor);
            typeof(MainWindow).GetMethod("SelectTab",Internal)!.Invoke(window,[reservedState.Tabs[1]]);
            typeof(MainWindow).GetMethod("CloseTab",Internal)!.Invoke(window,[reservedState.Tabs[1]]);
            profileType.GetMethod("Flush",Internal)!.Invoke(profile,null);
            using (var verify=new BrowserStore(database))
            {
                var held=verify.LoadSession().Spaces.Single(space=>space.Id==reservedId);
                Check(held.Tabs.Count==2 && held.SelectedTabId==held.Tabs[0].Id && !cursors.CanWrite(cursor,held.Tabs[1].Id) &&
                    !Requested(reservedId) && proxy.RequestCount==0,
                    "ordinary MainWindow cannot close a held tab, persist a different selection, or claim its writer");
            }
            switchSpace.Invoke(window,[unknownState]);
            Check(!await surface.ShowAsync(unknownId.ToString(),unknownState.Tabs.Single().Id.ToString(),restoredAddress) &&
                !Requested(unknownId) && proxy.RequestCount==0,
                "unknown managed intent also fails closed before native setup or traffic");

            var page=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(TabPageState state)
            {
                if (state.SpaceId!=ordinaryId.ToString() || state.IsLoading) return;
                if (state.Error!=null) page.TrySetException(new InvalidOperationException(state.Error));
                else if (state.Url==allowedAddress && state.Title=="Ordinary unreserved Space marker") page.TrySetResult();
            }
            surface.PageChanged+=Observe;
            try
            {
                switchSpace.Invoke(window,[ordinaryState]);
                external.Invoke(window,[allowedAddress]);
                await page.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally { surface.PageChanged-=Observe; }
            Check(Requested(ordinaryId) && proxy.Received(allowedAddress) && !proxy.Received(restoredAddress) &&
                !proxy.Received(externalAddress),"an unrelated unreserved Space still opens normally and reaches its owned test proxy");

            // Synthetic in-memory-only reservation after controller creation:
            // this proves the same entry gate rejects a previously cached view.
            var core=grid.Children.OfType<WebView2>().Single(view=>view.IsVisible).CoreWebView2;
            var nativeDispatch=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var controlLoaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Starting(object? sender,CoreWebView2NavigationStartingEventArgs args)
            {
                if (args.Uri==cachedAddress) nativeDispatch.TrySetResult(args.Cancel);
            }
            void ControlPage(TabPageState state)
            {
                if(state.SpaceId!=ordinaryId.ToString() || state.Url!=recoveredAddress || state.IsLoading) return;
                if(state.Error is not null) controlLoaded.TrySetException(new InvalidOperationException(state.Error));
                else if(state.Title=="Ordinary unreserved Space marker") controlLoaded.TrySetResult();
            }
            core.NavigationStarting+=Starting;
            surface.PageChanged+=ControlPage;
            ordinaryState.Preferences[ManagedSpaceIntent.Preference]=ManagedSpaceIntent.ReservedV1;
            try
            {
                Check(!await surface.ShowAsync(ordinaryId.ToString(),ordinaryState.Tabs.Single().Id.ToString(),cachedAddress),
                    "ordinary renderer admission also rejects a previously cached tab");
                surface.Navigate(cachedAddress);
                // This in-memory fixture exercises the app dispatch guard,
                // not retroactive revocation of network activity in a live page.
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool documentUnchanged=core.Source==allowedAddress;
                ordinaryState.Preferences.Remove(ManagedSpaceIntent.Preference);

                string Evidence()
                {
                    bool dispatched=nativeDispatch.Task.IsCompletedSuccessfully;
                    return $"native dispatch={dispatched}, cancel observer={(dispatched ? nativeDispatch.Task.Result.ToString() : "not raised")}, "+
                        $"denied marker at proxy={proxy.Received(cachedAddress)}, allowed control at proxy={proxy.Received(recoveredAddress)}, "+
                        $"cached document unchanged={documentUnchanged}.";
                }

                // The exact same renderer and proxy must still carry a fresh
                // permitted marker; it does not count as the denied request.
                surface.Navigate(recoveredAddress);
                try {await controlLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));}
                catch(Exception error) when(error is TimeoutException or InvalidOperationException)
                {throw new InvalidOperationException("Cached reserved app-navigation control failed: "+Evidence(),error);}
                if(!documentUnchanged || nativeDispatch.Task.IsCompletedSuccessfully ||
                    proxy.Received(cachedAddress) || !proxy.Received(recoveredAddress))
                    throw new InvalidOperationException("Cached reserved app-navigation proof failed: "+Evidence());
                Console.WriteLine("PASS cached reserved app navigation never entered WebView2 or reached the proxy; the same renderer carried the allowed control");
            }
            finally
            {
                ordinaryState.Preferences.Remove(ManagedSpaceIntent.Preference);
                core.NavigationStarting-=Starting;
                surface.PageChanged-=ControlPage;
            }
        }
        finally { window.Close(); }
    }

    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS "+message);
    }
}
