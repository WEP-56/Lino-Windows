using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lino.UpdateTrust;

public enum ReleaseCheck
{
    Verified, InvalidPolicy, InvalidSignature, UnauthorizedSigner, InvalidManifest,
    WrongTarget, NotAnUpgrade, WrongPackageName, PackageSizeMismatch, PackageDigestMismatch
}

public sealed record VerifiedRelease(string PackageId, string Runtime, Version Version, string FileName,
    long Size, string Sha256);

/// <summary>Verifies local bytes only. It never downloads, stages, or applies an update.</summary>
public static class ReleaseTrust
{
    public const string PackageId = "LinoBrowser.Windows";
    public const int MaxEnvelopeBytes = 64 * 1024;
    private const int MaxManifestBytes = 4096;
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record Manifest(int Schema, string PackageId, string Runtime, string Version,
        string FileName, long Size, string Sha256);

    /// <param name="publisherSha256">SHA-256 of the exact trusted certificate DER, from app policy, never the candidate/feed.</param>
    /// <param name="runtime">Trusted installed Windows RID (also the package's Velopack channel).</param>
    /// <param name="installedVersion">Trusted version from the running installation.</param>
    /// <param name="cms">Attached CMS envelope, bounded by the caller while reading it.</param>
    /// <param name="packageName">File basename as supplied by the trusted staging layer.</param>
    /// <param name="package">Readable, seekable handle at position zero; caller owns the handle and staging lifecycle.</param>
    /// <param name="cancellationToken">Cancellation propagates to the caller. So do I/O failures; neither is acceptance.</param>
    public static async Task<ReleaseCheck> VerifyAsync(string publisherSha256, string runtime, Version installedVersion,
        ReadOnlyMemory<byte> cms, string packageName, Stream package, CancellationToken cancellationToken = default) =>
        (await VerifyContentAsync(publisherSha256, runtime, installedVersion, cms, packageName, package,
            cancellationToken).ConfigureAwait(false)).Check;

    internal static bool IsConfigured(string publisherSha256, string runtime, Version installedVersion) =>
        IsWindowsRuntime(runtime) && publisherSha256.Length == 64 && publisherSha256.All(Uri.IsHexDigit) &&
        installedVersion.Build >= 0 && installedVersion.Revision <= 0;

    internal static async Task<(ReleaseCheck Check, VerifiedRelease? Release)> VerifyContentAsync(
        string publisherSha256, string runtime, Version installedVersion, ReadOnlyMemory<byte> cms,
        string packageName, Stream package, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsConfigured(publisherSha256, runtime, installedVersion)) return (ReleaseCheck.InvalidPolicy, null);
        var pinned = Convert.FromHexString(publisherSha256);
        if (cms.Length is 0 or > MaxEnvelopeBytes) return (ReleaseCheck.InvalidSignature, null);

        var envelope = new SignedCms();
        try
        {
            envelope.Decode(cms.Span);
            if (envelope.SignerInfos.Count != 1 || envelope.ContentInfo.ContentType.Value != "1.2.840.113549.1.7.1")
                return (ReleaseCheck.InvalidSignature, null);
            var signer = envelope.SignerInfos[0];
            if (signer.SignerIdentifier.Type is not (SubjectIdentifierType.IssuerAndSerialNumber or SubjectIdentifierType.SubjectKeyIdentifier)
                || signer.DigestAlgorithm.Value != "2.16.840.1.101.3.4.2.1" || signer.CounterSignerInfos.Count != 0)
                return (ReleaseCheck.InvalidSignature, null);
            using var certificate = signer.Certificate;
            if (certificate == null ||
                !CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), pinned))
                return (ReleaseCheck.UnauthorizedSigner, null);
            // An explicit exact-certificate pin is the trust anchor, not an OS trust-store lookup.
            envelope.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException) { return (ReleaseCheck.InvalidSignature, null); }

        Manifest? manifest;
        var content = envelope.ContentInfo.Content;
        if (content.Length is 0 or > MaxManifestBytes) return (ReleaseCheck.InvalidManifest, null);
        try { manifest = JsonSerializer.Deserialize<Manifest>(content, ManifestJson); }
        catch (JsonException) { return (ReleaseCheck.InvalidManifest, null); }

        if (manifest == null || manifest.Schema != 1 || !Version.TryParse(manifest.Version, out var candidate) ||
            candidate.Build < 0 || candidate.Revision != -1 || candidate.ToString(3) != manifest.Version ||
            !Sha256Hex(manifest.Sha256, out var expectedHash) || manifest.Size is <= 0 or > MaxPackageBytes)
            return (ReleaseCheck.InvalidManifest, null);
        if (manifest.PackageId != PackageId || manifest.Runtime != runtime) return (ReleaseCheck.WrongTarget, null);
        if (candidate <= new Version(installedVersion.Major, installedVersion.Minor, installedVersion.Build))
            return (ReleaseCheck.NotAnUpgrade, null);

        var expectedName = $"{PackageId}-{candidate}-{runtime}-full.nupkg";
        if (manifest.FileName != expectedName || packageName != expectedName) return (ReleaseCheck.WrongPackageName, null);
        if (!package.CanRead || !package.CanSeek || package.Position != 0 || package.Length != manifest.Size)
            return (ReleaseCheck.PackageSizeMismatch, null);

        // Hash exactly the authenticated length without allocating for the complete update package.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        for (long remaining = manifest.Size; remaining > 0;)
        {
            int count = await package.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)),
                cancellationToken).ConfigureAwait(false);
            if (count == 0) return (ReleaseCheck.PackageSizeMismatch, null);
            hash.AppendData(buffer.AsSpan(0, count));
            remaining -= count;
        }
        if (await package.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
            return (ReleaseCheck.PackageSizeMismatch, null);
        if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), expectedHash))
            return (ReleaseCheck.PackageDigestMismatch, null);
        return (ReleaseCheck.Verified, new(PackageId, runtime, candidate, expectedName,
            manifest.Size, Convert.ToHexString(expectedHash)));
    }

    private static bool IsWindowsRuntime(string runtime) => runtime is "win-x64" or "win-arm64";

    private static bool Sha256Hex(string text, out byte[] bytes)
    {
        bytes = [];
        if (text.Length != 64 || !text.All(Uri.IsHexDigit)) return false;
        bytes = Convert.FromHexString(text);
        return true;
    }
}
