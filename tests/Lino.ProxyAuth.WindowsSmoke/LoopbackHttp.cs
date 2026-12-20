using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lino.ProxyAuth.WindowsSmoke;

internal sealed record SampleRequest(string Target,IReadOnlyDictionary<string,string> Headers);
internal sealed record SampleResponse(int Status,string Reason,string Title,string Extra="")
{
    public static SampleResponse Success(string title)=>new(200,"OK",title);
    public static SampleResponse ProxyChallenge(string realm)=>new(407,"Proxy Authentication Required","proxy challenge",$"Proxy-Authenticate: Basic realm=\"{realm}\"\r\n");
    public static SampleResponse OriginChallenge(string realm)=>new(401,"Unauthorized","origin challenge",$"WWW-Authenticate: Basic realm=\"{realm}\"\r\n");
}

internal sealed class LoopbackHttp(Func<SampleRequest,Task<SampleResponse>> handler) : IDisposable
{
    private readonly TcpListener listener=new(IPAddress.Loopback,0);
    private readonly CancellationTokenSource stop=new();
    private Task? acceptLoop;
    public Uri Base { get; private set; }=null!;
    public ConcurrentQueue<string> Errors { get; }=new();

    public void Start()
    {
        listener.ExclusiveAddressUse=true;
        listener.Start();
        Base=new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        acceptLoop=Accept();
    }

    private async Task Accept()
    {
        try {
            while (!stop.IsCancellationRequested) {
                var client=await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                _=Serve(client);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }

    private async Task Serve(TcpClient client)
    {
        try {
            using (client)
            using (var time=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            using (var stream=client.GetStream())
            using (var reader=new StreamReader(stream,Encoding.ASCII,false,1024,leaveOpen:true)) {
                time.CancelAfter(TimeSpan.FromSeconds(6));
                var line=await reader.ReadLineAsync(time.Token);
                if (line is null) return;
                var cells=line.Split(' ');
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                for (int i=0;i<64;i++) {
                    var field=await reader.ReadLineAsync(time.Token);
                    if (string.IsNullOrEmpty(field)) break;
                    int colon=field.IndexOf(':');
                    if (colon>0) headers[field[..colon]]=field[(colon+1)..].Trim();
                }
                SampleResponse reply=cells.Length==3 && cells[0]=="GET"
                    ? await handler(new(cells[1],headers))
                    : new(405,"Method Not Allowed","fixture only");
                var body=Encoding.UTF8.GetBytes("<!DOCTYPE html><link rel=icon href=data:,><title>"+reply.Title+"</title>");
                var pre=Encoding.ASCII.GetBytes($"HTTP/1.1 {reply.Status} {reply.Reason}\r\n{reply.Extra}Content-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                await stream.WriteAsync(pre,time.Token);
                await stream.WriteAsync(body,time.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { Errors.Enqueue(ex.GetType().Name); } // Never report request headers.
    }

    public void Dispose()
    {
        stop.Cancel(); listener.Stop();
        acceptLoop?.GetAwaiter().GetResult();
        // Active request continuations may still be acknowledging cancellation.
    }
}
