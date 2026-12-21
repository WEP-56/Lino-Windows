using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

// This is an isolated browser interoperability test, NOT Windows Hello or a
// real authenticator/credential provider. No CDP getCredential(s) or private
// key export is used. Never runs in the product or on a non-hosted profile.
internal static class Program
{
    const string Host="lino-webauthn-fixture.invalid";
    const string Address="https://"+Host+"/proof.html";
    [STAThread]
    static int Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           !Environment.UserInteractive)return 78;
        try
        {
            FixtureIsolation.RequireCleanOverrides();
            var root=Directory.CreateTempSubdirectory("Lino-WebAuthn-fixture-");
            try
            {
                string site=Directory.CreateDirectory(Path.Combine(root.FullName,"site")).FullName;
                File.WriteAllText(Path.Combine(site,"proof.html"),"<!doctype html><meta charset=utf-8><title>owned WebAuthn fixture</title>");
                using var surface=new TabSurface {ProfileRoot=Path.Combine(root.FullName,"profile")};
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var window=new Window{Content=surface,Title="Owned synthetic WebAuthn proof",Width=720,Height=480};
                window.Loaded+=async (_,_)=>{
                    int result=1;
                    try{result=await Check(surface,site);}
                    catch(Exception e){Console.Error.WriteLine("Synthetic WebAuthn proof failed: "+e.GetType().Name);}
                    finally{surface.Dispose();window.Close();app.Shutdown(result);}
                };
                return app.Run(window);
            }
            finally
            {
                try{root.Delete(recursive:true);}
                catch(IOException){Console.WriteLine("Temporary WebView2 fixture profile is retiring.");}
                catch(UnauthorizedAccessException){Console.WriteLine("Temporary WebView2 fixture profile is retiring.");}
            }
        }
        catch(Exception e){Console.Error.WriteLine("Fixture refused: "+e.GetType().Name);return 1;}
    }

    static async Task<int> Check(TabSurface surface,string site)
    {
        TabPageState? observed=null;
        surface.PageChanged+=page=>{if(page.TabId=="webauthn")observed=page;};
        if(!await surface.ShowAsync("owned-webauthn-fixture","webauthn",null).WaitAsync(TimeSpan.FromSeconds(25)))
            throw new InvalidOperationException("No renderer.");
        var core=((Grid)surface.Content).Children.OfType<WebView2>().Single(view=>view.IsVisible).CoreWebView2
            ??throw new InvalidOperationException("Missing native controller.");
        core.SetVirtualHostNameToFolderMapping(Host,site,CoreWebView2HostResourceAccessKind.Deny);
        surface.Navigate(Address);
        for(int i=0;i<150;i++)
        {
            if(observed is {IsLoading:false,Error:null,Url:Address,Title:"owned WebAuthn fixture"})break;
            await Task.Delay(100);
        }
        if(observed is not {IsLoading:false,Error:null,Url:Address,Title:"owned WebAuthn fixture"})throw new TimeoutException();
        var available=await Evaluate(core,"typeof PublicKeyCredential==='function'&&isSecureContext&&location.origin==='https://"+Host+"'");
        if(available.ValueKind!=JsonValueKind.True)
        {
            Console.WriteLine("UNSUPPORTED: secure-context PublicKeyCredential API not exposed.");
            return 78;
        }
        Console.WriteLine("PASS actual production WebView2 secure-context PublicKeyCredential API.");
        // A capability boolean is harmless. It is not proof of user verification,
        // real resident credentials, Windows Hello or hardware-key support.
        var platform=await Evaluate(core,"PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable().catch(()=>null)");
        Console.WriteLine("Platform authenticator availability on this disposable runner: "+platform.ValueKind);
        string? authenticator=null;
        bool enabled=false;
        try
        {
            try
            {
                await Call(core,"WebAuthn.enable",new{enableUI=false});
                enabled=true;
                var added=await Call(core,"WebAuthn.addVirtualAuthenticator",new{options=new {
                    protocol="ctap2",ctap2Version="ctap2_0",transport="internal",hasResidentKey=true,
                    hasUserVerification=true,isUserVerified=true,automaticPresenceSimulation=true}});
                authenticator=added.GetProperty("authenticatorId").GetString();
                if(string.IsNullOrEmpty(authenticator))throw new InvalidOperationException();
            }
            catch(Exception e) when(e is System.Runtime.InteropServices.COMException or InvalidOperationException or JsonException or KeyNotFoundException or NotSupportedException)
            {
                Console.WriteLine("UNSUPPORTED: runtime did not admit the CDP virtual authenticator; no create/get call was made.");
                return 78;
            }
            // The virtual device is definitely installed before any credentials
            // are created. The page returns booleans only; no IDs/key material.
            var proof=await Evaluate(core,Proof);
            if(proof.ValueKind!=JsonValueKind.True)
                throw new InvalidOperationException("Virtual resident credential assertion proof did not complete.");
            Console.WriteLine("PASS virtual CTAP2 resident credential registration and assertion; fresh challenge, RP hash, UV/UP flags and ES256 signature independently verified.");
            Console.WriteLine("This is a virtual WebAuthn interoperability proof only, not native Windows Hello, a physical token, or an independent per-Space passkey provider.");
            return 0;
        }
        finally
        {
            if(authenticator!=null)await Call(core,"WebAuthn.removeVirtualAuthenticator",new{authenticatorId=authenticator});
            if(enabled)await Call(core,"WebAuthn.disable",new{});
        }
    }

    static async Task<JsonElement> Call(CoreWebView2 core,string method,object args)
    {
        string response=await core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(args)).WaitAsync(TimeSpan.FromSeconds(15));
        using var doc=JsonDocument.Parse(response);
        if(doc.RootElement.TryGetProperty("error",out _))throw new InvalidOperationException("CDP command not admitted.");
        return doc.RootElement.Clone();
    }

    static async Task<JsonElement> Evaluate(CoreWebView2 core,string expression)
    {
        var result=await Call(core,"Runtime.evaluate",new{expression,awaitPromise=true,returnByValue=true,silent=true,userGesture=false});
        if(result.TryGetProperty("exceptionDetails",out _))throw new InvalidOperationException("Synthetic page execution rejected.");
        return result.GetProperty("result").GetProperty("value");
    }

    const string Proof="""
        (async()=>{
            if(location.origin!=='https://lino-webauthn-fixture.invalid')return false;
            const rp=location.hostname, challenge=()=>crypto.getRandomValues(new Uint8Array(32));
            const enc=new TextEncoder(), eq=(a,b)=>a.length===b.length&&a.every((v,i)=>v===b[i]);
            const b64url=a=>btoa(String.fromCharCode(...a)).replaceAll('+','-').replaceAll('/','_').replaceAll('=','');
            const createChallenge=challenge(), getChallenge=challenge(), userId=challenge();
            const cred=await navigator.credentials.create({publicKey:{
                challenge:createChallenge,rp:{id:rp,name:'Owned fixture'},user:{id:userId,name:'synthetic',displayName:'Synthetic'},
                pubKeyCredParams:[{type:'public-key',alg:-7}],timeout:5000,attestation:'none',
                authenticatorSelection:{residentKey:'required',requireResidentKey:true,userVerification:'required',authenticatorAttachment:'platform'}
            }});
            if(!cred||cred.type!=='public-key'||cred.response.getPublicKeyAlgorithm()!==-7)return false;
            const creation=JSON.parse(new TextDecoder().decode(cred.response.clientDataJSON));
            if(creation.type!=='webauthn.create'||creation.origin!==location.origin||creation.challenge!==b64url(createChallenge))return false;
            const key=await crypto.subtle.importKey('spki',cred.response.getPublicKey(),{name:'ECDSA',namedCurve:'P-256'},false,['verify']);
            // No allowCredentials: tests a resident/discoverable credential.
            const assertion=await navigator.credentials.get({publicKey:{challenge:getChallenge,rpId:rp,userVerification:'required',timeout:5000}});
            if(!assertion||assertion.type!=='public-key'||!eq(new Uint8Array(cred.rawId),new Uint8Array(assertion.rawId))||
                !eq(new Uint8Array(assertion.response.userHandle),userId))return false;
            const data=JSON.parse(new TextDecoder().decode(assertion.response.clientDataJSON));
            if(data.type!=='webauthn.get'||data.origin!==location.origin||data.challenge!==b64url(getChallenge))return false;
            const auth=new Uint8Array(assertion.response.authenticatorData);
            if(auth.length<37||(auth[32]&5)!==5||!eq(auth.slice(0,32),new Uint8Array(await crypto.subtle.digest('SHA-256',enc.encode(rp)))))return false;
            const hash=new Uint8Array(await crypto.subtle.digest('SHA-256',assertion.response.clientDataJSON));
            const signed=new Uint8Array(auth.length+hash.length);signed.set(auth);signed.set(hash,auth.length);
            // WebAuthn ES256 signature is DER; WebCrypto ECDSA verifies the
            // raw 64-byte R||S form. Parse only this synthetic public signature.
            const der=new Uint8Array(assertion.response.signature);
            if(der[0]!==48||der[1]!==der.length-2)return false;
            let i=2;const raw=new Uint8Array(64);
            for(let part=0;part<2;part++){
                if(der[i++]!==2)return false;let n=der[i++];
                if(n<1||n>33||i+n>der.length)return false;
                if(n===33){if(der[i++]!==0)return false;n--;}
                raw.set(der.slice(i,i+n),part*32+32-n);i+=n;
            }
            return i===der.length&&await crypto.subtle.verify({name:'ECDSA',hash:'SHA-256'},key,raw,signed);
        })().catch(()=>false)
        """;
}
