using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lino.Windows.Extensions;

namespace Lino.Windows.Engine;

/// <summary>Manifest-driven native action adapter, separate from the pinned translation compatibility rules.</summary>
public static partial class ControlledExtensionShim
{
    private sealed record GenericLayout(string Worker,string Popup,bool Module,string Wrapper,string HelperImport,string WorkerImport);

    private static JsonObject ParseGenericManifest(byte[] bytes)
    {
        using var reader=new StreamReader(new MemoryStream(bytes));
        return JsonNode.Parse(reader.ReadToEnd())?.AsObject() ?? throw new InvalidDataException("Missing extension manifest.");
    }

    private static string? RelativeEntry(JsonNode? node)
    {
        string? path=node?.GetValue<string>();
        if(string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') ||
            path.Contains('?') || path.Contains('#') || path.Contains('%') ||
            path.Split('/').Any(s=>s.Length==0 || s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            return null;
        return path;
    }

    private static GenericLayout? ReadLayout(JsonObject manifest)
    {
        if(manifest["manifest_version"]?.GetValue<int>()!=3 ||
            manifest["background"] is not JsonObject background ||
            RelativeEntry(background["service_worker"]) is not { } worker ||
            manifest["action"] is not JsonObject action ||
            RelativeEntry(action["default_popup"]) is not { } popup)return null;
        var permission=manifest["permissions"] as JsonArray;
        var hosts=manifest["host_permissions"] as JsonArray;
        // URL identity must be observable under the publisher's own grants.
        // Never add activeTab, tabs, scripting or any host permission.
        if(permission?.Any(p=>p?.GetValue<string>() is "activeTab" or "tabs")!=true &&
            hosts?.Any(p=>p?.GetValue<string>() is { } h &&
                (h=="<all_urls>" || h.StartsWith("*://",StringComparison.Ordinal) ||
                 h.StartsWith("https://",StringComparison.Ordinal) || h.StartsWith("http://",StringComparison.Ordinal)))!=true)
            return null;
        var segments=worker.Split('/');
        var parent=string.Join("/",segments[..^1]);
        var wrapper=parent.Length==0?WorkerFile:parent+"/"+WorkerFile;
        if(worker.Equals(wrapper,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Reserved extension worker path.");
        var helperImport=segments.Length==1?"./"+ScriptFile:string.Concat(Enumerable.Repeat("../",segments.Length-1))+ScriptFile;
        return new(worker,popup,background["type"]?.GetValue<string>()=="module",wrapper,helperImport,"./"+segments[^1]);
    }

    public static bool CanPrepareGeneric(byte[] manifest)
    {
        try { return ReadLayout(ParseGenericManifest(manifest))!=null; }
        catch(Exception e) when(e is JsonException or InvalidOperationException or ArgumentException)
        { return false; }
    }

    public static IReadOnlySet<string> GenericAdapterFiles(byte[] preAdapterManifest)
    {
        var layout=ReadLayout(ParseGenericManifest(preAdapterManifest)) ??
            throw new InvalidDataException("The extension has no supported action adapter.");
        return new HashSet<string>([MarkerFile,ScriptFile,layout.Wrapper],StringComparer.Ordinal);
    }

    private static string GenericPath(string folder,string relative)=>Path.Combine(folder,relative.Replace('/',Path.DirectorySeparatorChar));

    private static void ApplyGenericManifest(JsonObject manifest,GenericLayout layout)
    {
        var permissions=manifest["permissions"] as JsonArray;
        if(permissions==null) { permissions=new JsonArray(); manifest["permissions"]=permissions; }
        // This promotion is disclosed in the import preview and included in
        // the installed manifest. It is the only additional permission.
        if(!permissions.Any(p=>p?.GetValue<string>()=="contextMenus")) permissions.Add("contextMenus");
        if(manifest["optional_permissions"] is JsonArray optional)
            for(int i=optional.Count-1;i>=0;i--)
                if(optional[i]?.GetValue<string>()=="contextMenus")optional.RemoveAt(i);
        manifest["background"]!["service_worker"]=layout.Wrapper;
    }

    private static string GenericWorker(string marker,GenericLayout layout)=>
        NormalizeGenericQueries(RenderWorker(marker,true).Replace("chrome.runtime.getURL('popup.html')",
            "chrome.runtime.getURL("+JsonSerializer.Serialize(layout.Popup)+")",StringComparison.Ordinal)
            .Replace("let receipt = null, lease = null;","let receipt = null, lease = null;\n"+InvalidateWorkerLease,StringComparison.Ordinal));

    // The receipt originates in an actual ordinary, foreground Lino browser
    // window. Native WebView2 represents controllers differently, so do not
    // ask its query(windowType=normal) to rediscover the proven active tab.
    // Preserve every other supported filter; no fallback to unrelated tabs.
    private static string NormalizeGenericQueries(string script) => script
        .Replace("if (opts.active === false || opts.highlighted === false) return [];",
            "if (opts.active === false || opts.highlighted === false || opts.currentWindow === false || opts.lastFocusedWindow === false || (opts.windowType && opts.windowType !== 'normal')) return [];",StringComparison.Ordinal)
        .Replace("if (filters.windowId === -2) delete filters.windowId;",
            "if (filters.windowId === -2) delete filters.windowId; delete filters.windowType;",StringComparison.Ordinal)
        .Replace("const matches = await query(filters);",
            "const matches = Object.keys(filters).length === 0 ? [t] : await query(filters);",StringComparison.Ordinal);

    private const string InvalidateWorkerLease="""
        const invalidate = tabId => {
          if (receipt?.id === tabId) receipt = null;
          if (lease?.id === tabId) {
            const prior = lease; lease = null;
            try { prior.port.postMessage(null); } catch {}
          }
        };
        tabs.onUpdated?.addListener((tabId, change) => {
          if (change.status === 'loading' || typeof change.url === 'string') invalidate(tabId);
        });
        tabs.onRemoved?.addListener(tabId => invalidate(tabId));
        """;

    private static string GenericWrapper(GenericLayout layout)=>
        layout.Module
        ? "import "+JsonSerializer.Serialize(layout.HelperImport)+";\nimport "+JsonSerializer.Serialize(layout.WorkerImport)+";\n"
        : "importScripts("+JsonSerializer.Serialize(layout.HelperImport)+", "+JsonSerializer.Serialize(layout.WorkerImport)+");\n";

    public static void PrepareGeneric(string folder)
    {
        var manifestPath=Path.Combine(folder,"manifest.json");
        var manifest=ParseGenericManifest(File.ReadAllBytes(manifestPath));
        var layout=ReadLayout(manifest) ?? throw new InvalidDataException("Unsupported manifest action adapter.");
        foreach(var name in new[]{MarkerFile,ScriptFile,layout.Wrapper})
            if(File.Exists(GenericPath(folder,name)) || Directory.Exists(GenericPath(folder,name)))
                throw new InvalidDataException("Reserved adapter file already exists.");
        if(!File.Exists(GenericPath(folder,layout.Worker)) || !File.Exists(GenericPath(folder,layout.Popup)))
            throw new InvalidDataException("Manifest action or worker file is missing.");
        var key=Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(folder,MarkerFile),key);
        File.WriteAllText(Path.Combine(folder,ScriptFile),GenericWorker("Lino action "+key,layout));
        // Keep the worker wrapper adjacent to the original service worker.
        // Legacy importScripts and module relative imports retain their base path.
        File.WriteAllText(GenericPath(folder,layout.Wrapper),GenericWrapper(layout));
        ApplyGenericManifest(manifest,layout);
        File.WriteAllText(manifestPath,manifest.ToJsonString());
    }

    public static string VerifyGeneric(string folder,byte[] preAdapterManifest)
    {
        var manifest=ParseGenericManifest(preAdapterManifest);
        var layout=ReadLayout(manifest) ?? throw new InvalidDataException("Unsupported manifest action adapter.");
        var marker=Marker(folder); var key=marker["Lino action ".Length..];
        if(key!=key.ToLowerInvariant())throw new InvalidDataException("Non-canonical action marker.");
        void Exact(string relative,string expected)
        {
            if(!File.ReadAllBytes(GenericPath(folder,relative)).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
                throw new InvalidDataException("Generic extension adapter differs from the verified transformation.");
        }
        Exact(MarkerFile,key);
        var worker=GenericWorker(marker,layout);
        Exact(ScriptFile,worker);
        Exact(layout.Wrapper,GenericWrapper(layout));
        ApplyGenericManifest(manifest,layout);
        Exact("manifest.json",manifest.ToJsonString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(worker)));
    }

    internal static string PopupScript(string marker,string source,long after,string nonce,InstalledControlledExtension package)
    {
        string original=PopupScript(marker,source,after,nonce);
        if(package.PackageId==ControlledExtensionStore.PackageId)return original;
        var popupAddress=ControlledExtensionPages.Address(package.ExpectedExtensionId,package.PopupPath);
        original=original.Replace("location.protocol !== 'chrome-extension:' || location.pathname !== '/popup.html'",
            "location.href !== "+JsonSerializer.Serialize(popupAddress),StringComparison.Ordinal);

        // Do not apply translation-specific message payload routing to unrelated extensions.
        // Use the manifest's own declared options entry; native tabs.create is not replaced.
        var start=original.IndexOf("const send = runtime.sendMessage.bind(runtime);",StringComparison.Ordinal);
        var end=original.IndexOf("const query = chrome.tabs.query.bind(chrome.tabs);",StringComparison.Ordinal);
        if(start<0 || end<=start)throw new InvalidOperationException("Unknown popup adapter template.");
        var replacement=string.Empty;
        if(package.OptionsPath is { Length:>0 } path)
        {
            var url=ControlledExtensionPages.Address(package.ExpectedExtensionId,path);
            replacement="runtime.openOptionsPage = cb => { chrome.webview.postMessage({kind:'lino-open-tab',nonce,url:"+
                JsonSerializer.Serialize(url)+"}); if(typeof cb === 'function') { queueMicrotask(cb); return; } return Promise.resolve(); };\n";
        }
        original=original[..start]+replacement+original[end..];
        // An extension can request initial popup state from its background
        // immediately at startup. Wait for the same real native tab receipt
        // before forwarding messages, so an early query cannot cache another
        // window or an empty active tab. Preserve native callback/Promise APIs.
        const string boundary="setTimeout(() => settle(null), 2500);";
        const string messageGate="""
            let hostApproved = false, hostRevoked = false, resolveAdmission;
            const admission = new Promise(resolve => { resolveAdmission = resolve; });
            chrome.webview.addEventListener('message', event => {
              const message = event.data;
              if (message?.nonce !== nonce) return;
              if (message.kind === 'lino-host-admitted' && !hostRevoked) {
                hostApproved = true; resolveAdmission(true);
              } else if (message.kind === 'lino-host-revoked') {
                hostApproved = false; hostRevoked = true; selected = null;
                resolveAdmission(false);
                try { port?.disconnect(); } catch {}
              }
            });
            const sendNative = runtime.sendMessage.bind(runtime);
            runtime.sendMessage = (...args) => {
              const hasCallback = typeof args.at(-1) === 'function';
              const ready = Promise.all([proof,admission]).then(([r,ok]) => {
                if (!ok || !hostApproved || !r || selected !== r) throw new Error('No current native tab receipt.');
                return sendNative(...args);
              });
              if (hasCallback) { ready.catch(() => {}); return; }
              return ready;
            };
            """;
        if(!original.Contains(boundary,StringComparison.Ordinal))throw new InvalidOperationException("Unknown proof initialization.");
        return NormalizeGenericQueries(original.Replace(boundary,boundary+"\n"+messageGate,StringComparison.Ordinal)
            .Replace("if (selected && r === null) {","if (selected && r === null) { selected = null; chrome.webview.postMessage({kind:'lino-dismiss-popup',nonce});",StringComparison.Ordinal)
            .Replace("const r = await proof;","const r = await proof; if (!await admission || !hostApproved) return [];",StringComparison.Ordinal));
    }
}