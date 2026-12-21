using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Lino.Windows.Agent;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    internal sealed record AgentPageDocument(object Identity, string Space, string Tab, string Url, ulong Navigation);
    internal sealed record AgentPageChoice(Guid Id,int Index,string Label);
    internal sealed record AgentPageControl(Guid Id, int Index, string Kind, string Label, bool Click, bool Fill,
        IReadOnlyList<AgentPageChoice>? Choices=null,bool? Checked=null);
    internal sealed record AgentPageSnapshot(AgentPageDocument Document, int Context, string Key,
        string Text, IReadOnlyList<AgentPageControl> Controls);

    internal AgentPageDocument? CaptureAgentDocument(string space,string tab,string url)
    {
        VerifyAccess();
        try
        {
            if (disposed || managedOnly || selected is not { PrivateMode:false, Loading:false, Error:null, Core:{ } core } page ||
            page.SpaceId!=space || page.TabId!=tab || page.Url!=url || core.Source!=url ||
            core.Profile.IsInPrivateModeEnabled || IsSpaceRendererBlocked?.Invoke(space)==true ||
            !page.View.IsVisible || !Uri.TryCreate(url,UriKind.Absolute,out var uri) ||
            uri.UserInfo.Length!=0 || !(uri.Scheme=="https" || uri.Scheme=="http" && uri.IsLoopback))
            return null;
            return new(page,space,tab,url,page.Navigation);
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or NotImplementedException)
        { return null; }
    }

    internal bool IsAgentDocumentCurrent(AgentPageDocument document) =>
        CaptureAgentDocument(document.Space,document.Tab,document.Url) is { } current &&
        ReferenceEquals(current.Identity,document.Identity) && current.Navigation==document.Navigation;

    // CDP uses an isolated execution world, not the site's mutable JS globals. No
    // caller-supplied selector or JavaScript is evaluated. No persistent script is installed.
    internal async Task<AgentPageSnapshot?> InspectAgentPageAsync(AgentPageDocument document, Func<bool> admitted)
    {
        if (!admitted() || !IsAgentDocumentCurrent(document) || selected?.Core is not { } core) return null;
        try
        {
            int? context=await CreateAgentWorldAsync(core,document,admitted);
            if(context is not >0 || !admitted() || !IsAgentDocumentCurrent(document))return null;
            string key="linoAgent_"+Guid.NewGuid().ToString("N");
            var result=await EvaluateAgentPageAsync(core,context.Value,BuildInspectionScript(document.Url,key,DateTimeOffset.UtcNow.AddSeconds(3).ToUnixTimeMilliseconds()));
            if (!admitted() || !IsAgentDocumentCurrent(document) ||
                result is not JsonObject obj || obj["controls"] is not JsonArray records || records.Count>32 ||
                obj["text"] is not JsonValue tv || !tv.TryGetValue<string>(out var text) || text.Length>3000) return null;
            var controls=new List<AgentPageControl>();
            foreach(var item in records)
            {
                if (item is not JsonObject entry || (int?)entry["i"] is not int idx || idx!=controls.Count ||
                    (string?)entry["kind"] is not string kind || kind is not ("button" or "link" or "text" or "select" or "checkbox") ||
                    (string?)entry["label"] is not string label || label.Length is 0 or >96 ||
                    (bool?)entry["click"] is not bool click || (bool?)entry["fill"] is not bool fill ||
                    click!=(kind is "button" or "link") || fill!=(kind=="text")) return null;
                string safe=AgentContract.PageLabel(label,96);
                if (safe.Length==0) return null;
                List<AgentPageChoice>? choices=null;
                bool? checkedState=null;
                if(kind=="select")
                {
                    if(entry["choices"] is not JsonArray options || options.Count is 0 or >12)return null;
                    choices=[];
                    foreach(var option in options)
                    {
                        if(option is not JsonValue ov || !ov.TryGetValue<string>(out var rawLabel) ||
                            rawLabel.Length is 0 or >96)return null;
                        string optionLabel=AgentContract.PageLabel(rawLabel,96);
                        if(optionLabel.Length==0 || optionLabel!=rawLabel || choices.Any(c=>c.Label==optionLabel))return null;
                        choices.Add(new(Guid.NewGuid(),choices.Count,optionLabel));
                    }
                }
                if(kind=="checkbox")
                {
                    if(entry["checked"] is not JsonValue cv || !cv.TryGetValue<bool>(out bool state))return null;
                    checkedState=state;
                }
                controls.Add(new(Guid.NewGuid(),idx,kind,safe,click,fill,choices,checkedState));
            }
            return new(document,context.Value,key,AgentContract.PageLabel(text,3000,true),controls);
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or JsonException or NotImplementedException or ArgumentException or TimeoutException)
        { return null; }
    }

    internal async Task<bool> ActOnAgentPageAsync(AgentPageSnapshot snapshot,AgentPageControl control,string? value,AgentPageChoice? choice,bool? desired,long deadline,Func<bool> admitted)
    {
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=deadline || !admitted() || !IsAgentDocumentCurrent(snapshot.Document) || selected?.Core is not { } core ||
            !snapshot.Controls.Contains(control) ||
            (choice is not null ? control.Choices?.Contains(choice)!=true : desired is not null ? control.Checked is null :
                value is null ? !control.Click : !control.Fill)) return false;
        try
        {
            var reply=await EvaluateAgentPageAsync(core,snapshot.Context,BuildActionScript(snapshot.Document.Url,snapshot.Key,control.Index,value,choice?.Index,desired,deadline));
            // A click can navigate or change title. Return only completion of this specific
            // command; do not infer website/network success or return the new page contents.
            return reply is JsonValue result && result.TryGetValue<bool>(out var applied) && applied;
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or JsonException or NotImplementedException or ArgumentException or TimeoutException)
        { return false; }
    }

    internal async Task<int?> ScrollAgentPageAsync(AgentPageDocument document,string direction,long deadline,Func<bool> admitted)
    {
        if(direction is not ("up" or "down") || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=deadline ||
            !admitted() || !IsAgentDocumentCurrent(document) || selected?.Core is not { } core)return null;
        try
        {
            int? context=await CreateAgentWorldAsync(core,document,admitted);
            if(context is not >0 || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=deadline ||
                !admitted() || !IsAgentDocumentCurrent(document))return null;
            int delta=direction=="up"?-AgentContract.PageScrollPixels:AgentContract.PageScrollPixels;
            var reply=await EvaluateAgentPageAsync(core,context.Value,BuildScrollScript(document.Url,delta,deadline));
            if(!admitted() || !IsAgentDocumentCurrent(document) ||
                reply is not JsonValue result || !result.TryGetValue<int>(out var moved))return null;
            return moved;
        }
        catch(Exception e) when(e is COMException or InvalidOperationException or JsonException or NotImplementedException or ArgumentException or TimeoutException)
        {return null;}
    }

    private async Task<int?> CreateAgentWorldAsync(CoreWebView2 core,AgentPageDocument document,Func<bool> admitted)
    {
        var tree=JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree","{}").WaitAsync(TimeSpan.FromSeconds(4)));
        var frame=(string?)tree?["frameTree"]?["frame"]?["id"];
        if(!admitted() || !IsAgentDocumentCurrent(document) || string.IsNullOrEmpty(frame))return null;
        var world=JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
            JsonSerializer.Serialize(new {frameId=frame,worldName="LinoAgentPage",grantUniveralAccess=false})).WaitAsync(TimeSpan.FromSeconds(4)));
        return (int?)world?["executionContextId"];
    }

    private static string BuildScrollScript(string url,int delta,long deadline) =>
        "(()=>{const expected="+JsonSerializer.Serialize(url)+", delta="+delta.ToString(System.Globalization.CultureInfo.InvariantCulture)+
        ", deadline="+deadline.ToString(System.Globalization.CultureInfo.InvariantCulture)+";" + """
        if(Date.now()>=deadline||location.href!==expected||document.readyState==='loading')return null;
        // Scroll only the top-level viewport, by a fixed browser-selected step.
        // The agent supplies neither a selector nor executable content.
        const before=scrollY;
        window.scrollBy({top:delta,left:0,behavior:'instant'});
        const moved=Math.round(scrollY-before);
        return Number.isSafeInteger(moved)&&Math.abs(moved)<=2147483647?moved:null;
        })()
        """;

    private static async Task<JsonNode?> EvaluateAgentPageAsync(CoreWebView2 core,int context,string expression)
    {
        var raw=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new {expression,contextId=context,returnByValue=true,silent=true,timeout=2000,
                userGesture=false,allowUnsafeEvalBlockedByCSP=false})).WaitAsync(TimeSpan.FromSeconds(4));
        if(raw.Length>64*1024)return null;
        var tree=JsonNode.Parse(raw);
        return tree?["exceptionDetails"] is null ? tree?["result"]?["value"] : null;
    }

    private const string AgentDomHelpers="""
        const sensitive=/passw|secret|token|one.time|otp|pin.code|credit|card.number|cvv|cvc|ssn|social.security|credential|authenticat|recovery|private.key|api.key|cc-|current-password|new-password|bearer|verify.code|security.code|username|login|sign.in|account.number/i;
        const sensitiveNumber=value=>/\b(?:\d[ -]?){13,19}\b/.test(value)||/\b\d{3}-\d{2}-\d{4}\b/.test(value);
        const clean=(value,max)=>String(value??'').replace(/[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/g,' ').replace(/\s+/g,' ').trim().slice(0,max);
        const visible=e=>{
            if(!(e instanceof HTMLElement)||!e.isConnected||e.closest('[hidden],[inert],[aria-hidden="true"]'))return false;
            for(let p=e;p&&p instanceof HTMLElement;p=p.parentElement){
                const s=getComputedStyle(p);
                if(s.visibility!=='visible'||s.display==='none'||Number(s.opacity)<0.05)return false;
            }
            const r=e.getBoundingClientRect();
            return r.width>0&&r.height>0&&r.bottom>0&&r.right>0&&r.left<innerWidth&&r.top<innerHeight;
        };
        const hittable=e=>{
            if(!visible(e))return false;
            const r=e.getBoundingClientRect(),x=(Math.max(0,r.left)+Math.min(innerWidth,r.right))/2,y=(Math.max(0,r.top)+Math.min(innerHeight,r.bottom))/2;
            const hit=document.elementFromPoint(x,y);
            return !!hit&&(hit===e||e.contains(hit));
        };
        const label=e=>clean((e instanceof HTMLInputElement||e instanceof HTMLSelectElement?null:e.innerText)||e.getAttribute('aria-label')||
            (e.labels&&Array.from(e.labels).filter(visible).map(l=>l.innerText).join(' '))||
            (e instanceof HTMLInputElement?e.placeholder:e instanceof HTMLSelectElement?null:e.innerText),96);
        const secret=e=>sensitive.test([e.id,e.name,e.getAttribute('autocomplete'),e.getAttribute('aria-label'),
            e.getAttribute('placeholder'),label(e)].join(' ')) ||
            !!e.closest('[contenteditable="true"]') || !!(e.form&&e.form.querySelector('input[type=password]'));
        const describe=e=>{
            if(!hittable(e)||e.matches(':disabled,[aria-disabled="true"]')||secret(e))return null;
            let kind;
            if(e instanceof HTMLInputElement&&(e.type==='text'||e.type==='search')&&!e.readOnly&&
                (!e.autocomplete||e.autocomplete==='off'||e.autocomplete==='on'))kind='text';
            else if(e instanceof HTMLInputElement&&e.type==="checkbox"&&!e.indeterminate)kind="checkbox";
            else if(e instanceof HTMLSelectElement&&!e.multiple&&e.size<=1)kind="select";
            else if(e instanceof HTMLButtonElement&&(e.type==='button'||!e.form))kind='button';
            else if(e instanceof HTMLAnchorElement&&e.href&&(!e.target||e.target==='_self')&&!e.hasAttribute('download')){
                const dest=new URL(e.href);
                const baseTarget=document.querySelector('base[target]')?.target;
                if(dest.origin!==location.origin||dest.protocol!==location.protocol||dest.username||dest.password||
                    (!e.target&&baseTarget&&baseTarget!=='_self')||e.hasAttribute('ping'))return null;
                kind='link';
            }else return null;
            const text=label(e);
            if(!text||sensitive.test(text)||sensitiveNumber(text))return null;
            let options=[],checked=null;
            if(kind==='select'){
                if(e.options.length>12)return null;
                // Available choices of a visible ordinary control, not raw option values.
                // Ignore hidden/disabled/group-disabled entries and refuse ambiguous or sensitive labels.
                for(const o of e.options){
                    if(o.disabled||o.hidden||o.closest('[hidden],[inert],[aria-hidden="true"],optgroup:disabled')||
                        getComputedStyle(o).display==='none'||getComputedStyle(o).visibility!=='visible')continue;
                    const group=o.closest('optgroup');
                    if(Number(getComputedStyle(o).opacity)<0.05 || group&&
                        (getComputedStyle(group).display==='none'||getComputedStyle(group).visibility!=='visible'||
                         Number(getComputedStyle(group).opacity)<0.05))continue;
                    if(group&&sensitive.test(group.label))return null;
                    const t=clean(o.label,96);
                    if(!t||t!==o.label.trim()||sensitive.test(t)||sensitiveNumber(t)||o.value.length>256||
                        sensitive.test(o.value)||sensitiveNumber(o.value)||options.some(x=>x.label===t))return null;
                    options.push({e:o,label:t,index:o.index});
                }
                if(!options.length)return null;
            }
            if(kind==='checkbox'){
                if(e.value.length>256||sensitive.test(e.value)||sensitiveNumber(e.value))return null;
                checked=e.checked;
            }
            return {kind,label:text,click:kind==='button'||kind==='link',fill:kind==='text',options,checked,
                fingerprint:JSON.stringify([kind,text,e.id,e.name,e.type,e.getAttribute('autocomplete'),e instanceof HTMLAnchorElement?e.href:null,e.getAttribute('target'),document.querySelector('base[target]')?.target,checked,kind==="checkbox"?e.value:null,kind==="select"?e.selectedIndex:null,options.map(o=>[o.index,o.label,o.e.value])])};
        };
        """;

    private static string BuildInspectionScript(string url,string key,long deadline) =>
        "(()=>{const expected="+JsonSerializer.Serialize(url)+", key="+JsonSerializer.Serialize(key)+", deadline="+deadline.ToString(System.Globalization.CultureInfo.InvariantCulture)+";" +
        AgentDomHelpers + """
        if(Date.now()>=deadline||location.href!==expected||document.readyState==='loading'||!document.body)return null;
        // Clear the preceding snapshot; the host holds only one snapshot and never installs listeners.
        if(typeof globalThis.linoAgentSnapshotKey==='string')delete globalThis[globalThis.linoAgentSnapshotKey];
        globalThis.linoAgentSnapshotKey=key;
        const refs=[], controls=[];
        const candidates=document.querySelectorAll('button,a[href],input,select');
        for(let i=0;i<Math.min(candidates.length,512)&&controls.length<32;i++){
            const e=candidates[i], d=describe(e);
            if(!d)continue;
            refs.push({e,fingerprint:d.fingerprint,options:d.options.map(o=>o.e)});
            controls.push({i:controls.length,kind:d.kind,label:d.label,click:d.click,fill:d.fill,choices:d.options.map(o=>o.label),checked:d.checked});
        }
        globalThis[key]=refs;
        // Only ordinary visible text nodes, no input values, HTML, attributes, frames,
        // editable text, or storage. The person is told visible text can itself be private.
        const walker=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);
        let out='',node,count=0;
        while((node=walker.nextNode())&&count++<2000&&out.length<3000){
            const p=node.parentElement;
            if(!p||!visible(p)||p.closest('script,style,noscript,form,input,textarea,select,option,[contenteditable],pre,code,[aria-hidden="true"]'))continue;
            const raw=clean(node.nodeValue,300);
            if(!raw||sensitive.test(raw)||sensitiveNumber(raw))continue;
            const range=document.createRange();
            range.selectNodeContents(node);
            // Never return a whole text node just because one of its lines is
            // visible. Require every rendered rect to be within the viewport and
            // have a center hit on the node's own element or its descendant.
            const rects=Array.from(range.getClientRects()).filter(r=>r.width>0&&r.height>0);
            if(rects.length===0||rects.some(r=>r.left<0||r.top<0||r.right>innerWidth||r.bottom>innerHeight||
                !p.contains(document.elementFromPoint((r.left+r.right)/2,(r.top+r.bottom)/2))))continue;
            const r=range.getBoundingClientRect();
            if(r.width<=0||r.height<=0||r.bottom<=0||r.right<=0||r.left>=innerWidth||r.top>=innerHeight)continue;
            out+=(out?'\n':'')+raw;
        }
        return Date.now()<deadline?{text:out.slice(0,3000),controls}:null;
        })()
        """;

    private static string BuildActionScript(string url,string key,int index,string? value,int? choice,bool? desired,long deadline) =>
        "(()=>{const expected="+JsonSerializer.Serialize(url)+", key="+JsonSerializer.Serialize(key)+
        ", index="+index.ToString(System.Globalization.CultureInfo.InvariantCulture)+", value="+JsonSerializer.Serialize(value)+", choice="+JsonSerializer.Serialize(choice)+", desired="+JsonSerializer.Serialize(desired)+", deadline="+deadline.ToString(System.Globalization.CultureInfo.InvariantCulture)+";" +
        AgentDomHelpers + """
        if(Date.now()>=deadline||location.href!==expected||document.readyState==='loading')return false;
        const refs=globalThis[key];
        delete globalThis[key];
        if(!Array.isArray(refs)||!refs[index])return false;
        const target=refs[index],e=target.e,d=describe(e);
        if(!d||target.fingerprint!==d.fingerprint||Date.now()>=deadline)return false;
        if(d.kind==='select'&&Number.isInteger(choice)){
            const o=d.options[choice];
            if(!o||!Array.isArray(target.options)||target.options.length!==d.options.length||
                target.options.some((ref,i)=>ref!==d.options[i].e))return false;
            Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype,'selectedIndex').set.call(e,o.index);
            e.dispatchEvent(new Event('input',{bubbles:true,composed:true}));
            e.dispatchEvent(new Event('change',{bubbles:true}));
            return true;
        }
        if(d.kind==='checkbox'&&typeof desired==='boolean'){
            if(d.checked===desired)return true;
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'checked').set.call(e,desired);
            e.dispatchEvent(new Event('input',{bubbles:true,composed:true}));
            e.dispatchEvent(new Event('change',{bubbles:true}));
            return true;
        }
        if(value===null&&d.click){
            HTMLElement.prototype.click.call(e);
            return true;
        }
        if(typeof value==='string'&&d.fill){
            const setter=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;
            setter.call(e,value);
            e.dispatchEvent(new Event('input',{bubbles:true,composed:true}));
            return true;
        }
        return false;
        })()
        """;
}
