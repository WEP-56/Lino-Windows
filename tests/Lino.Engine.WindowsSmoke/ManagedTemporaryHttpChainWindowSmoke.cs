using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    private static async Task CheckHttpChainWindowsAsync(MainWindow owner,BrowserProfile ownerProfile,
        string archivePath,CancellationToken token)
    {
        foreach(bool reject in new[]{false,true})
        {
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
            MainWindow? window=null;
            bool closed=false;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task? service=null;
            Task<TcpClient>? unexpectedExit=null;
            try
            {
                if(!reject)
                {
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

                window=await owner.OpenManagedTemporarySpaceAsync(new(entry,archivePath,SecondHop:exit),token)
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
                var firstService=ServeChainEntryAsync(first,exitAddress,authority,path,address,response,body,reject,stop.Token);
                service=reject?firstService:Task.WhenAll(firstService,
                    ServeChainExitAsync(second,authority,path,address,response,body,stop.Token));

                var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var surface=(TabSurface)window.FindName("Surface");
                void OnPage(TabPageState page)
                {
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
                    var completed=await Task.WhenAny(ended.Task,service).WaitAsync(token);
                    await completed; // Report an early wire/browser failure without waiting for the other side.
                    await Task.WhenAll(ended.Task,service).WaitAsync(TimeSpan.FromSeconds(15),token);
                    if(reject && ((UIElement)window.FindName("ErrorBox")).Visibility!=Visibility.Visible)
                        throw new InvalidOperationException("A rejected chain did not visibly fail.");
                }
                finally {surface.PageChanged-=OnPage;}

                window.Close();
                var retirement=window.ManagedTemporaryRetirement;
                if(!retirement.IsCompleted) RequirePortHeld(port);
                await retirement.WaitAsync(token);
                await RequirePortClosedAsync(port,token);
                if(!closed || !before.SetEquals(Application.Current.Windows.OfType<MainWindow>()) ||
                   !settings.SavedProxies.SequenceEqual(catalog) || !ownerSpace.Tabs.Select(t=>t.Id).SequenceEqual(tabs) ||
                   !ownerSpace.Preferences.SequenceEqual(preferences) || ownerProfile.Store.GetHistory(ownerSpace.Id).Count!=0)
                    throw new InvalidOperationException("The managed chain changed the normal window, catalog, route or history.");
            }
            finally
            {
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

    private static async Task ServeChainEntryAsync(TcpListener first,IPEndPoint second,string authority,
        string path,string address,string response,string body,bool reject,CancellationToken token)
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
                return;
            }
            await WriteChainAsync(incoming,ChainAccepted,wire);
            try {connect=await WebViewFrontendGateSmoke.ReadHeaderAsync(incoming,wire);}
            catch(IOException) {continue;}
            catch(OperationCanceledException) when(!token.IsCancellationRequested) {continue;}
            // A non-marker Chromium request cannot create a connection to B.
            if(!ChainRequest(connect,"CONNECT "+authority)) continue;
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
            return;
        }
        throw new InvalidOperationException("The first hop exceeded its bounded request allowance.");
    }

    private static async Task ServeChainExitAsync(TcpListener second,string authority,string path,string address,
        string response,string body,CancellationToken token)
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
    }

    private const string ChainAccepted="HTTP/1.1 200 Connection Established\r\n\r\n";
    private static bool ChainRequest(string header,string line)=>
        header.StartsWith(line+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
        header.StartsWith(line+" HTTP/1.0\r\n",StringComparison.Ordinal);
    private static ValueTask WriteChainAsync(Stream stream,string value,CancellationToken token)=>
        stream.WriteAsync(Encoding.ASCII.GetBytes(value).AsMemory(),token);
}
