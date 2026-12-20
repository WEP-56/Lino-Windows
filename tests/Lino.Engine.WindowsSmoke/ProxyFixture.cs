using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lino.Engine.WindowsSmoke;

/// <summary>A synthetic loopback HTTP responder that records proxy-style absolute
/// request targets. This fixture never resolves, relays or connects to any destination.</summary>
sealed class ProxyFixture : IDisposable
{
    public const string Origin = "http://lino-proxy-smoke.test";
    public const string FailureOrigin = "http://lino-proxy-smoke.invalid";
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentQueue<string> requests = new();
    readonly string title;
    readonly bool spaceProfilePages;
    readonly string origin;
    public string Endpoint => $"http://127.0.0.1:{Port}";
    public int Port { get; }

    public ProxyFixture(string title, bool spaceProfilePages = false, string origin = Origin)
    {
        this.title = title;
        this.spaceProfilePages = spaceProfilePages;
        this.origin = origin;
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptAsync(stop.Token);
    }

    public int RequestCount => requests.Count;
    public bool Received(string absoluteUri) => requests.Contains(absoluteUri,StringComparer.Ordinal);

    async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                _ = RespondAsync(client,token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
    }

    async Task RespondAsync(TcpClient client,CancellationToken token)
    {
        using (client)
        using (var readLimit = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            readLimit.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream,Encoding.ASCII,detectEncodingFromByteOrderMarks:false,leaveOpen:true);
                var line = await reader.ReadLineAsync(readLimit.Token);
                var parts = line?.Split(' ',3);
                for (int i = 0; i < 100 && (await reader.ReadLineAsync(readLimit.Token)) is { Length: >0 }; i++) { }
                string? path = parts is [ "GET", var target, _ ] &&
                    Uri.TryCreate(target,UriKind.Absolute,out var uri) &&
                    uri.GetLeftPart(UriPartial.Authority) == origin ? uri.AbsolutePath : null;
                bool accepted = path == "/route" || (spaceProfilePages && (path is "/space-seed" or "/space-probe"));
                if (accepted) requests.Enqueue(parts![1]);
                var status = accepted ? "200 OK" : "404 Not Found";
                string script = path switch
                {
                    "/space-seed" => "<script>localStorage.setItem('lino_route_fixture','present');document.title+=':seeded'</script>",
                    "/space-probe" => "<script>document.title += (localStorage.getItem('lino_route_fixture')==='present' ? ':storage' : ':missing-storage')+(document.cookie.split(/; */).includes('lino_route_fixture=present') ? ':cookie' : ':missing-cookie')</script>",
                    _ => ""
                };
                var body = accepted ? Encoding.ASCII.GetBytes("<!doctype html><title>"+title+"</title>"+script) : [];
                string cookie = accepted && path == "/space-seed"
                    ? "Set-Cookie: lino_route_fixture=present; Max-Age=900; Path=/; SameSite=Lax\r\n" : "";
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html\r\nCache-Control: no-store\r\n{cookie}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header,readLimit.Token);
                await stream.WriteAsync(body,readLimit.Token);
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
