using System.Runtime.InteropServices;
using System.Windows.Threading;
using Lino.Core.Privacy;
using Microsoft.Web.WebView2.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lino.Scriptlet.WindowsSmoke")]

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    private sealed class ScriptletRegistration
    {
        public string? PolicyKey, Id;
        public bool Pending, Unsafe;
        public Task? Task;
    }
    private readonly Dictionary<Page,ScriptletRegistration> scriptletRegistrations=[];

    // Only the JSON-encoded, validated literal rule data varies. This fixed
    // code runs in the page's main world before page scripts, and never
    // requests URLs, evals source, modifies storage or touches host bridges.
    internal static string ScriptletDocumentStart(string data) => """
        ((plan) => {
            if (window !== top || !['http:','https:'].includes(location.protocol) ||
                (plan.owa && location.href.toLowerCase().includes('/owa/service.svc'))) return;
            const exempt = new Set(plan.exempt.map(host => host.toLowerCase()));
            const actions = new Map();
            const domActions = new Map();
            let host = location.hostname.toLowerCase().replace(/\.$/, '');
            while (host.includes('.')) {
                if (exempt.has(host)) return;
                if (Object.hasOwn(plan.hosts,host)) {
                    for (const [op,key,value] of plan.hosts[host]) {
                        if (op==='L' || op==='A') {
                            domActions.set(JSON.stringify([op,key,value]),[op,key,value]);
                            continue;
                        }
                        if (!actions.has(key)) actions.set(key,[op,value]);
                        else {
                            const previous = actions.get(key);
                            if (previous && (previous[0] !== op || previous[1] !== value))
                                actions.set(key,null); // ambiguous overlap: do not modify this key
                        }
                    }
                }
                host = host.slice(host.indexOf('.')+1);
            }
            for (const [key,entry] of actions) {
                // Always fail open if a browser API or earlier code already
                // owns this name, even if it is configurable.
                if (!entry || key in window) continue;
                const [op,value]=entry;
                try {
                    if (op === 'C') {
                        let current=value==='true', locked=true;
                        Object.defineProperty(window,key,{configurable:true,enumerable:true,
                            get:()=>current,set:next=>{
                                if(locked && next!=null && typeof next!=='boolean')locked=false;
                                if(!locked)current=next;
                            }});
                    } else if (op === 'R') {
                        Object.defineProperty(window,key,{configurable:true,enumerable:true,
                            get:()=>{throw new ReferenceError('Lino blocked advertising property');},set:()=>{}});
                    } else if (op === 'W') {
                        Object.defineProperty(window,key,{configurable:true,enumerable:true,
                            get:()=>undefined,set:()=>{throw new ReferenceError('Lino blocked advertising property');}});
                    }
                } catch (_) { /* Optional subset does not break other page setup. */ }
            }
            // Only matched, audited DOM pairs create an observer. The selectors
            // are complete allowlisted literals, narrowed with the removal token.
            // Incremental subtree/attribute work and a fixed lifetime work budget
            // prevent tree-wide polling or mutation storms from consuming resources.
            if(domActions.size===0 || domActions.size>16)return;
            const dom=[...domActions.values()].map(([op,key,selector])=>({op,key,
                selector:selector+(op==='L'?'.'+key:'['+key+']')}));
            const apply=Reflect.apply;
            const matches=Element.prototype.matches, queryElement=Element.prototype.querySelectorAll;
            const queryDocument=Document.prototype.querySelectorAll, removeAttr=Element.prototype.removeAttribute;
            const classList=Object.getOwnPropertyDescriptor(Element.prototype,'classList').get;
            const removeClass=DOMTokenList.prototype.remove;
            let budget=2048, stopped=false, observer;
            const stop=()=>{stopped=true;observer?.disconnect();};
            const inScope=()=>!(plan.owa && location.href.toLowerCase().includes('/owa/service.svc'));
            const charge=()=>{if(!inScope()||--budget<0){stop();return false;}return !stopped;};
            const strip=(node,action)=>{
                if(!charge())return;
                if(action.op==='L')apply(removeClass,apply(classList,node,[]),[action.key]);
                else apply(removeAttr,node,[action.key]);
            };
            const inspect=(node,descendants)=>{
                if(stopped || !charge())return;
                const doc=node===document;
                if(!doc&&node.nodeType!==1)return;
                for(const action of dom){
                    if(!charge())return;
                    if(!doc&&apply(matches,node,[action.selector]))strip(node,action);
                    if(!descendants||stopped)continue;
                    const nodes=apply(doc?queryDocument:queryElement,node,[action.selector]);
                    for(const candidate of nodes){if(stopped)return;strip(candidate,action);}
                }
            };
            try{
                observer=new MutationObserver(records=>{
                    if(stopped)return;
                    try{
                        for(const record of records){
                            if(!charge())return;
                            if(record.type==='attributes')inspect(record.target,false);
                            else for(const added of record.addedNodes){if(stopped)return;inspect(added,true);}
                        }
                    }catch(_){stop();}
                });
                observer.observe(document,{subtree:true,childList:true,attributes:true,
                    attributeFilter:[...new Set(['class','id',...dom.filter(a=>a.op==='A').map(a=>a.key)])]});
                // Include nodes already present before the observer starts.
                const initial=()=>{try{inspect(document,true);}catch(_){stop();}};
                if(document.readyState==='loading')window.addEventListener('DOMContentLoaded',initial,{once:true});
                else initial();
                window.addEventListener('pagehide',stop,{once:true});
            }catch(_){stop();}
        })(
        """+ data + ")";

    private static bool ScriptletInteropFailure(Exception e) =>
        e is COMException or InvalidOperationException or ArgumentException or NotImplementedException or NotSupportedException;

    private Task EnsureScriptletRegistrationAsync(Page p,CoreWebView2 core)
    {
        if(p.Closed||disposed||p.NativeInvalid)return Task.CompletedTask;
        if(!scriptletRegistrations.TryGetValue(p,out var state))
            scriptletRegistrations.Add(p,state=new ScriptletRegistration());
        if(state.Task is { IsCompleted:false })return state.Task;
        if(state.Unsafe || state.PolicyKey==Privacy(p.SpaceId).ScriptletPolicyKey)return Task.CompletedTask;
        state.Pending=true;
        state.Task=UpdateScriptletRegistrationAsync(p,core,state);
        return state.Task;
    }

    private async Task UpdateScriptletRegistrationAsync(Page p,CoreWebView2 core,ScriptletRegistration state)
    {
        try
        {
            while(!p.Closed&&!disposed&&!p.NativeInvalid)
            {
                var policy=Privacy(p.SpaceId);
                if(state.PolicyKey==policy.ScriptletPolicyKey)return;
                if(state.Id is {} old)
                {
                    if(!TryRemove(old))return;
                    state.Id=null;
                }
                state.PolicyKey=policy.ScriptletPolicyKey;
                if(policy.ScriptletData() is not {} data)continue;
                try
                {
                    var registration=core.AddScriptToExecuteOnDocumentCreatedAsync(ScriptletDocumentStart(data));
                    TrackNativeWork(p.SpaceId,registration);
                    string id=await registration;
                    if(p.Closed||disposed)return;
                    if(string.IsNullOrEmpty(id))
                    {
                        RequireFreshController();
                        return;
                    }
                    state.Id=id;
                }
                catch(Exception ex) when(ScriptletInteropFailure(ex))
                {
                    // No registered ID: unsupported/failing optional API. Network
                    // and cosmetic filters still work and future documents load.
                }
                // A settings change during the async registration is handled by
                // removing that exact returned ID and registering the latest key.
            }
        }
        finally{state.Pending=false;}

        bool TryRemove(string id)
        {
            try{core.RemoveScriptToExecuteOnDocumentCreated(id);return true;}
            catch(Exception e) when(ScriptletInteropFailure(e))
            {
                RequireFreshController();
                return false;
            }
        }
        void RequireFreshController()
        {
            if(p.Closed||disposed)return;
            // Never navigate with unknown obsolete policy. Rare native teardown
            // errors can be recovered with the existing fresh-controller retry.
            state.Unsafe=true;p.NativeInvalid=true;p.Loading=false;
            p.Error="Scriptlet policy could not be retired. Reload to reopen this tab.";
            Emit(p);
        }
    }

    internal void RefreshScriptletPolicies()
    {
        VerifyAccess();
        foreach(var p in pages.Values.ToArray())RefreshAwakeScriptlets(p);
    }

    private void RefreshAwakeScriptlets(Page p)
    {
        if(p.Core is not {} core || p.Closed || disposed || IsSpaceRendererBlocked?.Invoke(p.SpaceId)==true)return;
        // Config changes must not wake an unrelated sleeping tab merely to
        // replace its future-document script. Admission below checks its key.
        try{if(core.IsSuspended || PerformancePaused(p))return;}
        catch(Exception ex) when(ScriptletInteropFailure(ex)){return;}
        _=EnsureScriptletRegistrationAsync(p,core);
    }

    private bool ScriptletAdmissionCurrent(Page p)
    {
        if(!scriptletRegistrations.TryGetValue(p,out var state))return false;
        if(!state.Unsafe&&!state.Pending&&state.PolicyKey==Privacy(p.SpaceId).ScriptletPolicyKey)return true;
        // No stale scriptlet can execute in the next document. Click/refresh
        // again after the short registration completes; no automatic replay.
        if(!state.Unsafe&&!state.Pending)
            _=Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>RefreshAwakeScriptlets(p)));
        return false;
    }
}
