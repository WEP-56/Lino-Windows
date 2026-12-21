using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Lino.Core.Privacy;
using Microsoft.Win32.SafeHandles;

namespace Lino.Windows.Engine;

// Handles defend the exact extracted bytes and the private leaf against normal
// write/delete opens. Ancestor checks and DLL loading are not atomic with launch.
// This is not an isolation boundary against the same Windows user or administrators.
internal sealed class PinnedSingBoxChild : IAsyncDisposable
{
    private readonly string _directory;
    private SafeFileHandle? _directoryLease;
    private PinnedSingBoxFileLease? _files;
    private BackendTlsMaterial? _tls;
    private OwnedProcessJob? _job;
    private Process? _process;
    private Task? _drain;
    private bool _enrolled;
    private int _disposed;

    private PinnedSingBoxChild(string directory) => _directory=directory;

    internal Process Process => _process ?? throw new InvalidOperationException("The pinned child has not started.");

    internal static async Task<PinnedSingBoxChild> StartAsync(string archivePath,SavedProxyProfile profile,
        int ingressPort,CancellationToken token,ManagedUpstreamCredentials? credentials=null,SavedProxyProfile? secondHop=null,ManagedProtocolRoute? protocol=null)
    {
        using var ownedCredentials=credentials;
        using var ownedProtocol=protocol;
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("The pinned sing-box release requires Windows x64.");
        token.ThrowIfCancellationRequested();
        credentials?.RequireFor(profile);
        protocol?.RequireFor(secondHop??profile,ingressPort);
        byte[]? config=null;
        var child=new PinnedSingBoxChild(CreatePrivateDirectory());
        try
        {
            var directory=new DirectoryInfo(child._directory);
            child._directoryLease=LeaseDirectory(directory.FullName);
            string executable=PinnedSingBoxRelease.VerifyAndExtract(archivePath,directory);
            child._files=PinnedSingBoxFileLease.Acquire(archivePath,directory);
            token.ThrowIfCancellationRequested();
            try {child._tls=BackendTlsMaterial.Create(profile,ingressPort,out config,credentials,secondHop,protocol);}
            finally {credentials?.Dispose();protocol?.Dispose();}
            token.ThrowIfCancellationRequested();

            var start=new ProcessStartInfo(executable)
            {
                WorkingDirectory=directory.FullName,
                UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false)
            };
            string system=Environment.SystemDirectory;
            string windows=Path.GetDirectoryName(system) ?? throw new IOException("Windows system directory is unavailable.");
            start.Environment.Clear();
            start.Environment["SystemRoot"]=windows;
            start.Environment["WINDIR"]=windows;
            start.Environment["PATH"]=system;
            start.Environment["TEMP"]=directory.FullName;
            start.Environment["TMP"]=directory.FullName;
            start.ArgumentList.Add("run");start.ArgumentList.Add("-c");start.ArgumentList.Add("stdin");

            child._job=OwnedProcessJob.Create();
            var process=System.Diagnostics.Process.Start(start) ?? throw new IOException("Could not start pinned sing-box.");
            child._process=process;
            child._drain=Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null));
            child._job.EnrollChild(process);
            child._enrolled=true;
            try {await process.StandardInput.BaseStream.WriteAsync(config.AsMemory(),token).ConfigureAwait(false);}
            finally {CryptographicOperations.ZeroMemory(config);}
            process.StandardInput.Close();
            return child;
        }
        catch(Exception startError)
        {
            try { await child.DisposeAsync().ConfigureAwait(false); }
            catch(Exception cleanupError) { throw new AggregateException(startError,cleanupError); }
            throw;
        }
        finally {if(config is not null) CryptographicOperations.ZeroMemory(config);}
    }

    internal SslClientAuthenticationOptions CreateBackendTlsOptions() =>
        (_tls??throw new ObjectDisposedException(nameof(PinnedSingBoxChild))).CreateClientOptions();

    // The caller must have verified the peer PID using OwnedLoopbackConnection.
    // This method consumes the supplied socket, on both success and failure.
    internal async Task<SslStream> OpenAuthenticatedBackendAsync(Socket ownedSocket,CancellationToken token)
    {
        SslStream? tls=null;
        NetworkStream? network=null;
        try
        {
            network=new NetworkStream(ownedSocket,ownsSocket:true);
            tls=new SslStream(network,leaveInnerStreamOpen:false);
            await tls.AuthenticateAsClientAsync(CreateBackendTlsOptions(),token).ConfigureAwait(false);
            if(!tls.IsAuthenticated || !tls.IsEncrypted || !tls.IsMutuallyAuthenticated)
                throw new AuthenticationException("The managed backend did not establish mutually authenticated TLS.");
            return tls;
        }
        catch
        {
            if(tls is not null) tls.Dispose();
            else if(network is not null) network.Dispose();
            else ownedSocket.Dispose();
            throw;
        }
    }

    internal async Task VerifyBackendTlsAsync(Socket ownedSocket,CancellationToken token)
    {
        using var verified=await OpenAuthenticatedBackendAsync(ownedSocket,token).ConfigureAwait(false);
    }

    // Denied-frontend quarantine: stop the Job without disposing the process
    // identity/leases still owned by the retained frontend scope.
    internal void StopJob()=>_job?.Dispose();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed,1)!=0) return;
        _job?.Dispose();
        try
        {
            if (_process is { } process)
            {
                if (!_enrolled && !process.HasExited) process.Kill();
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch(TimeoutException)
                {
                    if (!process.HasExited) process.Kill();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    throw;
                }
                if (_drain is { } drain)
                    await drain.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        finally
        {
            _process?.Dispose();
            _tls?.Dispose();
            _files?.Dispose();
            _directoryLease?.Dispose();
            await DeletePrivateDirectoryAsync(_directory).ConfigureAwait(false);
        }
    }

    private static string CreatePrivateDirectory()
    {
        var local=PinnedSingBoxRelease.ValidateDirectory(
            new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        if (!new DriveInfo(local.Root.FullName).DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new IOException("The private sing-box directory requires local NTFS permissions.");
        string app=Path.Combine(local.FullName,"LinoBrowser");
        PinnedSingBoxRelease.ValidateDirectory(Directory.CreateDirectory(app));
        string path=Path.Combine(app,"ProxyScratch-"+Guid.NewGuid().ToString("N"));
        using var identity=WindowsIdentity.GetCurrent();
        var sid=identity.User ?? throw new IOException("Windows user SID is unavailable.");
        var descriptor=new RawSecurityDescriptor($"O:{sid}D:P(A;OICI;FA;;;{sid})(A;OICI;FA;;;SY)");
        var bytes=new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes,0);
        var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try
        {
            var attributes=new SecurityAttributes
            {
                Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=pin.AddrOfPinnedObject()
            };
            if (!CreateDirectoryW(path,ref attributes))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not create the private sing-box directory.");
        }
        finally { pin.Free(); }
        return path;
    }

    private static SafeFileHandle LeaseDirectory(string path)
    {
        const uint readAttributes=0x80, shareReadWrite=3, openExisting=3;
        const uint backupSemantics=0x02000000, openReparsePoint=0x00200000;
        var handle=CreateFileW(path,readAttributes,shareReadWrite,IntPtr.Zero,openExisting,
            backupSemantics|openReparsePoint,IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error=Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error,"Could not lease the private sing-box directory.");
        }
        try
        {
            if (!GetFileInformationByHandleEx(handle,9,out var info,8))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not check the leased sing-box directory.");
            if ((info.Attributes&FileAttributes.Directory)==0 || (info.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("The sing-box directory lease must refer to a plain directory.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static async Task DeletePrivateDirectoryAsync(string path)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                var directory=PinnedSingBoxRelease.ValidateDirectory(new DirectoryInfo(path));
                File.Delete(Path.Combine(directory.FullName,"sing-box.exe"));
                File.Delete(Path.Combine(directory.FullName,"libcronet.dll"));
                directory.Delete();
                return;
            }
            catch(DirectoryNotFoundException) { return; }
            catch(Exception error) when (attempt<19 && error is (IOException or UnauthorizedAccessException))
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public FileAttributes Attributes;
        public uint Tag;
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path,ref SecurityAttributes attributes);

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr attributes,
        uint disposition,uint flags,IntPtr template);

    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int infoClass,
        out AttributeTag info,uint size);
}
