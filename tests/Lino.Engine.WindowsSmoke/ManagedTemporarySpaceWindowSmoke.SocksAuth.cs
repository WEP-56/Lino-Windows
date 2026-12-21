using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

internal static partial class ManagedTemporarySpaceWindowSmoke
{
    // No externally supplied names or credentials: the owned RFC1928/RFC1929
    // server only returns a marker for a generated .invalid destination.
    private static async Task CheckAuthenticatedSocksWindowAsync(MainWindow owner,BrowserProfile parent,
        string archivePath,CancellationToken token)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        listener.Start();
        var route=new SavedProxyProfile(Guid.NewGuid(),"Owned authenticated SOCKS5",$"socks5://{listener.LocalEndpoint}");
        string marker=Guid.NewGuid().ToString("N");
        string host=$"lino-owned-socks-{marker}.invalid";
        string path="/marker-"+marker;
        string address=$"http://{host}{path}";
        string title="Owned SOCKS5 authenticated marker "+marker;
        string user="fixture-"+Guid.NewGuid().ToString("N");
        string secret=Guid.NewGuid().ToString("N");
        using var secure=new SecureString();
        foreach(char c in secret) secure.AppendChar(c);
        using var credentials=new ManagedUpstreamCredentials(route,user,secure);
        // Ensure SOCKS5 byte-length validation occurs before any launch.
        using(var tooLong=new SecureString())
        {
            for(int i=0;i<128;i++) tooLong.AppendChar('\u00e9');
            try
            {
                using var invalid=new ManagedUpstreamCredentials(route,user,tooLong);
                throw new InvalidOperationException("Oversized SOCKS5 UTF-8 password accepted.");
            }
            catch(FormatException) { }
        }
        parent.Settings.SavedProxies.Add(route);
        var catalog=parent.Settings.SavedProxies.ToArray();
        var space=parent.Session.Spaces.Single();
        var tabs=space.Tabs.Select(tab=>tab.Id).ToArray();
        var prefs=space.Preferences.ToArray();
        var before=Application.Current.Windows.OfType<MainWindow>().ToHashSet();
        MainWindow? window=null;
        bool closed=false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? server=null;
        int markerCount=0, rejected=0, rejecting=0;
        var deniedAuth=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window=await owner.OpenManagedTemporarySpaceAsync(new(route,archivePath,credentials),token)
                ?? throw new InvalidOperationException("The real authenticated SOCKS5 managed Space could not open.");
            window.Closed+=(_,_)=>closed=true;
            if(!window.IsPrivateWindow || window.IsLocalAgentListening || listener.Pending())
                throw new InvalidOperationException("The SOCKS5 managed Space exposed its session or connected before admission.");
            try
            {
                credentials.RequireFor(route);
                throw new InvalidOperationException("The one-shot SOCKS5 credentials were reusable after startup.");
            }
            catch(FormatException) { }
            int front=window.ManagedTemporaryPortForFixture??throw new InvalidOperationException("No managed SOCKS5 frontend.");
            RequirePortHeld(front);
            server=ServeAsync(stop.Token);
            var surface=(TabSurface)window.FindName("Surface");
            var success=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failure=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string deniedAddress=$"https://lino-owned-denied-{marker}.invalid/";
            void OnPage(TabPageState page)
            {
                if(page.IsLoading) return;
                if(page.Url==address && page.Title==title) success.TrySetResult();
                if(Volatile.Read(ref rejecting)==1 && page.Error is {Length:>0}) failure.TrySetResult();
            }
            surface.PageChanged+=OnPage;
            try
            {
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(window,[address,null]);
                await AwaitProofAsync(success.Task,server,token);
                if(Volatile.Read(ref markerCount)!=1)
                    throw new InvalidOperationException("The exact marker was not delivered through authenticated SOCKS5.");
                Volatile.Write(ref rejecting,1);
                typeof(MainWindow).GetMethod("OpenUrl",Hidden)!.Invoke(window,[deniedAddress,null]);
                await AwaitProofAsync(Task.WhenAll(deniedAuth.Task,failure.Task),server,token);
                if(Volatile.Read(ref rejected)<1 || Volatile.Read(ref markerCount)!=1 ||
                    ((UIElement)window.FindName("ErrorBox")).Visibility!=Visibility.Visible)
                    throw new InvalidOperationException("Rejected SOCKS5 credentials did not fail visibly without an origin marker.");
            }
            finally {surface.PageChanged-=OnPage;}
            window.Close();
            var retired=window.ManagedTemporaryRetirement;
            if(!retired.IsCompleted) RequirePortHeld(front);
            await retired.WaitAsync(token);
            await RequirePortClosedAsync(front,token);
            if(!closed || !before.SetEquals(Application.Current.Windows.OfType<MainWindow>()) || !owner.IsVisible ||
                !parent.Settings.SavedProxies.SequenceEqual(catalog) || !space.Tabs.Select(tab=>tab.Id).SequenceEqual(tabs) ||
                !space.Preferences.SequenceEqual(prefs) || parent.Store.GetHistory(space.Id).Count!=0)
                throw new InvalidOperationException("Managed SOCKS5 changed its normal owner or persisted temporary data.");
            Console.WriteLine("PASS managed MainWindow SOCKS5 username/password reached owned exact marker, auth refusal sent no CONNECT; retired frontend and retained normal owner");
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
                try {if(server is not null) await WebViewFrontendGateSmoke.DrainServerAsync(server,stop.Token);}
                finally {parent.Settings.SavedProxies.Remove(route);}
            }
        }

        async Task ServeAsync(CancellationToken cancel)
        {
            byte[] expectedUser=Encoding.UTF8.GetBytes(user), expectedSecret=Encoding.UTF8.GetBytes(secret);
            try
            {
                for(int i=0;i<32;i++)
                {
                    using var peer=await listener.AcceptTcpClientAsync(cancel).ConfigureAwait(false);
                    using var budget=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    budget.CancelAfter(TimeSpan.FromSeconds(5));
                    var ct=budget.Token;
                    using var stream=peer.GetStream();
                    byte[] greeting=new byte[2];
                    // Chromium and the child may close empty speculative sockets.
                    if(await stream.ReadAsync(greeting.AsMemory(0,1),ct)!=1) continue;
                    await stream.ReadExactlyAsync(greeting.AsMemory(1,1),ct);
                    if(greeting[0]!=5 || greeting[1]==0)
                        throw new InvalidOperationException("Invalid SOCKS5 greeting.");
                    byte[] methods=new byte[greeting[1]];
                    await stream.ReadExactlyAsync(methods,ct);
                    if(!methods.Contains((byte)2))
                        throw new InvalidOperationException("The configured client did not offer username/password authentication.");
                    await stream.WriteAsync(new byte[]{5,2},ct);
                    byte[] authHeader=new byte[2];
                    await stream.ReadExactlyAsync(authHeader,ct);
                    if(authHeader[0]!=1 || authHeader[1]==0)
                        throw new InvalidOperationException("Invalid RFC1929 user field.");
                    byte[] username=new byte[authHeader[1]];
                    await stream.ReadExactlyAsync(username,ct);
                    byte[] length=new byte[1];
                    await stream.ReadExactlyAsync(length,ct);
                    if(length[0]==0) throw new InvalidOperationException("Empty RFC1929 password.");
                    byte[] password=new byte[length[0]];
                    try
                    {
                        await stream.ReadExactlyAsync(password,ct);
                        if(!CryptographicOperations.FixedTimeEquals(username,expectedUser) ||
                            !CryptographicOperations.FixedTimeEquals(password,expectedSecret))
                            throw new InvalidOperationException("The exact synthetic SOCKS5 credentials did not reach the owned server.");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(username);
                        CryptographicOperations.ZeroMemory(password);
                    }
                    if(Volatile.Read(ref rejecting)==1)
                    {
                        await stream.WriteAsync(new byte[]{1,1},ct);
                        int n=0;
                        try {n=await stream.ReadAsync(new byte[1],ct);}
                        catch(IOException error) when(error.InnerException is SocketException {SocketErrorCode:SocketError.ConnectionReset or SocketError.ConnectionAborted}) {}
                        if(n!=0) throw new InvalidOperationException("SOCKS5 attempted CONNECT after rejected authentication.");
                        Interlocked.Increment(ref rejected);
                        deniedAuth.TrySetResult();
                        continue;
                    }
                    await stream.WriteAsync(new byte[]{1,0},ct);
                    byte[] request=new byte[4];
                    await stream.ReadExactlyAsync(request,ct);
                    if(request[0]!=5 || request[1]!=1 || request[2]!=0)
                        throw new InvalidOperationException("The managed SOCKS5 route attempted a non-CONNECT operation.");
                    int addressLength=request[3] switch {1=>4,4=>16,3=>await ReadLengthAsync(stream,ct),_=>throw new InvalidOperationException("Invalid SOCKS5 address type.")};
                    byte[] target=new byte[addressLength+2];
                    await stream.ReadExactlyAsync(target,ct);
                    bool exact=request[3]==3 && Encoding.ASCII.GetString(target,0,addressLength)==host &&
                        BinaryPrimitives.ReadUInt16BigEndian(target.AsSpan(addressLength,2))==80;
                    // Never dial any destination, including unexpected background requests.
                    await stream.WriteAsync(new byte[]{5,exact?(byte)0:(byte)5,0,1,127,0,0,1,0,0},ct);
                    if(!exact) continue;
                    string header=await ReadSocksMarkerHeaderAsync(stream,ct);
                    if(!header.StartsWith("GET "+path+" HTTP/1.1\r\n",StringComparison.Ordinal) ||
                        !header.Contains("Host: "+host+"\r\n",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Unexpected SOCKS5 marker request.");
                    if(Interlocked.Increment(ref markerCount)!=1)
                        throw new InvalidOperationException("Duplicate SOCKS5 marker.");
                    string body=$"<html><title>{title}</title><link rel=\"icon\" href=\"data:,\"></html>";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),ct);
                }
                throw new InvalidOperationException("SOCKS5 fixture connection budget exceeded.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(expectedUser);
                CryptographicOperations.ZeroMemory(expectedSecret);
            }
        }
    }

    private static async Task<int> ReadLengthAsync(Stream stream,CancellationToken token)
    {
        byte[] one=new byte[1];
        await stream.ReadExactlyAsync(one,token);
        return one[0]>0?one[0]:throw new InvalidOperationException("Empty SOCKS5 domain.");
    }

    private static async Task<string> ReadSocksMarkerHeaderAsync(Stream stream,CancellationToken token)
    {
        byte[] bytes=new byte[8192];
        for(int n=1;n<=bytes.Length;n++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(n-1,1),token);
            if(n>=4 && bytes.AsSpan(n-4,4).SequenceEqual("\r\n\r\n"u8)) return Encoding.ASCII.GetString(bytes,0,n);
        }
        throw new InvalidOperationException("SOCKS5 marker header exceeded fixture bound.");
    }

    private static async Task AwaitProofAsync(Task proof,Task server,CancellationToken token)
    {
        await (await Task.WhenAny(proof,server).WaitAsync(token));
        if(!proof.IsCompletedSuccessfully) throw new InvalidOperationException("The owned SOCKS5 fixture ended before browser proof.");
    }
}
