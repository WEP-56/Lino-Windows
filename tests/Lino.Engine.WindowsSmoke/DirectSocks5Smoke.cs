using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

/// <summary>Direct WebView2 SOCKS5, with localhost-only synthetic replies and no forwarding.</summary>
internal static class DirectSocks5Smoke
{
    internal static async Task RunAsync(TabSurface surface)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        string id=Guid.NewGuid().ToString("N"),host=$"lino-direct-socks-{id}.invalid";
        string path="/socks-fixture?run="+id,address="http://"+host+path;
        const string marker="Lino direct SOCKS5 marker";
        using var accepting=new Stub(host,path,marker,deny:false);
        using var refusing=new Stub(host,path,marker,deny:true);
        var prior=surface.ProxyForSpace;
        string yesSpace="socks-allowed-"+id,noSpace="socks-denied-"+id;
        surface.ProxyForSpace=space=>space==yesSpace ? accepting.Endpoint :
            space==noSpace ? refusing.Endpoint : prior?.Invoke(space);
        try
        {
            var ok=await Show(yesSpace);
            if (ok.Title!=marker || accepting.Connects==0 || accepting.Markers==0 || refusing.Connects!=0)
                throw new InvalidOperationException("The marker did not arrive via the exact owned SOCKS5 CONNECT.");
            int oldMarkers=accepting.Markers;
            var failed=await Show(noSpace);
            if (failed.Error==null || failed.Error.StartsWith("Cannot start this tab:",StringComparison.Ordinal) ||
                failed.Title==marker || refusing.Connects==0 || refusing.Markers!=0 || accepting.Markers!=oldMarkers)
                throw new InvalidOperationException("The owned SOCKS5 refusal did not leave a native navigation error with no alternate marker.");
            Console.WriteLine("PASS direct WebView2 SOCKS5 requested the reserved hostname and used the synthetic reply; an exact refusal remained a navigation error");
        }
        finally
        {
            surface.CloseTab(yesSpace);
            surface.CloseTab(noSpace);
            surface.ProxyForSpace=prior;
        }

        async Task<TabPageState> Show(string space)
        {
            var result=new TaskCompletionSource<TabPageState>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(TabPageState page)
            {
                if (page.TabId==space && !page.IsLoading && (page.Error!=null ||
                    page.Url==address && page.Title==marker))
                    result.TrySetResult(page);
            }
            surface.PageChanged+=Observe;
            try
            {
                if (!await surface.ShowAsync(space,space,address).WaitAsync(budget.Token))
                    throw new InvalidOperationException("The SOCKS5 fixture tab was not admitted.");
                return await result.Task.WaitAsync(budget.Token);
            }
            catch (OperationCanceledException ex) when (budget.IsCancellationRequested)
            {
                throw new TimeoutException($"Direct SOCKS5 timed out ({space}); accepted CONNECTs={accepting.Connects}, success markers={accepting.Markers}, refused CONNECTs={refusing.Connects}.",ex);
            }
            finally { surface.PageChanged-=Observe; }
        }
    }

    private sealed class Stub : IDisposable
    {
        private readonly TcpListener listener=new(IPAddress.Loopback,0);
        private readonly CancellationTokenSource stop=new();
        private readonly byte[] destination;
        private readonly byte[] response;
        private readonly string path;
        private readonly bool deny;
        private int connects,markers;
        internal int Connects=>Volatile.Read(ref connects);
        internal int Markers=>Volatile.Read(ref markers);
        internal string Endpoint { get; }

        internal Stub(string host,string path,string marker,bool deny)
        {
            destination=Encoding.ASCII.GetBytes(host);
            this.path=path;
            this.deny=deny;
            string body="<title>"+marker+"</title>";
            response=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            listener.Start();
            Endpoint=$"socks5://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            _=ListenAsync(stop.Token);
        }

        private async Task ListenAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var client=await listener.AcceptTcpClientAsync(token);
                    _=ReplyAsync(client,token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocketException) when (token.IsCancellationRequested) { }
        }

        private async Task ReplyAsync(TcpClient client,CancellationToken token)
        {
            using (client)
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    using var stream=client.GetStream();
                    var greeting=new byte[2];
                    await stream.ReadExactlyAsync(greeting,limit.Token);
                    if (greeting is not [5,>0 and <=8]) return;
                    var methods=new byte[greeting[1]];
                    await stream.ReadExactlyAsync(methods,limit.Token);
                    if (!methods.Contains((byte)0)) return;
                    await stream.WriteAsync(new byte[]{5,0},limit.Token);

                    var request=new byte[5];
                    await stream.ReadExactlyAsync(request,limit.Token);
                    if (request is not [5,1,0,3,var length] || length!=destination.Length) return;
                    var target=new byte[length+2];
                    await stream.ReadExactlyAsync(target,limit.Token);
                    if (!target.Take(length).SequenceEqual(destination) || target[^2]!=0 || target[^1]!=80) return;
                    Interlocked.Increment(ref connects);
                    byte status=deny ? (byte)5 : (byte)0; // Connection refused or success.
                    await stream.WriteAsync(new byte[]{5,status,0,1,0,0,0,0,0,0},limit.Token);
                    if (deny) return;

                    using var reader=new StreamReader(stream,Encoding.ASCII,false,leaveOpen:true);
                    string? line=await reader.ReadLineAsync(limit.Token);
                    if (line!=$"GET {path} HTTP/1.1") return;
                    for (int i=0;i<40;i++)
                    {
                        if (await reader.ReadLineAsync(limit.Token) is not { } header) return;
                        if (header.Length!=0) continue;
                        Interlocked.Increment(ref markers);
                        await stream.WriteAsync(response,limit.Token);
                        return;
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }
    }
}
