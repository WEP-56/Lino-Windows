using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lino.Chrome.WindowsSmoke;

sealed class ContentFullscreenFixture : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback,0);
    readonly CancellationTokenSource stop = new();
    int documentRequests;
    public string Origin { get; }
    public int DocumentRequests => Volatile.Read(ref documentRequests);

    public ContentFullscreenFixture()
    {
        listener.Start();
        Origin = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        _ = ListenAsync(stop.Token);
    }

    async Task ListenAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
                _ = ReplyAsync(await listener.AcceptTcpClientAsync(token),token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
    }

    async Task ReplyAsync(TcpClient client,CancellationToken token)
    {
        try
        {
            using (client)
            using (var socket = client.GetStream())
            using (var reader = new StreamReader(socket,Encoding.ASCII,leaveOpen:true))
            {
                string? start = await reader.ReadLineAsync(token);
                if (start==null)return;
                while ((await reader.ReadLineAsync(token)) is { Length: >0 }) { }
                var destination = start.Split(' ',3).ElementAtOrDefault(1);
                if(destination!="/favicon.ico") Interlocked.Increment(ref documentRequests);
                string contents = destination == "/fullscreen" ? """
                    <!doctype html><meta charset=utf-8><title>Fullscreen fixture ready</title>
                    <style>body{font:18px sans-serif;margin:40px}main{background:#eef3fa;padding:30px}
                    main:fullscreen{display:grid;place-content:center;background:#233243;color:white}
                    button{font:inherit;padding:10px}</style><main id="card">
                    <button id="request">Enter page fullscreen</button><button id="leave">Leave page fullscreen</button></main>
                    <script>
                      const card=document.querySelector('#card');
                      document.querySelector('#request').onclick=()=>card.requestFullscreen().catch(()=>document.title='Fullscreen fixture denied');
                      document.querySelector('#leave').onclick=()=>document.exitFullscreen();
                      document.addEventListener('fullscreenchange',()=>{
                        document.title=document.fullscreenElement?'Fullscreen fixture entered':'Fullscreen fixture exited';
                      });
                    </script>
                    """ : destination == "/find-in-page"
                    ? "<!doctype html><title>Find fixture ready</title><p>FIND-LINO</p><p>FIND-LINO</p>"
                    : "<!doctype html><title>Fullscreen fixture next tab</title><p>Second local tab</p>";
                var body = Encoding.UTF8.GetBytes(contents);
                await socket.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"),token);
                await socket.WriteAsync(body,token);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        stop.Dispose();
    }
}
