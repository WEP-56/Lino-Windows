using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Lino.Windows.Privacy;

/// <summary>Looks up only the established peer of an already connected IPv4 loopback socket.</summary>
internal static class LoopbackTcpOwner
{
    const int Inet4=2, OwnerPidConnections=4, Established=5;
    const uint InsufficientBuffer=122, MaxTableBytes=4*1024*1024;

    // Caller must retain this same socket and separately check the expected
    // child is alive and its PID matches before sending any request bytes.
    internal static int? TryGetPeerProcessId(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IPEndPoint local, peer;
        try
        {
            if (socket.AddressFamily!=AddressFamily.InterNetwork || socket.SocketType!=SocketType.Stream ||
                socket.ProtocolType!=ProtocolType.Tcp || !socket.Connected ||
                socket.LocalEndPoint is not IPEndPoint source || socket.RemoteEndPoint is not IPEndPoint destination ||
                source.AddressFamily!=AddressFamily.InterNetwork || destination.AddressFamily!=AddressFamily.InterNetwork ||
                !IPAddress.IsLoopback(source.Address) || !IPAddress.IsLoopback(destination.Address) ||
                source.Port==0 || destination.Port==0) return null;
            local=source;
            peer=destination;
        }
        catch (SocketException) { return null; }
        catch (ObjectDisposedException) { return null; }

        int localAddress=NativeAddress(local.Address), peerAddress=NativeAddress(peer.Address);
        uint capacity=0;
        if (GetExtendedTcpTable(IntPtr.Zero,ref capacity,false,Inet4,OwnerPidConnections,0)!=InsufficientBuffer ||
            capacity<sizeof(int) || capacity>MaxTableBytes) return null;
        var table=Marshal.AllocHGlobal((int)capacity);
        try
        {
            uint size=capacity;
            // Another connection may grow the table between calls. Do not
            // parse a partial snapshot or retry with unbounded allocations.
            if (GetExtendedTcpTable(table,ref size,false,Inet4,OwnerPidConnections,0)!=0 ||
                size<sizeof(int) || size>capacity) return null;
            const int rowSize=6*sizeof(int); // MIB_TCPROW_OWNER_PID: six DWORDs.
            int rows=Marshal.ReadInt32(table);
            if (rows<0 || rows>((int)size-sizeof(int))/rowSize) return null;

            int? owner=null;
            for (int i=0,row=sizeof(int);i<rows;i++,row+=rowSize)
            {
                // In the server row, local and remote are reversed relative
                // to the connected client socket passed by the caller.
                if (Marshal.ReadInt32(table,row)!=Established ||
                    Marshal.ReadInt32(table,row+4)!=peerAddress || ReadPort(table,row+8)!=peer.Port ||
                    Marshal.ReadInt32(table,row+12)!=localAddress || ReadPort(table,row+16)!=local.Port)
                    continue;
                int pid=Marshal.ReadInt32(table,row+20);
                if (pid<=0 || owner.HasValue) return null;
                owner=pid;
            }
            return owner;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    static int NativeAddress(IPAddress address)
    {
        Span<byte> bytes=stackalloc byte[4];
        address.TryWriteBytes(bytes,out _); // Caller already checked IPv4.
        return BitConverter.ToInt32(bytes);
    }

    static ushort ReadPort(IntPtr table,int offset) =>
        unchecked((ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(table,offset)));

    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    static extern uint GetExtendedTcpTable(IntPtr table,ref uint size,[MarshalAs(UnmanagedType.Bool)] bool sort,
        int family,int tableClass,uint reserved);
}
