using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    // Independent of the Agent bridge. This path is reachable only from a
    // user's native password vault dialog. No arbitrary script or selectors.
    internal async Task<bool> FillLocalVaultAsync(string space,string tab,string origin,string username,
        Func<bool> admitted,Func<bool> confirm,Func<string> unlock)
    {
        VerifyAccess();
        if(!admitted() || disposed || managedOnly ||
            selected is not {PrivateMode:false,Loading:false,Error:null,Core:{ } core} page ||
            page.SpaceId!=space || page.TabId!=tab || !MatchesVaultOrigin(page.Url,origin))return false;

        string url=page.Url, group="LinoVaultFill_"+Guid.NewGuid().ToString("N");
        ulong navigation=page.Navigation;
        bool Current()=>admitted() && !disposed && !page.Closed && !page.NativeInvalid && !page.Loading &&
            page.Error==null && ReferenceEquals(selected,page) && page.Navigation==navigation &&
            page.Url==url && core.Source==url && page.View.IsVisible &&
            !core.Profile.IsInPrivateModeEnabled && IsSpaceRendererBlocked?.Invoke(space)!=true;
        try
        {
            if(!Current())return false;
            var tree=await VaultCdp(core,"Page.getFrameTree",new {});
            string? frame=tree.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            if(string.IsNullOrEmpty(frame)||!Current())return false;
            var world=await VaultCdp(core,"Page.createIsolatedWorld",new {
                frameId=frame,worldName=group,grantUniveralAccess=false});
            if(!world.TryGetProperty("executionContextId",out var id)||!id.TryGetInt32(out int context)||context<=0||!Current())return false;
            long expires=DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeMilliseconds();
            string expression="(()=>{const expected="+JsonSerializer.Serialize(url)+", deadline="+expires.ToString(System.Globalization.CultureInfo.InvariantCulture)+";"+
                VaultFormGuard+"""
                const form=eligible();
                return form && { ...form, deadline };
                })()
                """;
            var lookup=await VaultCdp(core,"Runtime.evaluate",new {
                expression,contextId=context,objectGroup=group,returnByValue=false,silent=true,userGesture=false,timeout=2000});
            if(lookup.TryGetProperty("exceptionDetails",out _) ||
                !lookup.TryGetProperty("result",out var target) ||
                !target.TryGetProperty("objectId",out var obj) || obj.GetString() is not {Length:>0 and <=512} objectId ||
                !Current() || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=expires)return false;
            if(!confirm() || !Current() || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=expires)return false;

            string verify="function(){const expected="+JsonSerializer.Serialize(url)+", deadline=this.deadline;"+
                VaultFormGuard+"""
                const form=eligible();
                return !!form && form.form===this.form && form.user===this.user && form.pass===this.pass && form.action===this.action;
                }
                """;
            var verified=await VaultCdp(core,"Runtime.callFunctionOn",new {
                objectId,functionDeclaration=verify,returnByValue=true,silent=true,userGesture=false});
            if(verified.TryGetProperty("exceptionDetails",out _) ||
                !verified.TryGetProperty("result",out var verifiedResult) ||
                !verifiedResult.TryGetProperty("value",out var same) || same.ValueKind!=JsonValueKind.True ||
                !Current() || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=expires)return false;

            // Only after the explicit native approval, an exact-version vault
            // read opens the selected secret. It is an argument to a fixed
            // isolated-world call, never logged, read back, or copied.
            string password=unlock();
            if(!Current() || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=expires)return false;
            long actionExpiry=Math.Min(expires,DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeMilliseconds());
            string fn="function(username,password){const expected="+JsonSerializer.Serialize(url)+", deadline=Math.min(this.deadline,"+
                actionExpiry.ToString(System.Globalization.CultureInfo.InvariantCulture)+");"+
                VaultFormGuard+"""
                const form=eligible();
                if(!form || form.form!==this.form || form.user!==this.user || form.pass!==this.pass ||
                    form.action!==this.action || Date.now()>=deadline)return false;
                const setter=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;
                setter.call(form.user,username);
                setter.call(form.pass,password);
                // Notify the webpage of edited inputs, but never submit or click.
                form.user.dispatchEvent(new Event('input',{bubbles:true}));
                form.pass.dispatchEvent(new Event('input',{bubbles:true}));
                return true;
                }
                """;
            var result=await VaultCdp(core,"Runtime.callFunctionOn",new {
                objectId,functionDeclaration=fn,arguments=new[]{new {value=username},new {value=password}},
                returnByValue=true,silent=true,userGesture=false});
            return !result.TryGetProperty("exceptionDetails",out _) &&
                result.TryGetProperty("result",out var reply) &&
                reply.TryGetProperty("value",out var value) && value.ValueKind==JsonValueKind.True;
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or JsonException or ArgumentException or
            TimeoutException or KeyNotFoundException or NotSupportedException)
        { return false; }
        finally
        {
            if(!page.Closed && !page.NativeInvalid)
            {
                try { await VaultCdp(core,"Runtime.releaseObjectGroup",new {objectGroup=group}); }
                catch(Exception e) when(e is COMException or InvalidOperationException or JsonException or TimeoutException or NotSupportedException) {}
            }
        }
    }

    static bool MatchesVaultOrigin(string address,string origin)=>
        Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo.Length==0 &&
        Uri.TryCreate(origin,UriKind.Absolute,out var target) && target.Scheme=="https" && target.UserInfo.Length==0 &&
        uri.IdnHost==target.IdnHost && uri.Port==target.Port;

    static async Task<JsonElement> VaultCdp(CoreWebView2 core,string method,object args)
    {
        string raw=await core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(args)).WaitAsync(TimeSpan.FromSeconds(3));
        if(raw.Length>65536)throw new InvalidOperationException("Oversized vault command reply.");
        using var doc=JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    const string VaultFormGuard="""
        const visible=e=>{
            if(!(e instanceof HTMLInputElement)||!e.isConnected||e.ownerDocument!==document||e.getRootNode()!==document||
                e.readOnly||e.matches(':disabled,[aria-disabled="true"]')||e.closest('[hidden],[inert],[aria-hidden="true"],[contenteditable]'))return false;
            for(let p=e;p;p=p.parentElement){
                const css=getComputedStyle(p);
                if(css.visibility!=='visible'||css.display==='none'||Number(css.opacity)<0.05)return false;
            }
            const r=e.getBoundingClientRect();
            if(r.width<8||r.height<8||r.left<0||r.top<0||r.right>innerWidth||r.bottom>innerHeight)return false;
            return document.elementFromPoint((r.left+r.right)/2,(r.top+r.bottom)/2)===e;
        };
        const eligible=()=>{
            if(window!==top||location.protocol!=='https:'||Date.now()>=deadline||location.href!==expected||
                document.readyState==='loading')return null;
            const passwords=Array.from(document.querySelectorAll('input[type=password]'));
            const users=Array.from(document.querySelectorAll('input[autocomplete="username" i]'));
            if(passwords.length!==1||users.length!==1)return null;
            const pass=passwords[0],user=users[0],form=pass.form;
            if(!form||user.form!==form||!form.contains(user)||!form.contains(pass)||
                !visible(user)||!visible(pass)||!['text','email'].includes(user.type)||
                pass.autocomplete.toLowerCase()!=='current-password'||form.method.toLowerCase()!=='post'||
                form.getRootNode()!==document||!form.isConnected)return null;
            const target=form.target||document.querySelector('base[target]')?.target;
            const action=new URL(form.action,location.href);
            if((target&&target.toLowerCase()!=='_self')||action.protocol!=='https:'||
                action.origin!==location.origin||action.username||action.password)return null;
            for(const control of form.elements)
                if(control.hasAttribute('formaction')||control.hasAttribute('formtarget')||
                    control.hasAttribute('formmethod')||control.hasAttribute('formenctype'))return null;
            return {form,user,pass,action:action.href};
        };
        """;
}
