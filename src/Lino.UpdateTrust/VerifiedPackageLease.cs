namespace Lino.UpdateTrust;

/// <summary>
/// Owns the read-only handle that was verified. On Windows, sharing allows readers but refuses writes
/// and deletion of this open file. Do not translate the result into permission to reopen a pathname
/// after disposing the lease. This type never calls the installer.
/// </summary>
public sealed class VerifiedPackageLease : IDisposable
{
    private readonly FileStream file;
    private VerifiedPackageLease(FileStream file, VerifiedRelease release)
    {
        this.file = file;
        Release = release;
    }

    public VerifiedRelease Release { get; }
    public Stream Bytes => file;

    /// <summary>The path is supplied by trusted staging, never expanded from release metadata.</summary>
    public static async Task<(ReleaseCheck Check, VerifiedPackageLease? Lease)> OpenAsync(
        string publisherSha256, string runtime, Version installedVersion, ReadOnlyMemory<byte> cms,
        string stagedPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReleaseTrust.IsConfigured(publisherSha256, runtime, installedVersion))
            return (ReleaseCheck.InvalidPolicy, null);
        FileStream? stream = new(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            var (check, release) = await ReleaseTrust.VerifyContentAsync(publisherSha256, runtime, installedVersion,
                cms, Path.GetFileName(stagedPath), stream, cancellationToken).ConfigureAwait(false);
            if (release is null) return (check, null);
            stream.Position = 0;
            var lease = new VerifiedPackageLease(stream, release);
            stream = null;
            return (check, lease);
        }
        finally { stream?.Dispose(); }
    }

    public void Dispose() => file.Dispose();
}
