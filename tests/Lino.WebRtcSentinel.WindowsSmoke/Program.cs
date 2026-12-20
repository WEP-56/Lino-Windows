using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

internal static class Program
{
    private const uint Cookie = 0x2112a442;
    private const string Origin = "https://lino-webrtc-sentinel.invalid/";

    [STAThread]
    private static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !Environment.UserInteractive || HasOverrides())
        {
            Console.WriteLine("UNSUPPORTED: disposable hosted interactive runtime without overrides required.");
            return 78;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var host = new Grid();
        var window = new Window { Title = "Lino synthetic ICE diagnostic", Width = 460, Height = 280, Content = host };
        window.Loaded += async (_, _) =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            int status = 1;
            try
            {
                var baseline = await ProbeAsync(host, "A", false, deadline.Token);
                if (!baseline.Completed || baseline.Bindings == 0)
                {
                    status = 78;
                    Console.WriteLine("UNSUPPORTED: default synthetic ICE did not prove owned UDP reachability.");
                    return;
                }
                var experiment = await ProbeAsync(host, "B", true, deadline.Token);
                var repeat = await ProbeAsync(host, "A-prime", false, deadline.Token);
                if (!repeat.Completed || repeat.Bindings == 0)
                {
                    status = 78;
                    Console.WriteLine("UNSUPPORTED: repeated default control did not prove owned UDP reachability.");
                    return;
                }
                if (!experiment.Completed || experiment.Bindings != 0 || experiment.NumericHostOrSrflx)
                    throw new InvalidOperationException("Experimental arm did not meet its synthetic zero-binding/no numeric host-or-srflx expectation.");
                Console.WriteLine("PASS: owned UDP sentinel only. No claim about product protection, other egress, or anonymity.");
                status = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine($"FAIL: {ex.GetType().Name} (0x{ex.HResult:X8})."); }
            finally { app.Shutdown(status); }
        };
        return app.Run(window);
    }

    private static async Task<Observation> ProbeAsync(Grid host, string arm, bool experiment, CancellationToken token)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token);
        bound.CancelAfter(TimeSpan.FromSeconds(43));
        var active = bound.Token;
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.ExclusiveAddressUse = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        int bindingCount = 0;
        var root = Directory.CreateTempSubdirectory("Lino-IceDiagnostic-");
        var page = Directory.CreateDirectory(Path.Combine(root.FullName, "Page"));
        File.WriteAllText(Path.Combine(page.FullName, "index.html"), $$"""
            <!doctype html><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'">
            <script>
            (async () => {
              const report = globalThis.linoIce = { completed:false, host:0, srflx:0, relay:0, mdns:0, numericHostOrSrflx:false };
              const pc = new RTCPeerConnection({iceServers:[{urls:"stun:127.0.0.1:{{port}}"}]});
              pc.onicecandidate = ({candidate:c}) => {
                if (!c) return;
                if (c.type === "host" || c.type === "srflx" || c.type === "relay") report[c.type]++;
                const a = c.address || "";
                if (a.endsWith(".local")) report.mdns++;
                if ((c.type === "host" || c.type === "srflx") &&
                    (/^[0-9.]+$/.test(a) || a.includes(":"))) report.numericHostOrSrflx = true;
              };
              pc.onicegatheringstatechange = () => {
                if (pc.iceGatheringState === "complete") { report.completed = true; pc.close(); }
              };
              pc.createDataChannel("synthetic-no-peer");
              try { await pc.setLocalDescription(await pc.createOffer()); } catch { pc.close(); }
            })();
            </script><p>Synthetic WebRTC diagnostic; no remote peer.</p>
            """);

        var receive = CountBindingsAsync();
        var view = new WebView2();
        host.Children.Add(view);
        bool completed = false, numeric = false;
        int candidatesHost = 0, candidatesSrflx = 0, candidatesRelay = 0, mdns = 0;
        try
        {
            var options = new CoreWebView2EnvironmentOptions { ExclusiveUserDataFolderAccess = true };
            // This is a Chromium diagnostic switch, not a supported WebView2 production privacy API.
            if (experiment) options.AdditionalBrowserArguments = "--force-webrtc-ip-handling-policy=disable_non_proxied_udp";
            var requested = Path.Combine(root.FullName, "Profile");
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: requested, options: options).WaitAsync(active);
            if (!string.Equals(Path.GetFullPath(env.UserDataFolder), requested, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected synthetic UDF.");
            await view.EnsureCoreWebView2Async(env).WaitAsync(active);
            var core = view.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("lino-webrtc-sentinel.invalid", page.FullName, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
            {
                if (args.Request.Uri != Origin + "index.html")
                    args.Response = env.CreateWebResourceResponse(new MemoryStream(), 403, "Forbidden", "");
            };
            core.Navigate(Origin + "index.html");
            while (true)
            {
                await Task.Delay(100, active);
                if (core.Source != Origin + "index.html") continue;
                using var data = JsonDocument.Parse(await core.ExecuteScriptAsync("globalThis.linoIce").WaitAsync(active));
                var report = data.RootElement;
                if (report.ValueKind != JsonValueKind.Object || !report.GetProperty("completed").GetBoolean()) continue;
                completed = true;
                numeric = report.GetProperty("numericHostOrSrflx").GetBoolean();
                candidatesHost = report.GetProperty("host").GetInt32();
                candidatesSrflx = report.GetProperty("srflx").GetInt32();
                candidatesRelay = report.GetProperty("relay").GetInt32();
                mdns = report.GetProperty("mdns").GetInt32();
                break;
            }
            await Task.Delay(250, active); // Allow the owned receive loop to consume already delivered datagrams.
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && bound.IsCancellationRequested) { }
        finally
        {
            host.Children.Remove(view);
            view.Dispose();
            bound.Cancel();
            try { await receive; }
            catch (OperationCanceledException) when (bound.IsCancellationRequested) { }
        }
        Console.WriteLine($"{arm}: complete={completed}, owned-bindings={bindingCount}, host={candidatesHost}, srflx={candidatesSrflx}, relay={candidatesRelay}, mDNS={mdns}, numeric-host-or-srflx={numeric}");
        return new(completed, bindingCount, numeric);

        async Task CountBindingsAsync()
        {
            while (true)
            {
                var packet = await udp.ReceiveAsync(active).ConfigureAwait(false);
                byte[] bytes = packet.Buffer;
                if (!packet.RemoteEndPoint.Address.Equals(IPAddress.Loopback) || bytes.Length < 20 ||
                    BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(0, 2)) != 1 ||
                    BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2, 2)) != bytes.Length - 20 ||
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4, 4)) != Cookie)
                    continue;
                Interlocked.Increment(ref bindingCount);
                byte[] reply = new byte[32];
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(0, 2), 0x0101);
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2, 2), 12);
                bytes.AsSpan(4, 16).CopyTo(reply.AsSpan(4));
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(20, 2), 0x0020);
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(22, 2), 8);
                reply[25] = 1;
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(26, 2), (ushort)(packet.RemoteEndPoint.Port ^ 0x2112));
                BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(28, 4), 0x7f000001 ^ Cookie);
                await udp.SendAsync(reply.AsMemory(), packet.RemoteEndPoint, active).ConfigureAwait(false);
            }
        }
    }

    private static bool HasOverrides()
    {
        foreach (string property in new[] { "USER_DATA_FOLDER", "ADDITIONAL_BROWSER_ARGUMENTS", "BROWSER_EXECUTABLE_FOLDER" })
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_" + property))) return true;
        string appName = Path.GetFileName(Environment.ProcessPath) ?? "";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            using var registry = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            foreach (string property in new[] { "UserDataFolder", "AdditionalBrowserArguments", "BrowserExecutableFolder" })
            {
                using var key = registry.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge\WebView2\" + property);
                if (key?.GetValue(appName) is not null || key?.GetValue("*") is not null) return true;
            }
        }
        return false;
    }

    private sealed record Observation(bool Completed, int Bindings, bool NumericHostOrSrflx);
}
