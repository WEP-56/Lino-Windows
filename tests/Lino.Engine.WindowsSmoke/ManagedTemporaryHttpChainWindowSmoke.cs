using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    private static async Task CheckHttpChainWindowsAsync(MainWindow owner,BrowserProfile ownerProfile,
        string archivePath,CancellationToken token)
    {
        foreach(bool reject in new[]{false,true})
        {
            string scenario=reject?"entry-refusal":"marker";
            Console.WriteLine($"HTTP chain {scenario}: selecting fresh managed window");
            using var first=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            using var second=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            first.Start();
            second.Start();
            var entry=new SavedProxyProfile(Guid.NewGuid(),"Fixture first HTTP proxy",$"http://{first.LocalEndpoint}");
            var exit=new SavedProxyProfile(Guid.NewGuid(),"Fixture second HTTP proxy",$"http://{second.LocalEndpoint}");
            var settings=ownerProfile.Settings;
            var before=Application.Current.Windows.OfType<MainWindow>().ToHashSet();
            var ownerSpace=ownerProfile.Session.Spaces.Single();
            var tabs=ownerSpace.Tabs.Select(t=>t.Id).ToArray();
            var preferences=ownerSpace.Preferences.ToArray();
            settings.SavedProxies.AddRange([entry,exit]);
            var catalog=settings.SavedProxies.ToArray();
            var originalPairs=settings.SavedHttpChains;
            var pair=SavedHttpProxyChains.Create("Native ordered pair",entry,exit,catalog,originalPairs);
            if(!owner.SaveNamedHttpPairs([..originalPairs,pair]) ||
                ownerProfile.Store.LoadSettings().SavedHttpChains.LastOrDefault()!=pair)
                throw new InvalidOperationException("The real settings save path did not round-trip the named pair.");
            pair=ownerProfile.Store.LoadSettings().SavedHttpChains.Last();
            MainWindow? window=null;
            bool closed=false;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task? service=null;
            Task<TcpClient>? unexpectedExit=null;
            try
            {
                if(!reject)
                {
                    var chosen=ManagedTemporarySpaceDialog.SelectPreset(pair,archivePath,catalog,settings.SavedHttpChains)
                        ?? throw new InvalidOperationException("The named pair was not selectable.");
                    settings.SavedProxies.Remove(exit);
                    try
                    {
                        if(await owner.OpenManagedTemporarySpaceAsync(chosen,token) is not null ||
                            ManagedTemporarySpaceDialog.SelectPreset(pair,archivePath,settings.SavedProxies,settings.SavedHttpChains) is not null)
                            throw new InvalidOperationException("A removed pair hop was offered or launched.");
                    }
                    finally {settings.SavedProxies.Add(exit);}
                    settings.SavedHttpChains=originalPairs;
                    try
                    {
                        if(await owner.OpenManagedTemporarySpaceAsync(chosen,token) is not null)
                            throw new InvalidOperationException("A removed pair was launched from a stale selection.");
                    }
                    finally {settings.SavedHttpChains=[..originalPairs,pair];}
                    var stale=exit with {Endpoint=entry.Endpoint};
                    if(await owner.OpenManagedTemporarySpaceAsync(new(entry,archivePath,SecondHop:stale),token) is not null)
                        throw new InvalidOperationException("A stale chain profile opened a managed window.");
                    try
                    {
                        _=await owner.OpenManagedTemporarySpaceAsync(new(entry,archivePath,SecondHop:entry),token);
                        throw new InvalidOperationException("A duplicate chain profile did not fail.");
                    }
                    catch(FormatException) { }
                    if(!before.SetEquals(Application.Current.Windows.OfType<MainWindow>()))
                        throw new InvalidOperationException("A rejected chain selection changed the window set.");
                }
                else unexpectedExit=second.AcceptTcpClientAsync(stop.Token).AsTask();

                var selected=ManagedTemporarySpaceDialog.SelectPreset(pair,archivePath,catalog,settings.SavedHttpChains)
                    ?? throw new InvalidOperationException("The named preset resolver did not return the expected pair.");
                window=await owner.OpenManagedTemporarySpaceAsync(selected,token)
                    ?? throw new InvalidOperationException("The staged two-hop managed window did not open.");
                window.Closed+=(_,_)=>closed=true;
                if(first.Pending() || second.Pending() || unexpectedExit?.IsCompleted==true)
                    throw new InvalidOperationException("The two-hop window sent startup traffic before the user tab.");
                int port=window.ManagedTemporaryPortForFixture ?? throw new InvalidOperationException("The chain front did not bind.");
                RequirePortHeld(port);

                string marker=Guid.NewGuid().ToString("N");
                string host=$"lino-owned-chain-{marker}.invalid";
                string path="/managed-chain-"+marker;
                string address=$"{(reject?"https":"http")}://{host}{path}";
                string authority=$"{host}:{(reject?443:80)}";
                string body=$"<html><title>{marker}</title><link rel=\"icon\" href=\"data:,\"></html>";
                string response=$"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                var exitAddress=(IPEndPoint)second.LocalEndpoint;
                var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var wireReady=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var firstService=ServeChainEntryAsync(first,exitAddress,authority,path,address,response,body,
                    reject,wireReady,ended.Task,stop.Token);
                service=reject?firstService:Task.WhenAll(firstService,
                    ServeChainExitAsync(second,authority,path,address,response,body,wireReady.Task,stop.Token));

                var surface=(TabSurface)window.FindName("Surface");
                TabPageState? last=null;
                uint browserPid=0;
                Console.WriteLine($"HTTP chain {scenario}: managed front {port} ready, opening real tab");
                void OnPage(TabPageState page)
                {
                    last=page;
                    if(browserPid==0)
                    {
                        browserPid=((Grid)surface.Content).Children.OfType<WebView2>()
                            .FirstOrDefault(view=>view.CoreWebView2 is not null)?.CoreWebView2?.BrowserProcessId??0;
                        if(browserPid!=0) Console.WriteLine($"HTTP chain {scenario}: tab WebView browser PID {browserPid}");
                    }
                    if(page.IsLoading) return;
                    if(page.Title==marker && !reject && page.Url==address) ended.TrySetResult();
                    else if(page.Error is {Length:>0} && reject) ended.TrySetResult();
                    else if(page.Title==marker || page.Error is {Length:>0})
                        ended.TrySetException(new InvalidOperationException("The two-hop tab returned the wrong outcome."));
                }
                surface.PageChanged+=OnPage;
                try
                {
                    typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(window,[address,null]);
                    var proof=Task.WhenAll(ended.Task,wireReady.Task);
                    var completed=await Task.WhenAny(proof,service).WaitAsync(TimeSpan.FromSeconds(30),token);
                    await completed; // Surface an early service fault instead of waiting for navigation timeout.
                    await proof.WaitAsync(TimeSpan.FromSeconds(2),token);
                    if(reject && ((UIElement)window.FindName("ErrorBox")).Visibility!=Visibility.Visible)
                        throw new InvalidOperationException("A rejected chain did not visibly fail.");
                    Console.WriteLine($"HTTP chain {scenario}: wire and browser confirmed; PID {browserPid}; retiring window");
                }
                catch(Exception error)
                {
                    Console.WriteLine($"HTTP chain {scenario}: PID={browserPid}; wire={wireReady.Task.Status}; "+
                        $"browser={ended.Task.Status}; first={firstService.Status}; service={service.Status}; "+
                        $"page-loading={last?.IsLoading}; page-error={last?.Error??"(none)"}; marker={last?.Title==marker}");
                    throw new InvalidOperationException($"The {scenario} chain did not reach its expected browser/wire outcome.",error);
                }
                finally {surface.PageChanged-=OnPage;}

                window.Close();
                var retirement=window.ManagedTemporaryRetirement;
                if(!retirement.IsCompleted) RequirePortHeld(port);
                await retirement.WaitAsync(token);
                await RequirePortClosedAsync(port,token);
                if(!closed || !before.SetEquals(Application.Current.Windows.OfType<MainWindow>()) ||
                   !settings.SavedProxies.SequenceEqual(catalog) || !settings.SavedHttpChains.SequenceEqual([..originalPairs,pair]) ||
                   !ownerSpace.Tabs.Select(t=>t.Id).SequenceEqual(tabs) ||
                   !ownerSpace.Preferences.SequenceEqual(preferences) || ownerProfile.Store.GetHistory(ownerSpace.Id).Count!=0)
                    throw new InvalidOperationException("The managed chain changed the normal window, catalog, route or history.");
                Console.WriteLine($"HTTP chain {scenario}: front closed after exact browser retirement");
            }
            finally
            {
                settings.SavedHttpChains=originalPairs;
                try
                {
                    if(window is not null && !closed) window.Close();
                    if(window is not null) await window.ManagedTemporaryRetirement.WaitAsync(TimeSpan.FromSeconds(20));
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        if(service is not null) await WebViewFrontendGateSmoke.DrainServerAsync(service,stop.Token);
                        if(unexpectedExit is not null)
                        {
                            try
                            {
                                using var unexpected=await unexpectedExit.WaitAsync(TimeSpan.FromSeconds(2));
                                throw new InvalidOperationException("First-hop refusal still contacted the reachable second hop.");
                            }
                            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
                        }
                    }
                    finally {settings.SavedProxies.Remove(exit);settings.SavedProxies.Remove(entry);}
                }
            }
        }
        Console.WriteLine("PASS actual managed window used both owned HTTP hops in order; first-hop refusal never contacted the reachable exit");
    }

    internal static async Task ServeChainEntryAsync(TcpListener first,IPEndPoint second,string authority,
        string path,string address,string response,string body,bool reject,TaskCompletionSource wireReady,
        Task browserEnded,CancellationToken token)
    {
        for(int attempt=0;attempt<24;attempt++)
        {
            using var peer=await first.AcceptTcpClientAsync(token);
            using var incoming=peer.GetStream();
            using var requestBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
            requestBudget.CancelAfter(TimeSpan.FromSeconds(4));
            var wire=requestBudget.Token;
            string connect=await WebViewFrontendGateSmoke.ReadHeaderAsync(incoming,wire);
            if(!ChainRequest(connect,$"CONNECT {second}"))
                throw new InvalidOperationException("The first hop did not receive CONNECT to the exact owned exit.");
            if(reject)
            {
                await WriteChainAsync(incoming,"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",wire);
                if(wireReady.TrySetResult()) Console.WriteLine("HTTP chain entry-refusal: first exact CONNECT rejected");
                continue; // Chromium may retry while unwinding. Every retry is rejected, never dial B.
            }
            await WriteChainAsync(incoming,ChainAccepted,wire);
            try {connect=await WebViewFrontendGateSmoke.ReadHeaderAsync(incoming,wire);}
            catch(IOException) {continue;}
            catch(OperationCanceledException) when(!token.IsCancellationRequested) {continue;}
            // A non-marker Chromium request cannot create a connection to B.
            if(!ChainRequest(connect,"CONNECT "+authority)) continue;
            Console.WriteLine("HTTP chain marker: first hop saw exact marker CONNECT for owned exit");
            using var peerB=new TcpClient(AddressFamily.InterNetwork);
            await peerB.ConnectAsync(second.Address,second.Port,wire);
            using var outgoing=peerB.GetStream();
            await WriteChainAsync(outgoing,connect,wire);
            if(await WebViewFrontendGateSmoke.ReadHeaderAsync(outgoing,wire)!=ChainAccepted)
                throw new InvalidOperationException("Owned exit did not establish the marker connection.");
            await WriteChainAsync(incoming,ChainAccepted,wire);

            string get=await WebViewFrontendGateSmoke.ReadHeaderAsync(incoming,wire);
            if(!ChainRequest(get,"GET "+path) && !ChainRequest(get,"GET "+address))
                throw new InvalidOperationException("The first hop received an unexpected tunneled request.");
            await WriteChainAsync(outgoing,get,wire);
            if(await WebViewFrontendGateSmoke.ReadHeaderAsync(outgoing,wire)!=response)
                throw new InvalidOperationException("The first hop did not receive the exit's marker response.");
            byte[] payload=new byte[body.Length];
            await outgoing.ReadExactlyAsync(payload.AsMemory(),wire);
            if(!payload.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(body)))
                throw new InvalidOperationException("The exit marker changed in the first hop.");
            await WriteChainAsync(incoming,response,wire);
            await incoming.WriteAsync(payload.AsMemory(),wire);
            if(wireReady.TrySetResult()) Console.WriteLine("HTTP chain marker: first hop forwarded exact exit response");
            // Keep both opted-in fixture sockets alive until downstream proves
            // delivery; immediate close can defeat the managed relay half-close.
            await browserEnded.WaitAsync(token);
            return;
        }
        throw new InvalidOperationException("The first hop exceeded its bounded request allowance.");
    }

    internal static async Task ServeChainExitAsync(TcpListener second,string authority,string path,string address,
        string response,string body,Task markerForwarded,CancellationToken token)
    {
        using var peer=await second.AcceptTcpClientAsync(token);
        using var stream=peer.GetStream();
        if(!ChainRequest(await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,token),"CONNECT "+authority))
            throw new InvalidOperationException("The exit did not receive CONNECT to the exact synthetic marker.");
        await WriteChainAsync(stream,ChainAccepted,token);
        string get=await WebViewFrontendGateSmoke.ReadHeaderAsync(stream,token);
        if(!ChainRequest(get,"GET "+path) && !ChainRequest(get,"GET "+address))
            throw new InvalidOperationException("The exit received an unexpected tunneled request.");
        await WriteChainAsync(stream,response+body,token);
        Console.WriteLine("HTTP chain marker: exit sent exact marker response");
        await markerForwarded.WaitAsync(token);
    }

    private const string ChainAccepted="HTTP/1.1 200 Connection Established\r\n\r\n";
    private static bool ChainRequest(string header,string line)=>
        header.StartsWith(line+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
        header.StartsWith(line+" HTTP/1.0\r\n",StringComparison.Ordinal);
    private static ValueTask WriteChainAsync(Stream stream,string value,CancellationToken token)=>
        stream.WriteAsync(Encoding.ASCII.GetBytes(value).AsMemory(),token);
}
