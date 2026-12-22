using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    private sealed class ExtensionContextGuard
    {
        internal readonly string Key="__linoNativeContext_"+Guid.NewGuid().ToString("N");
        internal readonly string Token=Guid.NewGuid().ToString("N");
        internal bool Armed;
    }
    private readonly ConditionalWeakTable<Page,ExtensionContextGuard> extensionContextGuards=new();

    // Inspired by Sol Browser ExtensionAction.ContextScript (MIT). Install
    // before page scripts, but suppress only a bounded, explicitly armed
    // trusted right button gesture. Never prevent the native default menu.
    private const string NativeContextGuardScript="""
        (() => {
          const key=__KEY__, token=__TOKEN__, stop=Event.prototype.stopImmediatePropagation;
          const now=performance.now.bind(performance);
          let deadline=0;
          for (const type of ['contextmenu','mousedown','mouseup','pointerdown','pointerup','auxclick'])
            addEventListener(type,event=>{ if (event.isTrusted && event.button===2 && now()<deadline) stop.call(event); },true);
          Object.defineProperty(globalThis,key,{value:(secret,armed)=>{
            if(secret!==token)return false;
            deadline=armed===true?now()+4500:0;
            return true;
          }});
        })();
        """;

    private async Task InstallExtensionContextGuardAsync(Page page,CoreWebView2 core)
    {
        if(page.PrivateMode||managedOnly)return;
        if(extensionContextGuards.TryGetValue(page,out _))return;
        var guard=new ExtensionContextGuard();
        var script=NativeContextGuardScript.Replace("__KEY__",JsonSerializer.Serialize(guard.Key),StringComparison.Ordinal)
            .Replace("__TOKEN__",JsonSerializer.Serialize(guard.Token),StringComparison.Ordinal);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(script).WaitAsync(TimeSpan.FromSeconds(3),page.Lifetime.Token);
        if(page.Closed)return;
        extensionContextGuards.Add(page,guard);
        core.ContextMenuRequested+=(_,args)=>
        {
            // Existing native entries, checkbox/radio state, submenus and
            // native command IDs remain unchanged. The synthetic operation
            // needs the marker until its exact command ID has been selected.
            if(guard.Armed)return;
            try { StripPrivateExtensionMarkers(args.MenuItems); }
            catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { args.Handled=true; } // Never expose an internal activation item.
        };
    }

    private static bool StripPrivateExtensionMarkers(IList<CoreWebView2ContextMenuItem> items)
    {
        bool changed=false;
        for(int i=items.Count-1;i>=0;i--)
        {
            var item=items[i];
            bool privateMarker=item.Name=="extension"&&item.Kind==CoreWebView2ContextMenuItemKind.Command&&
                item.Label.StartsWith("Lino action ",StringComparison.Ordinal)&&
                Guid.TryParseExact(item.Label["Lino action ".Length..],"N",out _);
            if(privateMarker)
            {
                items.RemoveAt(i);changed=true;continue;
            }
            if(item.Kind!=CoreWebView2ContextMenuItemKind.Submenu)continue;
            bool stripped=StripPrivateExtensionMarkers(item.Children);
            if(stripped&&item.Children.Count==0)items.RemoveAt(i);
            changed|=stripped;
        }
        return changed;
    }

    private static async Task<bool> SetExtensionContextArmedAsync(CoreWebView2 core,ExtensionContextGuard guard,bool arm,CancellationToken token)
    {
        var call="globalThis["+JsonSerializer.Serialize(guard.Key)+"]?.("+JsonSerializer.Serialize(guard.Token)+","+
            (arm?"true":"false")+")";
        return await core.ExecuteScriptAsync(call).WaitAsync(TimeSpan.FromSeconds(2),token)=="true";
    }
}
