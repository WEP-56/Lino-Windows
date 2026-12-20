using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Lino.Windows.Engine;

// Accepts only the official Windows x64 archive for the pinned release.
internal static class PinnedSingBoxRelease
{
    private const string AssetRoot = "sing-box-1.14.7-windows-amd64/";
    private const string AssetSha256 = "61b1041bf371c8c275fca15987419110a1a4f4fae3221d89b40c6b4b84cb9924";

    // The caller must create and own the empty directory and remove it on failure.
    // The returned path is not a launch lease; ownership must remain stable through launch.
    internal static string VerifyAndExtract(string archivePath, DirectoryInfo destination)
    {
        var directory = ValidateDirectory(destination);
        if (directory.EnumerateFileSystemInfos().Any())
            throw new IOException("The extraction directory must be empty.");

        using var input = OpenVerifiedArchive(archivePath);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var executable = ExtractExact(ExecutableEntry(zip), directory, "sing-box.exe");
        ExtractExact(CompanionEntry(zip), directory, "libcronet.dll");
        return executable;
    }

    internal static FileStream OpenVerifiedArchive(string archivePath)
    {
        if (!Path.IsPathFullyQualified(archivePath) || !IsLocalPath(archivePath))
            throw new ArgumentException("An explicit local archive path is required.", nameof(archivePath));
        var archive = new FileInfo(Path.GetFullPath(archivePath));
        RejectReparsePath(archive);
        var input = File.Open(archive.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (input.Length > 40_000_000 ||
                !Convert.ToHexString(SHA256.HashData(input)).Equals(AssetSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The official pinned sing-box Windows x64 archive SHA-256 did not match.");
            input.Position = 0;
            return input;
        }
        catch { input.Dispose(); throw; }
    }

    internal static DirectoryInfo ValidateDirectory(DirectoryInfo destination)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(destination.FullName));
        if (!IsLocalPath(directory.FullName) || directory.Parent is null)
            throw new IOException("The extraction directory must be a local subdirectory.");
        RejectReparsePath(directory);
        return directory;
    }

    internal static void RejectReparsePath(FileSystemInfo item)
    {
        // Check ancestors before walking underneath them. This is not an atomic launch lease.
        var path = new Stack<string>();
        for (FileSystemInfo? part = item; part is not null; part = part switch
            { FileInfo file => file.Directory, DirectoryInfo directory => directory.Parent, _ => null })
            path.Push(part.FullName);
        foreach (string component in path)
            if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The archive and extraction paths must not traverse a reparse point.");
    }

    private static bool IsLocalPath(string path) =>
        Path.GetPathRoot(path) is { Length: 3 } root && root[1] == ':' &&
        new DriveInfo(root).DriveType == DriveType.Fixed;

    internal static ZipArchiveEntry ExecutableEntry(ZipArchive zip) => RequiredEntry(zip, "sing-box.exe", 84_000_000);
    internal static ZipArchiveEntry CompanionEntry(ZipArchive zip) => RequiredEntry(zip, "libcronet.dll", 10_500_000);

    private static ZipArchiveEntry RequiredEntry(ZipArchive zip, string name, long limit)
    {
        var entry = zip.Entries.SingleOrDefault(item => item.FullName.Equals(AssetRoot + name, StringComparison.Ordinal));
        if (entry is null || entry.Length <= 0 || entry.Length > limit)
            throw new InvalidDataException("A required file is missing or exceeds its size limit.");

        return entry;
    }

    private static string ExtractExact(ZipArchiveEntry entry, DirectoryInfo directory, string name)
    {
        // Only the hard-coded leaf names above reach this method, never archive paths.
        string path = Path.Combine(directory.FullName, name);
        using var source = entry.Open();
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        long remaining = entry.Length;
        while (remaining > 0)
        {
            int count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (count == 0)
                throw new InvalidDataException("A required file is shorter than declared.");
            output.Write(buffer, 0, count);
            remaining -= count;
        }
        if (source.ReadByte() != -1)
            throw new InvalidDataException("A required file is larger than declared.");
        return path;
    }
}
