using System.IO;
using System.IO.Compression;

namespace Lino.Windows.Engine;

// Pins only the bytes of the two verified open files, not the parent directory
// namespace or Windows loader/DLL search. Do not treat a path as launch-safe
// solely because this lease is open.
internal sealed class PinnedSingBoxFileLease : IDisposable
{
    private readonly FileStream _executable;
    private readonly FileStream _companion;

    private PinnedSingBoxFileLease(FileStream executable, FileStream companion)
    {
        _executable = executable;
        _companion = companion;
    }

    internal static PinnedSingBoxFileLease Acquire(string archivePath, DirectoryInfo destination)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var directory = PinnedSingBoxRelease.ValidateDirectory(destination);
        using var archive = PinnedSingBoxRelease.OpenVerifiedArchive(archivePath);
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);

        var executable = OpenLeaf(directory, "sing-box.exe");
        try
        {
            var companion = OpenLeaf(directory, "libcronet.dll");
            try
            {
                MatchBytes(executable, PinnedSingBoxRelease.ExecutableEntry(zip));
                MatchBytes(companion, PinnedSingBoxRelease.CompanionEntry(zip));
                return new PinnedSingBoxFileLease(executable, companion);
            }
            catch { companion.Dispose(); throw; }
        }
        catch { executable.Dispose(); throw; }
    }

    private static FileStream OpenLeaf(DirectoryInfo directory, string name)
    {
        var leaf = new FileInfo(Path.Combine(directory.FullName, name));
        PinnedSingBoxRelease.RejectReparsePath(leaf);
        return File.Open(leaf.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static void MatchBytes(FileStream actual, ZipArchiveEntry entry)
    {
        if (actual.Length != entry.Length)
            throw new InvalidDataException("An extracted pinned sing-box file has a different size than the release.");
        using var expected = entry.Open();
        var expectedBlock = new byte[64 * 1024];
        var actualBlock = new byte[expectedBlock.Length];
        long remaining = entry.Length;
        while (remaining > 0)
        {
            int count = (int)Math.Min(expectedBlock.Length, remaining);
            expected.ReadExactly(expectedBlock.AsSpan(0, count));
            actual.ReadExactly(actualBlock.AsSpan(0, count));
            if (!expectedBlock.AsSpan(0, count).SequenceEqual(actualBlock.AsSpan(0, count)))
                throw new InvalidDataException("An extracted pinned sing-box file differs from the verified release.");
            remaining -= count;
        }
        if (expected.ReadByte() != -1 || actual.ReadByte() != -1)
            throw new InvalidDataException("An extracted pinned sing-box file has unexpected trailing bytes.");
    }

    public void Dispose()
    {
        _companion.Dispose();
        _executable.Dispose();
    }
}
