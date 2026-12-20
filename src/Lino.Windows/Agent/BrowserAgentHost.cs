using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace Lino.Windows.Agent;

// Construct only after opt-in. Opening the pipe synchronously makes startup/ACL errors visible.
public sealed class BrowserAgentHost : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly NamedPipeServerStream pipe;
    readonly Task loop;
    internal bool IsListening => !stop.IsCancellationRequested && !loop.IsCompleted;
    public BrowserAgentHost(Dispatcher dispatcher, Func<IReadOnlyList<AgentSpace>> readSpaces,
        Func<AgentFocusRequest, Action<bool>?>? prepareFocus = null)
        : this(dispatcher,request =>
        {
            if (!AgentContract.IsFocusRequest(request)) return (AgentContract.Query(request, readSpaces()), null);
            return (AgentContract.PrepareFocus(request, prepareFocus, out var complete),complete);
        })
    { }

    internal BrowserAgentHost(Dispatcher dispatcher,Func<JsonObject,(JsonObject Reply,Action<bool>? Complete)> dispatch)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("No Windows user SID.");
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(user);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        pipe = NamedPipeServerStreamAcl.Create(AgentContract.PipeName(user), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 8192, acl);
        loop = Serve(dispatcher, dispatch, stop.Token);
    }

    async Task Serve(Dispatcher dispatcher, Func<JsonObject,(JsonObject Reply,Action<bool>? Complete)> dispatch,
        CancellationToken stopToken)
    {
        try {
            while (!stopToken.IsCancellationRequested) {
                await pipe.WaitForConnectionAsync(stopToken).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                Action<bool>? finish = null;
                bool replied = false;
                try {
                    var request = await AgentContract.ReadAsync(pipe, AgentContract.RequestLimit, deadline.Token).ConfigureAwait(false);
                    var (reply, complete) = await dispatcher.InvokeAsync(() => dispatch(request),
                        DispatcherPriority.Background, deadline.Token).Task.ConfigureAwait(false);
                    finish = complete;
                    await AgentContract.WriteAsync(pipe, reply, AgentContract.ReplyLimit, deadline.Token).ConfigureAwait(false);
                    // DisconnectNamedPipe can discard buffered reply bytes. Keep the pipe
                    // open until the one-request client closes, within the existing deadline.
                    replied = await pipe.ReadAsync(new byte[1].AsMemory(), deadline.Token).ConfigureAwait(false) == 0;
                } catch (Exception e) when (e is IOException or JsonException or InvalidDataException or OperationCanceledException) {
                    // Malformed/disconnected/timed-out clients do not terminate the endpoint.
                } finally {
                    if (finish is { } complete)
                        _ = dispatcher.InvokeAsync(() => complete(replied && !stopToken.IsCancellationRequested), DispatcherPriority.Background);
                    // An EOF can leave a broken (not connected) instance; reset it too.
                    if (!stopToken.IsCancellationRequested) pipe.Disconnect();
                }
            }
        } catch (Exception e) when (stopToken.IsCancellationRequested && e is OperationCanceledException or ObjectDisposedException or IOException) { }

    }

    public void Dispose()
    {
        stop.Cancel();
        pipe.Dispose();
        _ = loop.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
