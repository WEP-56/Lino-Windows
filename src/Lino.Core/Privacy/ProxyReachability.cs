using System.Diagnostics;
using System.Net.Sockets;

namespace Lino.Core.Privacy;

public enum ProxyReachabilityStatus { Reachable, Unreachable, TimedOut, Cancelled }

public readonly record struct ProxyReachabilityResult(ProxyReachabilityStatus Status, long ElapsedMilliseconds);

/// <summary>Checks only whether the configured endpoint accepts a TCP connection.</summary>
public static class ProxyReachability
{
    public static async Task<ProxyReachabilityResult> CheckAsync(string endpoint, CancellationToken cancellationToken)
    {
        var target = new Uri(ProxyEndpoint.Normalize(endpoint));
        if (cancellationToken.IsCancellationRequested)
            return new(ProxyReachabilityStatus.Cancelled, 0);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var started = Stopwatch.GetTimestamp();
        var status = ProxyReachabilityStatus.Reachable;
        try {
            using var connection = new TcpClient();
            // Only open a connection to the selected host and port. No data or
            // credentials are sent; neither HTTP nor TLS success is implied.
            await connection.ConnectAsync(target.IdnHost.Trim('[', ']'), target.Port, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) {
            status = cancellationToken.IsCancellationRequested ? ProxyReachabilityStatus.Cancelled : ProxyReachabilityStatus.TimedOut;
        }
        catch (SocketException) {
            status = ProxyReachabilityStatus.Unreachable;
        }

        if (cancellationToken.IsCancellationRequested) status = ProxyReachabilityStatus.Cancelled;
        return new(status, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
