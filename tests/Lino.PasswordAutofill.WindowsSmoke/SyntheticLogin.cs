using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lino.PasswordAutofill.WindowsSmoke;

// Owns one synthetic loopback origin. The only evidence retained is a
// boolean, never a request body or any credential from a real account.
internal sealed class SyntheticLogin : IAsyncDisposable
{
    private readonly TcpListener listener=new(IPAddress.Loopback,0) {ExclusiveAddressUse=true};
    private readonly CancellationTokenSource stop=new();
    private readonly Task server;
    internal string User {get;}="fixture-"+Guid.NewGuid().ToString("N")+"@example.invalid";
    internal string Password {get;}="Synthetic-"+Guid.NewGuid().ToString("N")+"-Z7!";
    internal string Origin {get;}
    internal TaskCompletionSource<bool> Seed {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> Autofill {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> DelayedAutofill {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> IsolatedSubmit {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal SyntheticLogin()
    {
        listener.Start();
        Origin=$"http://{listener.LocalEndpoint}";
        server=ServeAsync();
    }

    private async Task ServeAsync()
    {
        try
        {
            while(!stop.IsCancellationRequested)
            {
                using var peer=await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                using var budget=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                budget.CancelAfter(TimeSpan.FromSeconds(2));
                try {await RespondAsync(peer.GetStream(),budget.Token).ConfigureAwait(false);}
                catch(IOException) { }
                catch(OperationCanceledException) when(!stop.IsCancellationRequested) { }
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        catch(SocketException) when(stop.IsCancellationRequested) { }
    }

    private async Task RespondAsync(Stream stream,CancellationToken token)
    {
        using var reader=new StreamReader(stream,Encoding.ASCII,detectEncodingFromByteOrderMarks:false,leaveOpen:true);
        var line=await reader.ReadLineAsync(token).ConfigureAwait(false);
        var parts=line?.Split(' ',3);
        if(parts is not [var method,var path,_]) return;
        int length=0;
        bool ended=false;
        for(int i=0;i<60;i++)
        {
            var header=await reader.ReadLineAsync(token).ConfigureAwait(false);
            if(header==string.Empty){ended=true;break;}
            if(header is null || header.Length>2048) return;
            if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase) &&
                (!int.TryParse(header[15..],out length) || length is <0 or >1024)) return;
        }
        if(!ended) return;
        string html="", response="404 Not Found", extra="";
        if(method=="GET" && path is "/seed" or "/fill" or "/delayed" or "/isolated")
        {
            string action=path switch {
                "/seed"=>"/submit-seed","/delayed"=>"/submit-delayed","/isolated"=>"/submit-isolated",_=>"/submit-fill"
            };
            response="200 OK";
            const string heading="<!doctype html><meta charset=\"utf-8\"><title>Synthetic password fixture</title>";
            string form=$"""
                <form method="post" action="{action}">
                <label for="user">Synthetic email</label><input id="user" name="username" type="text" autocomplete="username" required>
                <label for="pass">Synthetic password</label><input id="pass" name="password" type="password" autocomplete="current-password" required>
                <button type="submit">Synthetic sign in</button></form>
                """;
            html=heading+(path=="/delayed"?"""
                <button id="mount" type="button">Mount delayed synthetic login</button><div id="target"></div>
                <script>
                  const mount=document.getElementById('mount');
                  mount.addEventListener('click',()=>{
                    mount.remove();
                    setTimeout(()=>document.getElementById('target').append(
                      document.getElementById('delayed-form').content.cloneNode(true)),350);
                  },{once:true});
                </script>
                """+"<template id=\"delayed-form\">"+form+"</template>":form);
        }
        else if(method=="GET" && path=="/complete")
        {
            response="200 OK";html="<title>Synthetic sign-in complete</title><p>Signed in.</p>";
        }
        else if(method=="POST" && length>0 && path is "/submit-seed" or "/submit-fill" or "/submit-delayed" or "/submit-isolated")
        {
            var body=new char[length];
            bool matched=false;
            try
            {
                if(await reader.ReadBlockAsync(body.AsMemory(),token).ConfigureAwait(false)==length)
                    matched=Matches(new string(body));
            }
            finally {Array.Clear(body);}
            response=matched?"303 See Other":"401 Unauthorized";
            if(matched) extra="Location: /complete\r\n";
            // Record protocol correctness, not what values were submitted.
            (path switch {
                "/submit-seed"=>Seed,"/submit-delayed"=>DelayedAutofill,"/submit-isolated"=>IsolatedSubmit,_=>Autofill
            }).TrySetResult(matched);
        }
        var payload=Encoding.UTF8.GetBytes(html);
        var headers=Encoding.ASCII.GetBytes($"HTTP/1.1 {response}\r\n{extra}Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers,token).ConfigureAwait(false);
        await stream.WriteAsync(payload,token).ConfigureAwait(false);
    }

    private bool Matches(string encoded)
    {
        string? user=null,password=null;
        foreach(var field in encoded.Split('&'))
        {
            int separator=field.IndexOf('=');
            if(separator<0) continue;
            string name=field[..separator];
            string value=Uri.UnescapeDataString(field[(separator+1)..].Replace('+',' '));
            if(name=="username") {if(user is not null) return false;user=value;}
            else if(name=="password") {if(password is not null) return false;password=value;}
        }
        return user==User && password==Password;
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        listener.Stop();
        try {await server.ConfigureAwait(false);}
        finally {stop.Dispose();}
    }
}
