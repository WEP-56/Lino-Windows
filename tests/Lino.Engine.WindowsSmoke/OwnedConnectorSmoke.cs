using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

// Runs only inside the pinned disposable sing-box validation.
internal static class OwnedConnectorSmoke
{
    internal static async Task VerifyWrongPeerAsync(Process expectedChild)
    {
        var other = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        other.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            var attempt = OwnedLoopbackConnection.ConnectAsync(expectedChild, port, deadline.Token);
            using var accepted = await other.AcceptTcpClientAsync(deadline.Token);
            try
            {
                using var unexpected = await attempt;
                throw new InvalidOperationException("A connected loopback peer with the wrong live owner was accepted.");
            }
            catch (IOException ex) when (ex.Message == "The loopback connection belongs to a different process.")
            {
                // The shared production connector disposed rather than returning the socket.
            }
            int bytes = await accepted.Client.ReceiveAsync(new byte[1].AsMemory(), SocketFlags.None, deadline.Token);
            if (bytes != 0 || expectedChild.HasExited)
                throw new InvalidOperationException("Expected zero traffic to the wrong owner while the pinned child is still alive.");
            Console.WriteLine("PASS the shared connector rejected a wrong live owner without sending bytes");
        }
        finally
        {
            deadline.Cancel();
            other.Stop();
        }
    }
}
