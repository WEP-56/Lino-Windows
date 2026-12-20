using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

internal static partial class CanonicalManagedProfileSmoke
{
    // Run only from the hosted canonical chain fixture once the compiled product
    // gate is enabled. An unrelated disposable Space never taints App.Profile's
    // monotonic ordinary-environment request record for the held test Space.
    private static async Task CheckCanonicalNamedChainReserveMenuAsync(string root,CancellationToken token)
    {
        using var first=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        using var second=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        first.Start();
        second.Start();
        var entry=new SavedProxyProfile(Guid.NewGuid(),"Menu fixture entry",$"http://{first.LocalEndpoint}");
        var exit=new SavedProxyProfile(Guid.NewGuid(),"Menu fixture exit",$"http://{second.LocalEndpoint}");
        var chain=SavedHttpProxyChains.Create("Named pair for the native menu",entry,exit,[entry,exit],[]);
        string database=Path.Combine(root,"ordinary-menu-fixture.db");
        Guid id;
        using (var seed=new BrowserStore(database))
        {
            var settings=seed.LoadSettings();
            settings.OnboardingComplete=true;
            settings.RestoreSession=true;
            settings.SavedProxies=[entry,exit];
            settings.SavedHttpChains=[chain];
            seed.SaveSettings(settings);
            var session=seed.LoadSession();
            var space=session.Spaces.Single();
            id=space.Id;
            var tab=new TabState { Url="about:blank",Title="Owned blank fixture tab" };
            space.Tabs.Add(tab);
            space.SelectedTabId=tab.Id;
            space.Preferences[SavedProxyProfiles.Preference]=entry.Id.ToString("D");
            seed.SaveSession(session);
        }

        var chrome=new ResourceDictionary { Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml") };
        Application.Current.Resources.MergedDictionaries.Add(chrome);
        using var profile=new BrowserProfile(database);
        var window=new MainWindow(profile);
        try
        {
            window.Show();
            var surface=(TabSurface)window.FindName("Surface");
            var tabId=profile.Session.Spaces.Single().SelectedTabId!.Value.ToString();
            await UntilAsync(()=>surface.HasReadyDocument(id.ToString(),tabId,"about:blank") &&
                !profile.HasPendingNativeSpaceWork(id) && !surface.HasPendingNativeWork(id.ToString()), token);
            var more=((StackPanel)window.FindName("ToolbarActions")).Children.OfType<Button>().Single();
            if(!more.IsVisible || !more.IsEnabled) throw new InvalidOperationException("The real ordinary toolbar More action is unavailable.");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextMenu? popup=null;
            await UntilAsync(()=>(popup=PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Select(source=>source.RootVisual).OfType<Visual>().SelectMany(VisualTree)
                .OfType<ContextMenu>().SingleOrDefault(item=>item.IsOpen && ReferenceEquals(item.PlacementTarget,more))) is not null,token);
            try
            {
                var submenu=popup!.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,
                    MainWindow.L("Reserve a saved two-hop proxy (experimental)","预留已保存的双跳代理（实验性）")));
                var choice=submenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,chain.Name));
                nint hwnd=new WindowInteropHelper(window).Handle;
                var before=ReadState();
                Console.WriteLine($"Reserve menu before click: {before}");
                if(!before.WindowVisible || before.LiveMarker || before.DurableMarker || before.ExitPending)
                    throw new InvalidOperationException($"Reserve menu did not begin in a clean held-intent state: {before}.");
                if (before.EntryPending) await DrainProvenPreClickEmptyEntryAsync(first,token);
                var readyState=ReadState();
                Console.WriteLine($"Reserve menu immediately before click: {readyState}");
                if(!readyState.WindowVisible || readyState.LiveMarker || readyState.DurableMarker ||
                    readyState.EntryPending || readyState.ExitPending)
                    throw new InvalidOperationException($"Reserve menu had unexpected state before any confirmation: {readyState}.");
                var invoke=window.Dispatcher.InvokeAsync(()=>choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
                try
                {
                    nint dialog=0;
                    await UntilAsync(()=>(dialog=OwnReserveDialog(hwnd))!=0,token);
                    var caption=ReadReserveText(dialog);
                    string expectedCaption=MainWindow.L("Reserve managed proxy and quit","预留托管代理并退出");
                    string body=string.Join("\n",StaticReserveTexts(dialog));
                    int firstAt=body.IndexOf(entry.Endpoint,StringComparison.Ordinal);
                    int secondAt=body.IndexOf(exit.Endpoint,StringComparison.Ordinal);
                    if(caption!=expectedCaption || firstAt<0 || secondAt<=firstAt ||
                        !body.Contains(chain.Name,StringComparison.Ordinal) ||
                        (ReserveSendMessage(dialog,0x400,0,0).ToInt64()&0xffff)!=7)
                        throw new InvalidOperationException("Named reserve did not show the correct pair/order or default to No.");
                }
                finally
                {
                    if(OwnReserveDialog(hwnd) is var owned && owned!=0 && ReserveGetDlgItem(owned,7)!=0)
                        ReservePostMessage(owned,0x111,7,0); // WM_COMMAND/IDNO on only this fixture's modal.
                    if(invoke.Status==DispatcherOperationStatus.Pending) invoke.Abort();
                }
                await invoke.Task.WaitAsync(token);
                var after=ReadState();
                Console.WriteLine($"Reserve menu after No: {after}");
                if(!after.WindowVisible || after.LiveMarker || after.DurableMarker)
                    throw new InvalidOperationException($"No changed live or durable intent, or closed the window: {after}.");
                if(after.EntryPending || after.ExitPending)
                    throw new InvalidOperationException($"Unexpected proxy connection pending after No, with both listeners clear before click: {after}.");
                Console.WriteLine("PASS real named two-hop reserve menu shows ordered hops, defaults No, and declining writes no marker");
            }
            finally { if(popup is not null) popup.IsOpen=false; }
        }
        finally
        {
            try { window.Close(); }
            finally { Application.Current.Resources.MergedDictionaries.Remove(chrome); }
        }

        ReserveMenuState ReadState()=>new(window.IsVisible,profile.IsManagedSpaceReserved(id),
            ManagedSpaceIntent.ReservesOrdinaryRenderer(profile.Store.LoadSession().Spaces.Single().Preferences),
            first.Pending(),second.Pending());

        static async Task DrainProvenPreClickEmptyEntryAsync(TcpListener entry,CancellationToken caller)
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(caller);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            for(int count=0; entry.Pending(); count++)
            {
                if(count>=8) throw new InvalidOperationException("Too many connections queued on the ordinary entry before the menu click.");
                using var peer=await entry.AcceptTcpClientAsync(budget.Token);
                try
                {
                    if(await peer.GetStream().ReadAsync(new byte[1].AsMemory(),budget.Token)!=0)
                        throw new InvalidOperationException("The ordinary entry received nonempty traffic before the menu click.");
                }
                catch(OperationCanceledException ex) when(!caller.IsCancellationRequested)
                {throw new InvalidOperationException("Could not prove pre-click queued entry connection closed with zero bytes.",ex);}
                Console.WriteLine("Reserve menu pre-click baseline: ordinary entry peer closed with verified zero bytes.");
            }
        }

        static async Task UntilAsync(Func<bool> ready,CancellationToken caller)
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(caller);
            budget.CancelAfter(TimeSpan.FromSeconds(12));
            while(!ready()) await Task.Delay(40,budget.Token);
        }

        static IEnumerable<DependencyObject> VisualTree(DependencyObject rootNode)
        {
            yield return rootNode;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(rootNode);i++)
                foreach(var child in VisualTree(VisualTreeHelper.GetChild(rootNode,i))) yield return child;
        }
    }

    private sealed record ReserveMenuState(bool WindowVisible,bool LiveMarker,bool DurableMarker,bool EntryPending,bool ExitPending);

    private static nint OwnReserveDialog(nint owner)
    {
        var dialog=ReserveGetWindow(owner,6); // GW_ENABLEDPOPUP
        if(dialog==0 || dialog==owner || ReserveGetWindow(dialog,4)!=owner) return 0; // GW_OWNER
        ReserveGetWindowThreadProcessId(dialog,out uint pid);
        return pid==Environment.ProcessId && ReserveGetDlgItem(dialog,7)!=0 ? dialog : 0;
    }

    private static string ReadReserveText(nint hwnd)
    {
        var text=new StringBuilder(4096);
        ReserveGetWindowText(hwnd,text,text.Capacity);
        return text.ToString();
    }

    private static IEnumerable<string> StaticReserveTexts(nint dialog)
    {
        for(nint child=0;(child=ReserveFindWindowEx(dialog,child,"Static",null))!=0;)
            yield return ReadReserveText(child);
    }

    [DllImport("user32.dll",EntryPoint="FindWindowExW",CharSet=CharSet.Unicode)] private static extern nint ReserveFindWindowEx(nint parent,nint child,string className,string? title);
    [DllImport("user32.dll",EntryPoint="GetWindowTextW",CharSet=CharSet.Unicode)] private static extern int ReserveGetWindowText(nint window,StringBuilder text,int size);
    [DllImport("user32.dll",EntryPoint="GetWindow")] private static extern nint ReserveGetWindow(nint window,uint relation);
    [DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")] private static extern uint ReserveGetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetDlgItem")] private static extern nint ReserveGetDlgItem(nint window,int id);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint ReserveSendMessage(nint window,uint message,nint w,nint l);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] private static extern bool ReservePostMessage(nint window,uint message,nint w,nint l);
}
