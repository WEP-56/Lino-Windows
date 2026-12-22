using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    private static async Task CheckTargetTimezonesAsync(Grid host,CancellationToken token)
    {
        var root=Directory.CreateTempSubdirectory("Lino-TimeTargets-");
        Console.WriteLine("Owned fixture directory="+root.FullName);
        using var origin=new TcpListener(IPAddress.Loopback,0);
        origin.Start();
        int port=((IPEndPoint)origin.LocalEndpoint).Port;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var serve=ServeAsync(stop.Token);
        using var surface=new TabSurface
        {
            ProfileRoot=Path.Combine(root.FullName,"Profiles"),
            TimeDisplayZoneForSpace=id=>id switch{"tokyo"=>"Asia/Tokyo","ny"=>"America/New_York",_=>null}
        };
        host.Children.Add(surface);
        try
        {
            string? baseline=null;
            foreach(var zone in new[]{"default","tokyo","ny","default"})
            {
                string id=Guid.NewGuid().ToString("N");
                string url=$"http://127.0.0.1:{port}/";
                Require(await surface.ShowAsync(zone,id,url).WaitAsync(token),"Owned target page did not open");
                var core=((Panel)surface.Content).Children.OfType<WebView2>().Single().CoreWebView2;
                using var per=CancellationTokenSource.CreateLinkedTokenSource(token);
                per.CancelAfter(TimeSpan.FromSeconds(20));
                while(true)
                {
                    await Task.Delay(200,per.Token);
                    if(core.Source!=url)continue;
                    using var result=JsonDocument.Parse(await core.ExecuteScriptAsync("globalThis.report").WaitAsync(per.Token));
                    var row=result.RootElement;
                    if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("main",out _)||
                       !row.TryGetProperty("frame",out _)||!row.TryGetProperty("oopif",out _)||!row.TryGetProperty("nested",out _)||
                       !row.TryGetProperty("worker",out _)||!row.TryGetProperty("shared",out _)||
                       !row.TryGetProperty("service",out _))continue;
                    Console.WriteLine(zone+": "+row.GetRawText());
                    baseline??=row.GetProperty("main").GetString();
                    string? expected=zone switch{"tokyo"=>"Asia/Tokyo","ny"=>"America/New_York",_=>baseline};
                    Require(row.EnumerateObject().All(value=>value.Value.GetString()==expected),
                        "One or more owned first-script frame/worker targets did not inherit this Space time zone.");
                    break;
                }
                surface.CloseTab(id);
            }
        }
        finally
        {
            host.Children.Remove(surface);
            stop.Cancel();try{await serve;}catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        }

        async Task ServeAsync(CancellationToken ct)
        {
            while(true)
            {
                var client=await origin.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _=Reply(client,ct);
            }
        }
        async Task Reply(TcpClient client,CancellationToken ct)
        {
            using(client)
            using(var stream=client.GetStream())
            using(var per=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                per.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                    string? first=await reader.ReadLineAsync(per.Token);
                    if(first?.Split(' ') is not ["GET",var path,_])return;
                    while(await reader.ReadLineAsync(per.Token) is {Length:>0}){}
                    string mime="text/html; charset=utf-8",body="";
                    switch(path)
                    {
                        case "/":
                            body=$$"""
                                <!doctype html><script>
                                globalThis.report={main:Intl.DateTimeFormat().resolvedOptions().timeZone};
                                addEventListener('message',e=>{if(e.origin==='http://127.0.0.1:{{port}}'||e.origin==='http://localhost:{{port}}')report[e.data.kind]=e.data.zone;});
                                const worker=new Worker('/worker.js');
                                worker.onmessage=e=>report.worker=e.data;
                                try{const shared=new SharedWorker('/shared.js');shared.port.onmessage=e=>report.shared=e.data;shared.port.start();}catch{report.shared="unsupported";}
                                if(navigator.serviceWorker)navigator.serviceWorker.register('/service.js').then(async()=>{
                                  const reg=await navigator.serviceWorker.ready;
                                  const ch=new MessageChannel();ch.port1.onmessage=e=>report.service=e.data;
                                  reg.active.postMessage('zone',[ch.port2]);
                                }).catch(()=>report.service='failed');else report.service='unsupported';
                                </script><iframe src="/frame"></iframe><iframe src="http://localhost:{{port}}/oopif"></iframe>
                                """;
                            break;
                        case "/frame":case "/oopif":case "/nested":
                            body=$$"""<!doctype html><script>top.postMessage({kind:"{{path[1..]}}",zone:Intl.DateTimeFormat().resolvedOptions().timeZone},"http://127.0.0.1:{{port}}");</script>""";
                            if(path=="/oopif")body+=$"""<iframe src="http://127.0.0.1:{port}/nested"></iframe>""";
                            break;
                        case "/worker.js":
                            mime="text/javascript";body="postMessage(Intl.DateTimeFormat().resolvedOptions().timeZone);";break;
                        case "/shared.js":
                            mime="text/javascript";body="const zone=Intl.DateTimeFormat().resolvedOptions().timeZone;onconnect=e=>e.ports[0].postMessage(zone);";break;
                        case "/service.js":
                            mime="text/javascript";body="const zone=Intl.DateTimeFormat().resolvedOptions().timeZone;self.addEventListener('install',e=>e.waitUntil(skipWaiting()));self.addEventListener('activate',e=>e.waitUntil(clients.claim()));self.addEventListener('message',e=>e.ports[0].postMessage(zone));";break;
                    }
                    byte[] bytes=Encoding.UTF8.GetBytes(body);
                    var head=Encoding.ASCII.GetBytes($"HTTP/1.1 {(body.Length==0?"404 Not Found":"200 OK")}\r\nContent-Type: {mime}\r\nCache-Control: no-store\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head,per.Token);await stream.WriteAsync(bytes,per.Token);
                }
                catch(IOException){}catch(OperationCanceledException){}
            }
        }
    }
}