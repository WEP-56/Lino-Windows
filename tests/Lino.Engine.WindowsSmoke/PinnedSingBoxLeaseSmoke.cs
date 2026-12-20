using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

internal static class PinnedSingBoxLeaseSmoke
{
    private const int SharingViolation = 32;

    // Call after verified extraction, before starting any process. No writes
    // occur even if the contrary write-open is mistakenly permitted.
    internal static void Run(string archivePath, DirectoryInfo destination)
    {
        string exe = Path.Combine(destination.FullName, "sing-box.exe");
        string dll = Path.Combine(destination.FullName, "libcronet.dll");
        using (PinnedSingBoxFileLease.Acquire(archivePath, destination))
        {
            RequireWriteDenied(exe);
            RequireWriteDenied(dll);
            AssertDeleteAccess(exe, shouldDeny: true);
            AssertDeleteAccess(dll, shouldDeny: true);
        }

        // Positive controls: the same ordinary opens succeed after the lease
        // closes, ruling out directory/file permissions as the reason for denial.
        using (OpenForWrite(exe)) { }
        using (OpenForWrite(dll)) { }
        AssertDeleteAccess(exe, shouldDeny: false);
        AssertDeleteAccess(dll, shouldDeny: false);
        Console.WriteLine("PASS pinned executable and companion bytes matched the official archive and resisted write and delete handles while leased");
    }

    private static FileStream OpenForWrite(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

    private static void RequireWriteDenied(string path)
    {
        try
        {
            using var opened = OpenForWrite(path);
            throw new InvalidOperationException("The pinned file accepted a writer during its lease.");
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == SharingViolation) { }
    }

    private static void AssertDeleteAccess(string path, bool shouldDeny)
    {
        const uint deleteAccess = 0x10000, shareAll = 7, openExisting = 3;
        // Test ordinary DELETE access without a disposition or delete-on-close.
        using var handle = CreateFileW(path, deleteAccess, shareAll, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        int error = Marshal.GetLastPInvokeError();
        if (shouldDeny ? !handle.IsInvalid || error != SharingViolation : handle.IsInvalid)
            throw new InvalidOperationException($"Unexpected leased file delete-access result (error {error}).");
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
}
