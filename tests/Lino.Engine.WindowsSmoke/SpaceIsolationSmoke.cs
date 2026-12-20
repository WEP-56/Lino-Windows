using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static class SpaceIsolationSmoke
{
    internal const string Switch = "--space-isolation";

    internal static async Task Run(TabSurface surface, Fixture fixture)
    {
        var observed = new Dictionary<string, TabPageState>();
        var temporary = new HashSet<string>(StringComparer.Ordinal);
        surface.PageChanged += state => observed[state.TabId] = state;
        surface.IsEphemeralSpace = temporary.Contains;

        async Task Open(string space, string tab, string page, string title, string check)
        {
            var address = fixture.Url + page;
            // Separate renderer startup from the single test navigation.
            // A navigation verdict is meaningful only for a live controller.
            if (!await surface.ShowAsync(space,tab,null).WaitAsync(TimeSpan.FromSeconds(20)))
                throw new InvalidOperationException($"{check}: renderer admission was refused.");
            var guest=VisibleGuest();
            if (guest?.CoreWebView2 is not { BrowserProcessId:>0 } core)
                throw new InvalidOperationException($"{check}: no native renderer after startup. {Describe(tab)}");
            if (core.Profile.IsInPrivateModeEnabled!=temporary.Contains(space))
                throw new InvalidOperationException($"{check}: wrong native profile mode.");
            surface.Navigate(address);
            await Wait(tab,address,title,check);
        }
        async Task Wait(string tab, string address, string title, string check)
        {
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                if (observed.TryGetValue(tab, out var state) && !state.IsLoading)
                {
                    if (state.Error is not null) throw new Exception($"{check}: {state.Error}");
                    if (state.Url == address && state.Title == title)
                    {
                        Console.WriteLine("PASS " + check);
                        return;
                    }
                    if (state.Url==address && state.Title is "A:present" or "A:none" or "empty:present" or "empty:none")
                        throw new InvalidOperationException($"{check}: received the wrong storage/cookie result, {state.Title}; expected {title}.");
                }
                await Task.Delay(50);
            }
            throw new TimeoutException($"{check}: expected {address} ({title}). {Describe(tab)}");
        }

        WebView2? VisibleGuest()=>((Grid)surface.Content).Children.OfType<WebView2>()
            .SingleOrDefault(view=>view.IsVisible);
        bool SelectedIsInPrivate()=>VisibleGuest()?.CoreWebView2?.Profile.IsInPrivateModeEnabled==true;
        string Describe(string tab)
        {
            var state=observed.GetValueOrDefault(tab);
            var native=VisibleGuest()?.CoreWebView2;
            return $"page URL={state?.Url}, title={state?.Title}, loading={state?.IsLoading}, error={state?.Error}; " +
                $"native URL={native?.Source}, title={native?.DocumentTitle}, PID={native?.BrowserProcessId}.";
        }

        await Open("persistent-a","a-first","seed","seed","persistent Space A seeds owned loopback site data");
        await Open("persistent-a","a-next","probe?normal-a","A:present","a new tab in A shares its own cookies and local storage");
        await Open("persistent-b","b","probe?normal-b","empty:none","Space B cannot see A's data at the same origin");

        string transientA = Guid.NewGuid().ToString("N");
        string transientB = Guid.NewGuid().ToString("N");
        temporary.Add(transientA);
        temporary.Add(transientB);
        await Open(transientA,"temp-a","probe?temporary-a-empty","empty:none","temporary Space A does not inherit durable data");
        if (!SelectedIsInPrivate()) throw new Exception("Temporary Space did not request a native InPrivate controller.");
        surface.Navigate(fixture.Url+"seed?temporary-a");
        await Wait("temp-a",fixture.Url+"seed?temporary-a","seed","temporary Space A seeds only its own session");
        surface.Navigate(fixture.Url+"probe?temporary-a");
        await Wait("temp-a", fixture.Url+"probe?temporary-a", "A:present", "temporary profile owns its live session data");
        try
        {
            await surface.ShowAsync("persistent-b","temp-a",fixture.Url+"probe?wrong-space");
            throw new Exception("A temporary renderer was reused by a different Space.");
        }
        catch (InvalidOperationException error) when (error.Message=="A tab cannot share a renderer across Spaces.")
        {
            if (!SelectedIsInPrivate()) throw new Exception("Rejected renderer reuse changed the active private profile.");
            Console.WriteLine("PASS a temporary tab id cannot reuse its renderer in a durable Space");
        }
        await Open(transientB,"temp-b","probe?temporary-b","empty:none","a second temporary Space does not inherit the first");
        if (!SelectedIsInPrivate()) throw new Exception("Second temporary Space did not request a native InPrivate controller.");
        surface.CloseTab("temp-a");
        surface.CloseTab("temp-b");

        string canceled = Guid.NewGuid().ToString("N");
        temporary.Add(canceled);
        int openControllers = ((Grid)surface.Content).Children.Count;
        var interrupted = surface.ShowAsync(canceled,"temp-interrupted",fixture.Url+"seed?interrupted");
        surface.CloseTab("temp-interrupted");
        await interrupted;
        if (((Grid)surface.Content).Children.Count!=openControllers)
            throw new Exception("Closing a temporary tab during initialization leaked a guest controller.");
        Console.WriteLine("PASS closing a temporary tab during initialization releases its guest");
        // The canceled Space may still own a raw native create task. A "fresh"
        // Temporary Space has a fresh identity/UDF, not the interrupted one.
        string fresh=Guid.NewGuid().ToString("N");
        temporary.Add(fresh);
        await Open(fresh,"temp-fresh","probe?temporary-fresh","empty:none","opening a fresh temporary Space does not restore closed Space data");
        surface.CloseTab("temp-fresh");
        await Open("persistent-a","a-final","probe?normal-final","A:present","closing temporary Spaces leaves the durable Space intact");
        if (SelectedIsInPrivate()) throw new Exception("Durable Space was accidentally changed to InPrivate.");
    }
}
