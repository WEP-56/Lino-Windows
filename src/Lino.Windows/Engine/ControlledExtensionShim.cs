using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lino.Windows.Engine;

// Native context-menu receipt and worker bootstrap inspired by Sol Browser,
// ExtensionAction.cs and ExtensionShim.cs (MIT; see licenses/SOL-BROWSER-MIT.txt).
// This deliberately does not implement a virtual Chrome tab/window API.
public static partial class ControlledExtensionShim
{
    public const string MarkerFile = "lino-action-marker.txt";
    internal const string ScriptFile = "lino-controlled-action.js";
    private const string WorkerFile = "lino-controlled-worker.js";
    public static IReadOnlySet<string> AdapterFiles { get; } = System.Collections.Frozen.FrozenSet.ToFrozenSet(new[] { MarkerFile, ScriptFile, WorkerFile }, StringComparer.Ordinal);

    public static string Marker(string folder)
    {
        var key = File.ReadAllText(Path.Combine(folder, MarkerFile));
        if (!Guid.TryParseExact(key, "N", out _)) throw new InvalidDataException("Invalid extension action marker.");
        return "Lino action " + key;
    }

    // Called only on a validated, separately extracted copy.
    public static void Prepare(string adaptedFolder)
    {
        var manifestPath = Path.Combine(adaptedFolder, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject() ?? throw new InvalidDataException();
        if (manifest["manifest_version"]?.GetValue<int>() != 3 ||
            manifest["background"] is not JsonObject background ||
            background["service_worker"]?.GetValue<string>() is not { Length: > 0 } worker ||
            manifest["action"]?["default_popup"]?.GetValue<string>() != "popup.html" ||
            manifest["permissions"] is not JsonArray permissions ||
            !permissions.Any(p => p?.GetValue<string>() == "contextMenus") ||
            !permissions.Any(p => p?.GetValue<string>() == "activeTab"))
            throw new InvalidDataException("Unsupported controlled extension manifest.");
        // Exact curated package only, no generalized rewriting of arbitrary paths.
        if (worker != "background.js") throw new InvalidDataException("Unexpected worker entry.");
        foreach (string file in new[] { MarkerFile, ScriptFile, WorkerFile })
            if (File.Exists(Path.Combine(adaptedFolder, file))) throw new InvalidDataException("Reserved adapter file already exists.");
        File.WriteAllText(Path.Combine(adaptedFolder, MarkerFile), Guid.NewGuid().ToString("N"));
        File.WriteAllText(Path.Combine(adaptedFolder, ScriptFile), RenderWorker(Marker(adaptedFolder)));
        File.WriteAllText(Path.Combine(adaptedFolder, WorkerFile),
            background["type"]?.GetValue<string>() == "module"
                ? "import './" + ScriptFile + "';\nimport './background.js';\n"
                : "importScripts('" + ScriptFile + "', 'background.js');\n");
        background["service_worker"] = WorkerFile;
        File.WriteAllText(manifestPath, manifest.ToJsonString());
    }

    internal static (byte[] Legacy, byte[] Current, bool Upgrade) Verify(string adaptedFolder, ReadOnlySpan<byte> officialManifest)
    {
        using var reader = new StreamReader(new MemoryStream(officialManifest.ToArray()));
        var manifest = JsonNode.Parse(reader.ReadToEnd())?.AsObject() ?? throw new InvalidDataException();
        if (manifest["background"] is not JsonObject background ||
            background["service_worker"]?.GetValue<string>() != "background.js")
            throw new InvalidDataException("Unexpected official worker entry.");
        var marker = Marker(adaptedFolder);
        var key = marker["Lino action ".Length..];
        if (key != key.ToLowerInvariant()) throw new InvalidDataException("Non-canonical extension marker.");
        void Exact(string file, string expected)
        {
            if (!File.ReadAllBytes(Path.Combine(adaptedFolder,file)).AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(expected)))
                throw new InvalidDataException("Adapted extension file differs from the controlled transformation.");
        }
        Exact(MarkerFile,key);
        byte[] actual = File.ReadAllBytes(Path.Combine(adaptedFolder, ScriptFile));
        var newline = actual.Contains((byte)13) ? "\r\n" : "\n";
        byte[] legacy = System.Text.Encoding.UTF8.GetBytes(RenderWorker(marker).ReplaceLineEndings(newline));
        byte[] current = System.Text.Encoding.UTF8.GetBytes(RenderWorker(marker, true).ReplaceLineEndings(newline));
        bool upgrade = actual.AsSpan().SequenceEqual(legacy);
        if (!upgrade && !actual.AsSpan().SequenceEqual(current))
            throw new InvalidDataException("The controlled extension worker does not match the verified adapter.");
        Exact(WorkerFile,background["type"]?.GetValue<string>() == "module"
            ? "import './" + ScriptFile + "';\nimport './background.js';\n"
            : "importScripts('" + ScriptFile + "', 'background.js');\n");
        background["service_worker"] = WorkerFile;
        Exact("manifest.json",manifest.ToJsonString());
        return (legacy, current, upgrade);
    }

    private static string RenderWorker(string marker, bool commands = false) =>
        WorkerScript.Replace("__COMMAND_INIT__", commands ? CommandInit : "", StringComparison.Ordinal)
            .Replace("__COMMAND_HANDLE__", commands ? CommandHandle : "", StringComparison.Ordinal)
            .Replace("__MARKER__", JsonSerializer.Serialize(marker), StringComparison.Ordinal).ReplaceLineEndings("\n");

    // Preserve native registration and removal. WebView2 has no browser
    // accelerator UI, so also deliver host shortcuts to these same listeners.
    private const string CommandInit = """
        const listeners = new Set(), event = chrome.commands?.onCommand;
        if (event) {
          const add = event.addListener.bind(event), remove = event.removeListener.bind(event);
          event.addListener = fn => { add(fn); listeners.add(fn); };
          event.removeListener = fn => { remove(fn); listeners.delete(fn); };
        }
        """;

    private const string CommandHandle = """
        if (typeof message?.command === 'string') {
          const active = lease, name = message.command;
          if (!active || active.port !== port || active.used || !listeners.size ||
              !Object.hasOwn(chrome.runtime.getManifest().commands || {}, name)) {
            port.postMessage({ command: name, ok: false }); return;
          }
          active.used = true;
          let ok = false;
          try {
            const tab = await tabs.get(active.id);
            if (lease === active && tab.url === active.url) {
              await Promise.all([...listeners].map(fn => fn(name, tab)));
              ok = true;
            }
          } catch {}
          if (lease === active) port.postMessage({ command: name, ok });
          return;
        }
        """;

    // The native context menu click is what grants activeTab. A popup must
    // consume a fresh receipt; a closed/disconnected popup revokes this shim's
    // selection, leaving the native permissions unchanged.
    private const string WorkerScript = """
        (() => {
          const marker = __MARKER__, id = 'lino_action_' + marker.slice(-32);
          const menus = chrome.contextMenus, tabs = chrome.tabs;
          let receipt = null, lease = null;__COMMAND_INIT__
          function intercept(event, hidden) {
            const wrappers = new WeakMap(), listeners = new Set();
            const add = event.addListener.bind(event), remove = event.removeListener.bind(event), has = event.hasListener.bind(event);
            event.addListener = listener => {
              if (!wrappers.has(listener)) wrappers.set(listener, (...args) => { if (!hidden(args[0])) return listener(...args); });
              add(wrappers.get(listener)); listeners.add(listener);
            };
            event.removeListener = listener => { remove(wrappers.get(listener) || listener); listeners.delete(listener); };
            event.hasListener = listener => has(wrappers.get(listener) || listener);
            event.hasListeners = () => listeners.size > 0;
            return add;
          }
          const ensure = () => menus.create({ id, title: marker, contexts: ['all'] }, () => { void chrome.runtime.lastError; });
          const clear = menus.removeAll.bind(menus);
          menus.removeAll = cb => typeof cb === 'function'
            ? clear(() => { const failed = !!chrome.runtime.lastError; try { cb(); } finally { if (!failed) ensure(); } })
            : clear().then(value => { ensure(); return value; });
          const addClick = intercept(menus.onClicked, info => info.menuItemId === id);
          addClick((info, tab) => {
            if (info.menuItemId !== id || !Number.isInteger(tab?.id) || typeof tab?.url !== 'string') return;
            receipt = { id: tab.id, url: tab.url, stamp: Date.now() };
            lease = null;
          });
          ensure();
          const addConnect = intercept(chrome.runtime.onConnect, p => p.name === marker);
          addConnect(port => {
            if (port.name !== marker || port.sender?.id !== chrome.runtime.id ||
                port.sender?.url !== chrome.runtime.getURL('popup.html')) return;
            port.onMessage.addListener(async message => {__COMMAND_HANDLE__
              if (!receipt || lease || !Number.isFinite(message?.after) || receipt.stamp < message.after ||
                  Date.now() - receipt.stamp > 5000 || receipt.url !== message.url) { port.postMessage(null); return; }
              const r = receipt;
              try {
                const actual = await tabs.get(r.id);
                if (receipt !== r || actual.url !== r.url) { port.postMessage(null); return; }
                receipt = null;
                lease = { ...r, port };
                port.postMessage({ id: r.id, url: r.url, stamp: r.stamp });
              } catch { port.postMessage(null); }
            });
            port.onDisconnect.addListener(() => { if (lease?.port === port) lease = null; });
          });
          const query = tabs.query.bind(tabs);
          tabs.query = (options, callback) => {
            const opts = options || {};
            if (!(opts.active === true || opts.currentWindow === true || opts.lastFocusedWindow === true || opts.windowId === -2))
              return typeof callback === 'function' ? query(options, callback) : query(options);
            const result = (async () => {
              if (opts.active === false || opts.highlighted === false) return [];
              const current = lease;
              if (!current) return [];
              try {
                const t = await tabs.get(current.id);
                const filters = { ...opts }; for (const key of ["active","highlighted","currentWindow","lastFocusedWindow"]) delete filters[key];
                if (filters.windowId === -2) delete filters.windowId;
                const matches = await query(filters);
                return lease === current && t.url === current.url && matches.some(m => m.id === t.id) ? [t] : [];
              } catch { return []; }
            })();
            if (typeof callback !== 'function') return result;
            result.then(callback, () => callback([]));
          };
        })();
        """;

    // Executed by the popup host before page scripts. A matching native
    // receipt is a prerequisite, not a fallback to an arbitrary active view.
    internal static string PopupScript(string marker, string source, long after, string nonce) =>
        PopupScriptTemplate.Replace("__MARKER__", JsonSerializer.Serialize(marker), StringComparison.Ordinal)
            .Replace("__SOURCE__", JsonSerializer.Serialize(source), StringComparison.Ordinal)
            .Replace("__AFTER__", after.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__NONCE__", JsonSerializer.Serialize(nonce), StringComparison.Ordinal);

    internal static string DispatchCommand(string command, string nonce) =>
        $"window.dispatchEvent(new CustomEvent({JsonSerializer.Serialize(nonce)}, {{detail:{JsonSerializer.Serialize(command)}}}))";

    private const string PopupScriptTemplate = """
        (() => {
          if (location.protocol !== 'chrome-extension:' || location.pathname !== '/popup.html' ||
              !globalThis.chrome?.tabs || !chrome.runtime?.connect) return;
          const marker = __MARKER__, expected = __SOURCE__, after = __AFTER__, nonce = __NONCE__;
          // The extension calls close() after translating. The embedded controller
          // shares the browser HWND, so only ask the host to dismiss this panel.
          if (window === window.top) {
            globalThis.close = () => chrome.webview.postMessage({ kind: 'lino-dismiss-popup', nonce });
          }
          // The pinned popup delegates options and links to its background
          // worker. Route these before WebView2 creates a standalone window.
          document.addEventListener('DOMContentLoaded', () => {
            new ResizeObserver(() => {
              const height = Math.ceil(document.body.getBoundingClientRect().height);
              if (height > 0) chrome.webview.postMessage({ kind: 'lino-popup-size', nonce, height });
            }).observe(document.body);
          }, { once: true });
          const runtime = chrome.runtime, tabs = chrome.tabs;
          const send = runtime.sendMessage.bind(runtime);
          const options = runtime.getURL('options.html');
          function open(url, callback, response) {
            chrome.webview.postMessage({ kind: 'lino-open-tab', nonce, url });
            if (typeof callback === 'function') { queueMicrotask(() => callback(response)); return; }
            return Promise.resolve(response);
          }
          runtime.sendMessage = (...args) => {
            const msg = args[0]?.payload;
            const callback = args.at(-1);
            if (msg?.method === 'openOptionsPage' || msg?.method === 'openAboutPage') {
              const route = msg.method === 'openAboutPage' ? '#about' : msg.data?.pageRoute || '';
              return open(options + route, callback, { ok: true });
            }
            if (msg?.method === 'openInTab' && typeof msg.data === 'string')
              return open(msg.data, callback, { ok: true });
            return send(...args);
          };
          runtime.openOptionsPage = cb => open(options, cb);
          tabs.create = (props, cb) => open(props?.url || '', cb);
          const query = chrome.tabs.query.bind(chrome.tabs);
          let selected = null, proofSettled = false;
          let resolveProof;
          const proof = new Promise(resolve => { resolveProof = resolve; });
          function settle(r) { if (proofSettled) return false; proofSettled = true; selected = r; resolveProof(r); return true; }
          let port;
          try {
            port = chrome.runtime.connect({ name: marker });
            window.addEventListener(nonce, event => {
              if (selected) port.postMessage({ command: event.detail });
            }, { once: true });
            port.onMessage.addListener(r => {
              if (selected && r === null) {
                chrome.webview.postMessage({ kind: 'lino-command-result', nonce, ok: false, stale: true });
                return;
              }
              if (selected && typeof r?.command === 'string') {
                chrome.webview.postMessage({ kind: 'lino-command-result', nonce, ok: r.ok === true });
                return;
              }
              if (!r || r.url !== expected || !Number.isInteger(r.id) || r.stamp < after) { settle(null); return; }
              if (!settle(r)) return;
              chrome.webview?.postMessage({ kind: 'lino-extension-proof', nonce, ...r });
            });
            port.onDisconnect.addListener(() => { selected = null; settle(null); });
            port.postMessage({ after, url: expected });
          } catch { settle(null); }
          setTimeout(() => settle(null), 2500);
          chrome.tabs.query = (options, callback) => {
            const opts = options || {};
            if (!(opts.active === true || opts.currentWindow === true || opts.lastFocusedWindow === true || opts.windowId === -2))
              return typeof callback === 'function' ? query(options, callback) : query(options);
            const result = (async () => {
              if (opts.active === false || opts.highlighted === false) return [];
              const r = await proof;
              if (!r || selected !== r) return [];
              try {
                const t = await chrome.tabs.get(r.id);
                const filters = { ...opts }; for (const key of ["active","highlighted","currentWindow","lastFocusedWindow"]) delete filters[key];
                if (filters.windowId === -2) delete filters.windowId;
                const matches = await query(filters);
                return selected === r && t.url === expected && matches.some(m => m.id === t.id) ? [t] : [];
              } catch { return []; }
            })();
            if (typeof callback !== 'function') return result;
            result.then(callback, () => callback([]));
          };
        })();
        """;
}
