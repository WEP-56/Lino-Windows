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
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> pathRequests=new();
    public int RequestsFor(string path)=>pathRequests.GetValueOrDefault(path);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> pathMethods=new();
    public string? MethodFor(string path)=>pathMethods.GetValueOrDefault(path);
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
                if(destination is not null)
                {
                    pathMethods[destination]=start.Split(' ',3)[0];
                    pathRequests.AddOrUpdate(destination,1,(_,count)=>count+1);
                }
                string contents = destination == "/workspace-corners" ? """
                    <!doctype html><meta charset=utf-8><title>Workspace corners ready</title>
                    <style>html,body{margin:0;height:100%;background:#ff00ff}
                    button{position:absolute;left:20px;top:50px;width:100px;height:40px}</style>
                    <button id="full">Fullscreen</button><script>
                    document.getElementById('full').addEventListener('click',e=>{
                       if(e.isTrusted)document.documentElement.requestFullscreen();
                    });
                    </script>
                    """ : destination == "/workspace-corners-next" ?
                    "<!doctype html><title>Workspace corners next</title><style>html,body{margin:0;background:#ff00ff;height:100%}</style>"
                    : destination == "/fullscreen" ? """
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
                    : destination=="/agent-page" ? """
                    <!doctype html><meta charset=utf-8><title>Agent fixture ready</title>
                    <style>body{font:16px sans-serif;margin:12px}button,input{display:block;margin:4px}</style>
                    <p>AGENT-VISIBLE-MARKER</p><p hidden>HIDDEN-FIXTURE-MARKER</p>
                    <div style="position:absolute;left:-2000px;top:20px">OFFSCREEN-FIXTURE-MARKER</div>
                    <div style="position:absolute;left:220px;top:90px;width:240px;height:24px">OCCLUDED-FIXTURE-MARKER</div>
                    <div style="position:absolute;left:218px;top:88px;width:260px;height:30px;background:white;z-index:10"></div>
                    <button type=button id=click>Click marker</button>
                    <input id=ordinary placeholder="Enter ordinary text" value="EXISTING-FIELD-VALUE" autocomplete=off>
                    <form><input type=password aria-label="Password" value="PASSWORD-FIXTURE-MARKER">
                    <input type=submit value="Submit"></form>
                    <input name=token placeholder="TOKEN-FIXTURE-MARKER" value="SECRET">
                    <button type=button hidden>Hidden button</button>
                    <a href="https://example.invalid/">External link</a>
                    <a href="/agent-page" target="_blank">New-window link</a>
                    <a href="/agent-page" ping="/other">Pinging link</a>
                    <script>
                    document.querySelector('#click').onclick=()=>document.title='Agent fixture clicked';
                    document.querySelector('#ordinary').oninput=e=>{if(e.target.value==='hello Lino')document.title='Agent fixture filled';};
                    </script>
                    """ : destination=="/agent-navigation" ? """
                    <!doctype html><meta charset=utf-8><title>Agent navigation source</title>
                    <p>AGENT-NAVIGATION-SOURCE</p>
                    <a href="/agent-navigation-destination">Open owned page</a>
                    <a href="https://example.invalid/">Foreign link</a>
                    """ : destination=="/agent-navigation-destination" ?
                    "<!doctype html><title>Agent navigation destination</title><p>AGENT-NAVIGATION-DESTINATION</p>"
                    : destination=="/agent-goto-destination" ?
                    "<!doctype html><title>Agent goto destination</title><p>AGENT-GOTO-CONTENT-NOT-IN-RECEIPT</p>"
                    : destination=="/agent-goto-stale" ?
                    "<!doctype html><title>Agent goto stale document</title><p>Owned stale document</p>"
                    : destination=="/agent-choice" ? """
                    <!doctype html><meta charset=utf-8><title>Agent choice ready</title>
                    <p>AGENT-CHOICE-READY</p>
                    <label for="format">Display format</label>
                    <select id="format"><option value="opaque-A">Compact</option><option value="opaque-B">Detailed</option>
                    <option hidden value="unseen">HIDDEN-OPTION-MARKER</option><option disabled>DISABLED-OPTION-MARKER</option></select>
                    <label><input type="checkbox" id="grid" value="opaque-C"> Show grid</label>
                    <select aria-label="Secret selector"><option>PRIVATE-SELECT-MARKER</option></select>
                    <select aria-label="Multiple choices" multiple><option>Multi option</option></select>
                    <label><input type="checkbox" name="token"> Sensitive toggle</label>
                    <script>
                    const f=document.getElementById('format'),g=document.getElementById('grid');
                    f.onchange=()=>document.title='Agent selected '+f.value;
                    g.onchange=()=>document.title='Agent checked '+g.checked;
                    </script>
                    """ : destination=="/agent-scroll" ? """
                    <!doctype html><meta charset=utf-8><title>Agent scroll ready</title>
                    <style>html{scroll-behavior:auto}body{margin:0;height:2000px;font:16px sans-serif}
                    #top{position:absolute;left:20px;top:12px}#action{position:absolute;left:20px;top:48px}
                    #lower{position:absolute;left:20px;top:600px}</style>
                    <p id=top>AGENT-SCROLL-TOP</p><button type=button id=action>Top action</button>
                    <p id=lower>AGENT-SCROLL-BELOW</p>
                    <script>window.addEventListener('scroll',()=>document.title='Agent scroll '+Math.round(scrollY));</script>
                    """ : "<!doctype html><title>Fullscreen fixture next tab</title><p>Second local tab</p>";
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
