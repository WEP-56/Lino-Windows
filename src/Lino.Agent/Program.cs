using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lino.Windows.Agent;

namespace Lino.Agent;

internal static class Program
{
    const string Usage = "lino-agent connect (status | health | spaces | space list | tabs [--space <id|name>]) [--json]\nlino-agent mcp  (stdio; use lino_connect for a browser approval)\nlino-agent launch  (open the packaged Windows browser explicitly)";
    static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length == 0 || args is ["help"] or ["-h"] or ["--help"]) { Console.WriteLine(Usage); return 0; }
        if (args is ["launch"]) return LaunchBrowser();
        if (args is ["mcp"])
        {
            var claim = Guid.NewGuid().ToString();
            bool requested=false;
            try { return await Mcp.Run(async request =>
            {
                var method=(string?)request["method"];
                if(method=="session.request")requested=true;
                if(requested)request["session"]=claim;
                var reply=await Call(request);
                if(method=="session.revoke" && (bool?)reply["ok"]==true)
                {
                    requested=false;
                    claim=Guid.NewGuid().ToString();
                }
                return reply;
            }); }
            finally { if(requested)await Call(new JsonObject { ["method"]="session.revoke",["session"]=claim }); }
        }
        bool connect = args.FirstOrDefault()=="connect";
        if(connect)args=args[1..];
        bool findRequest = args is ["tab","request-find",_,_,_] or ["tab","request-find",_,_,_,"--json"];
        bool json = findRequest ? args.Length == 6 : args.Contains("--json");
        var parts = findRequest ? args[..5] : args.Where(a => a != "--json").ToArray();
        var method = parts switch {
            ["status"] => "browser.status", ["health"] => "health", ["spaces"] or ["space","list"] => "space.list",
            ["tabs"] or ["tabs","--space",_] => "tab.list", ["tab","request-focus",_,_] => "tab.request_focus",
            ["tab","request-find",_,_,_] when findRequest => "tab.request_find", _ => null };
        if (method == null) { Console.Error.WriteLine(Usage); return 2; }
        var request = new JsonObject { ["method"] = method };
        if (parts.Length == 3) request["space"] = parts[2];
        if (method is "tab.request_focus" or "tab.request_find") {
            request["space"] = parts[2]; request["tab"] = parts[3];
            if (!AgentContract.ReadId(request["space"], out _) || !AgentContract.ReadId(request["tab"], out _)) {
                Console.Error.WriteLine("Provide full Space and tab IDs from tabs --json.");
                return 2;
            }
        }
        if (findRequest) {
            request["query"] = parts[4];
            if (!AgentContract.ReadFindQuery(request["query"], out _)) {
                Console.Error.WriteLine("Provide a short visible single-line find query.");
                return 2;
            }
        }
        JsonObject reply;
        if(connect)
        {
            if(Console.IsInputRedirected || method is "tab.request_focus" or "tab.request_find")
            { Console.Error.WriteLine("CLI connections require an interactive terminal and a read-only command."); return 2; }
            var claim=Guid.NewGuid().ToString();
            Console.Error.WriteLine("Focus the ordinary Lino window, then wait for its approval dialog.");
            await Task.Delay(TimeSpan.FromSeconds(4));
            var pairing=await Call(new JsonObject { ["method"]="session.request",["session"]=claim });
            if((bool?)pairing["ok"]!=true)reply=pairing;
            else
            {
                try
                {
                    Console.Error.WriteLine("After approving in Lino, press Enter in this terminal to read.");
                    if(Console.ReadLine() is null)return 1;
                    request["session"]=claim;
                    reply=await Call(request);
                }
                finally { await Call(new JsonObject { ["method"]="session.revoke",["session"]=claim }); }
            }
        }
        else reply=await Call(request);
        if (!connect && (string?)reply["code"] == "SESSION_REQUIRED")
            reply["message"] = method is "tab.request_focus" or "tab.request_find"
                ? "Use the MCP client and call lino_connect before requesting Focus or Find. Each action still needs browser approval."
                : "Use lino-agent connect <command> in an interactive terminal, then approve in the browser.";
        var ok = (bool?)reply["ok"] == true;
        if (json) Console.WriteLine(reply.ToJsonString());
        else (ok ? Console.Out : Console.Error).WriteLine(ok ? (string?)reply["text"] : $"[{reply["code"]}] {reply["message"]}");
        return ok ? 0 : 1;
    }

    private static int LaunchBrowser()
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Lino Browser requires Windows."); return 1; }
        var executable = Path.Combine(AppContext.BaseDirectory, "LinoBrowser.exe");
        if (!File.Exists(executable)) {
            Console.Error.WriteLine("LinoBrowser.exe is not alongside lino-agent.exe. Launch the browser from its installation folder.");
            return 1;
        }
        try {
            using var process = Process.Start(new ProcessStartInfo(executable) {
                UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory
            });
            return process is null ? 1 : 0;
        } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {
            Console.Error.WriteLine("Lino Browser could not start.");
            return 1;
        }
    }

    internal static async Task<JsonObject> Call(JsonObject request)
    {
        if (!OperatingSystem.IsWindows()) return AgentContract.Error("HOST_UNAVAILABLE","The local browser bridge requires Windows.");
        using var id = WindowsIdentity.GetCurrent();
        if (id.User is not { } user) return AgentContract.Error("HOST_UNAVAILABLE", "No Windows user SID.");
        using var pipe = new NamedPipeClientStream(".", AgentContract.PipeName(user), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try {
            await pipe.ConnectAsync(1200, cancel.Token);
            // .NET 10 CurrentUserOnly compares the token's default Owner SID, which
            // can be a group when elevated. Verify this handle against the actual user.
            if (!user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
                throw new UnauthorizedAccessException("Unexpected local browser pipe owner.");
            await AgentContract.WriteAsync(pipe, request, AgentContract.RequestLimit, cancel.Token);
            return await AgentContract.ReadAsync(pipe, AgentContract.ReplyLimit, cancel.Token);
        } catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException or JsonException) {
            return AgentContract.Error("HOST_UNAVAILABLE", "Cannot reach the local browser. Open Lino and enable Local Agent in Settings.");
        }
    }
}
