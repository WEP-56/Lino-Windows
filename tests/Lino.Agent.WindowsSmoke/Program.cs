using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Lino.Windows.Agent;

internal static class Program
{
    // Run with a closed browser; ownership is never transferred from an existing host.
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0])) { Console.Error.WriteLine("Usage: Lino.Agent.WindowsSmoke <path to published lino-agent.exe>"); return 2; }
        var ui = Dispatcher.CurrentDispatcher;
        var space = Guid.NewGuid();
        var tab = Guid.NewGuid();
        var focusDelivery = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var findDelivery = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new BrowserAgentHost(ui, () => [new AgentSpace(space.ToString(),"Fixture","F",true,
            [new AgentTab(tab.ToString(),"Fixture tab","https://local.example/test?q=hidden",true)])],
            request => ui.CheckAccess() ? request switch {
                var r when r == new AgentFocusRequest(space, tab) => delivered => focusDelivery.TrySetResult(delivered),
                var r when r == new AgentFocusRequest(space, tab, "fixture query") => delivered => findDelivery.TrySetResult(delivered),
                _ => null
            } : null);
        var check = Task.Run(async () => {
            try {
                using var identity = WindowsIdentity.GetCurrent();
                using (var pipe = new NamedPipeClientStream(".", AgentContract.PipeName(identity.User!), PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification)) {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    await pipe.ConnectAsync(timeout.Token);
                    var acl = pipe.GetAccessControl();
                    var aclRules = acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
                    var net = new SecurityIdentifier(WellKnownSidType.NetworkSid,null);
                    if (!identity.User!.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
                        !aclRules.Any(r => r.AccessControlType == AccessControlType.Deny && net.Equals(r.IdentityReference)) ||
                        aclRules.Any(r => r.AccessControlType == AccessControlType.Allow && !identity.User.Equals(r.IdentityReference)))
                        throw new Exception("Unexpected bridge owner or ACL.");
                    await AgentContract.WriteAsync(pipe,new JsonObject { ["method"]="tab.list" },AgentContract.RequestLimit,timeout.Token);
                    // Let the server write before reading, as a descheduled client would.
                    await Task.Delay(250,timeout.Token);
                    var delayed = await AgentContract.ReadAsync(pipe,AgentContract.ReplyLimit,timeout.Token);
                    if ((string?)delayed["tabs"]?[0]?["title"] != "Fixture tab")
                        throw new Exception("The bridge dropped a reply before the client could read it.");
                }
                var (code, result) = await Invoke(args[0], "tabs --json");
                if (code != 0 || (string?)result["tabs"]![0]!["url"] != "https://local.example" ||
                    (string?)result["tabs"]![0]!["title"] != "Fixture tab") throw new Exception("CLI did not round-trip local fixture.");
                await CheckMcpRoundTrip(args[0]);
                var (badRequest, badFocus) = await Invoke(args[0], $"tab request-focus {Guid.NewGuid()} {tab} --json");
                if (badRequest == 0 || (string?)badFocus["code"] != "FOCUS_UNAVAILABLE" || focusDelivery.Task.IsCompleted)
                    throw new Exception("An out-of-scope tab focus request reached the fixture.");
                var (validRequest, goodFocus) = await Invoke(args[0], $"tab request-focus {space} {tab} --json");
                if (validRequest != 0 || (string?)goodFocus["status"] != "confirmation_requested" ||
                    !await focusDelivery.Task.WaitAsync(TimeSpan.FromSeconds(2)))
                    throw new Exception("The CLI did not report the confirmation submission.");
                var (findCode,goodFind) = await Invoke(args[0], $"tab request-find {space} {tab} \"fixture query\" --json");
                if (findCode != 0 || (string?)goodFind["status"] != "confirmation_requested" ||
                    goodFind.ToJsonString().Contains("fixture query") ||
                    !await findDelivery.Task.WaitAsync(TimeSpan.FromSeconds(2)))
                    throw new Exception("The CLI failed to submit a typed find confirmation.");
                await ui.InvokeAsync(host.Dispose);
                var (closed, error) = await Invoke(args[0], "status --json");
                if (closed == 0 || (string?)error["code"] != "HOST_UNAVAILABLE") throw new Exception("Host still accessible after disabling.");
            } finally { ui.BeginInvokeShutdown(DispatcherPriority.Normal); }
        });
        Dispatcher.Run();
        check.GetAwaiter().GetResult();
        Console.WriteLine("Synthetic transport fixture only: Windows pipe ACL, typed CLI reply, focus/find frames, offline after disable: passed.");
        return 0;
    }
    static async Task CheckMcpRoundTrip(string exe)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(exe), "mcp") {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true
        }) ?? throw new InvalidOperationException("Failed to launch the test MCP client.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            async Task<JsonNode> Exchange(string request)
            {
                await process.StandardInput.WriteLineAsync(request.AsMemory(),timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                var line=await process.StandardOutput.ReadLineAsync(timeout.Token);
                return line is not null ? JsonNode.Parse(line)! :
                    throw new InvalidOperationException("MCP closed before the response.");
            }
            var init=await Exchange("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
            if ((int?)init["id"]!=1 || init["result"]?["protocolVersion"] is null)
                throw new InvalidOperationException("MCP initialization failed.");
            var tools=await Exchange("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            if (tools["result"]?["tools"]?.AsArray().Any(t=>(string?)t?["name"]=="lino_tab")!=true)
                throw new InvalidOperationException("MCP tab listing was not advertised.");
            var list=await Exchange("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"lino_tab","arguments":{"action":"list"}}}""");
            string? text=(string?)list["result"]?["content"]?[0]?["text"];
            if ((int?)list["id"]!=3 || (bool?)list["result"]?["isError"]!=false || text is null ||
                !text.Contains("Fixture tab | https://local.example",StringComparison.Ordinal) ||
                text.Contains("/test",StringComparison.Ordinal) || text.Contains("q=hidden",StringComparison.Ordinal))
                throw new InvalidOperationException("MCP did not return scoped tab metadata through the live local pipe.");
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            if(process.ExitCode!=0)throw new InvalidOperationException("MCP stdio client did not shut down cleanly.");
            Console.WriteLine("PASS synthetic MCP transport: stdio initialize, discovery, typed tab listing, and shutdown (not production authorization)");
        }
        finally { if(!process.HasExited)process.Kill(); }
    }

    static async Task<(int,JsonObject)> Invoke(string exe,string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.GetFullPath(exe),args) { UseShellExecute=false, RedirectStandardOutput=true })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try {
            var output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return (p.ExitCode,JsonNode.Parse(output)!.AsObject());
        } catch (OperationCanceledException) { if (!p.HasExited) p.Kill(); throw; }
    }
}
