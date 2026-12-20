using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Lino.UpdateTrust;
using Velopack;

const string runtime = "win-x64";
const string fileName = "LinoBrowser.Windows-0.2.0-win-x64-full.nupkg";
var installed = new Version("0.1.1.0");
var file = Encoding.UTF8.GetBytes("synthetic package bytes");
using var trustedKey = RSA.Create(2048);
using var otherKey = RSA.Create(2048);
using var trustedCert = FixtureCertificate(trustedKey);
using var otherCert = FixtureCertificate(otherKey);
string pin = Convert.ToHexString(trustedCert.GetCertHash(HashAlgorithmName.SHA256));
string digest = Convert.ToHexString(SHA256.HashData(file));

byte[] Manifest(string version = "0.2.0", string rid = runtime, string id = ReleaseTrust.PackageId,
    string name = fileName, long? size = null, string? sha256 = null) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1, packageId = id, runtime = rid, version, fileName = name,
        size = size ?? file.Length, sha256 = sha256 ?? digest
    });

byte[] Sign(byte[] content, X509Certificate2? cert = null, bool detached = false, bool twoSignatures = false)
{
    var cms = new SignedCms(new ContentInfo(content), detached);
    cms.ComputeSignature(Signer(cert ?? trustedCert));
    if (twoSignatures) cms.ComputeSignature(Signer(otherCert));
    return cms.Encode();
}

int checks = 0;
async Task Check(string name, byte[] cms, ReleaseCheck expected, byte[]? bytes = null, string source = fileName,
    string? trustedPin = null, string installedRuntime = runtime, Version? current = null)
{
    using var stream = new MemoryStream(bytes ?? file);
    var result = await ReleaseTrust.VerifyAsync(trustedPin ?? pin, installedRuntime, current ?? installed, cms, source, stream);
    if (result != expected) throw new InvalidOperationException($"{name}: expected {expected}, got {result}");
    checks++;
}

var manifest = Manifest();
var valid = Sign(manifest);
var tweaked = valid.ToArray();
int manifestAt = tweaked.AsSpan().IndexOf(manifest);
if (manifestAt < 0) throw new InvalidOperationException("Could not locate attached fixture manifest.");
tweaked[manifestAt + 2] ^= 1;
var different = file.ToArray();
different[^1] ^= 1;
await Check("authenticated upgrade", valid, ReleaseCheck.Verified);
await Check("unauthorized signer (same subject)", Sign(manifest, otherCert), ReleaseCheck.UnauthorizedSigner);
await Check("changed signed bytes", tweaked, ReleaseCheck.InvalidSignature);
await Check("unsigned JSON is not a release envelope", manifest, ReleaseCheck.InvalidSignature);
await Check("any signer apart from the single pin", Sign(manifest, twoSignatures: true), ReleaseCheck.InvalidSignature);
await Check("no cryptographic pin configured", valid, ReleaseCheck.InvalidPolicy, trustedPin: "");
await Check("larger envelope", new byte[ReleaseTrust.MaxEnvelopeBytes + 1], ReleaseCheck.InvalidSignature);
await Check("oversized signed manifest", Sign(Encoding.UTF8.GetBytes(new string(' ', 4097))), ReleaseCheck.InvalidManifest);
var detachedResult = await ReleaseTrust.VerifyAsync(pin, runtime, installed, Sign(manifest, detached: true),
    fileName, new MemoryStream(file));
if (detachedResult == ReleaseCheck.Verified) throw new InvalidOperationException("Detached CMS must not verify without supplied content.");
checks++;
await Check("wrong version (downgrade)", Sign(Manifest(version: "0.1.0")), ReleaseCheck.NotAnUpgrade);
await Check("equal version (assembly revision zero)", valid, ReleaseCheck.NotAnUpgrade, current: new Version("0.2.0.0"));
await Check("prerelease is not supported", Sign(Manifest(version: "0.2.0-rc.1")), ReleaseCheck.InvalidManifest);
await Check("wrong application", Sign(Manifest(id: "Different.App")), ReleaseCheck.WrongTarget);
await Check("wrong platform", Sign(Manifest(rid: "win-arm64")), ReleaseCheck.WrongTarget);
await Check("wrong package name", valid, ReleaseCheck.WrongPackageName, source: "different.nupkg");
await Check("signed path is not a basename", Sign(Manifest(name: "../" + fileName)), ReleaseCheck.WrongPackageName);
await Check("delta excluded", Sign(Manifest(name: fileName.Replace("-full.", "-delta."))), ReleaseCheck.WrongPackageName);
await Check("different same-size bytes", valid, ReleaseCheck.PackageDigestMismatch, different);
await Check("truncated bytes", valid, ReleaseCheck.PackageSizeMismatch, file[..^1]);
await Check("extra bytes", valid, ReleaseCheck.PackageSizeMismatch, [..file, 0x42]);
await Check("wrong digest syntax", Sign(Manifest(sha256: "not-sha256")), ReleaseCheck.InvalidManifest);
await Check("unbounded signed package size rejected", Sign(Manifest(size: long.MaxValue)), ReleaseCheck.InvalidManifest);
await Check("duplicate JSON field", Sign(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest).Insert(1, "\"schema\":1,"))), ReleaseCheck.InvalidManifest);
await Check("unexpected JSON field", Sign(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest).Insert(1, "\"extra\":0,"))), ReleaseCheck.InvalidManifest);
await Check("required fields missing", Sign("{\"schema\":1}"u8.ToArray()), ReleaseCheck.InvalidManifest);

using (var workspace = new FixtureDirectory())
{
    var staged = Path.Combine(workspace.Path, fileName);
    File.WriteAllBytes(staged, file);
    var ready = await VerifiedPackageLease.OpenAsync(pin, runtime, installed, valid, staged);
    using (var lease = ready.Lease ?? throw new InvalidOperationException("Verified handle was not retained."))
    {
        if (ready.Check != ReleaseCheck.Verified || lease.Release.Version.ToString() != "0.2.0" ||
            lease.Release.Sha256 != digest || lease.Bytes.CanWrite || lease.Bytes.Position != 0)
            throw new InvalidOperationException("Lease did not bind the checked metadata to its read-only handle.");
        using var copy = new MemoryStream();
        await lease.Bytes.CopyToAsync(copy);
        if (!file.AsSpan().SequenceEqual(copy.ToArray())) throw new InvalidOperationException("Handle read the wrong bytes.");
        checks++;
        if (OperatingSystem.IsWindows())
        {
            ExpectSharingViolation(() => { using var _ = File.Open(staged, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); });
            ExpectSharingViolation(() => File.Move(staged, staged + ".moved"));
            checks += 2;
        }
    }
    File.WriteAllBytes(staged, different);
    var substituted = await VerifiedPackageLease.OpenAsync(pin, runtime, installed, valid, staged);
    if (substituted is not (ReleaseCheck.PackageDigestMismatch, null)) throw new InvalidOperationException("Replacement passed.");
    checks++;
    var noPolicy = await VerifiedPackageLease.OpenAsync("", runtime, installed, valid, staged + ".missing");
    if (noPolicy is not (ReleaseCheck.InvalidPolicy, null)) throw new InvalidOperationException("No-policy run accessed staging.");
    checks++;
}

if (args.Length != 0)
{
    if (args.Length != 2) throw new ArgumentException("Pass exactly two local Velopack full packages: older newer.");
    var oldAsset = await VelopackAsset.FromNupkgGenerateChecksumAsync(args[0]);
    var newAsset = await VelopackAsset.FromNupkgGenerateChecksumAsync(args[1]);
    if (oldAsset.PackageId != ReleaseTrust.PackageId || newAsset.PackageId != oldAsset.PackageId ||
        oldAsset.Type != VelopackAssetType.Full || newAsset.Type != VelopackAssetType.Full ||
        string.Equals(oldAsset.SHA256, newAsset.SHA256, StringComparison.Ordinal) ||
        !Version.TryParse(oldAsset.Version.ToString(), out var oldVersion))
        throw new InvalidOperationException("Expected different real Lino full packages.");
    byte[] AssetManifest(VelopackAsset asset) => Manifest(version: asset.Version.ToString(), name: asset.FileName,
        id: asset.PackageId, size: asset.Size, sha256: asset.SHA256);
    var signedNew = Sign(AssetManifest(newAsset));
    var up = await VerifiedPackageLease.OpenAsync(pin, runtime, oldVersion, signedNew, args[1]);
    using (var lease = up.Lease ?? throw new InvalidOperationException($"Real full upgrade fixture rejected ({up.Check})."))
    {
        var assetWhileLeased = VelopackAsset.FromNupkgNoChecksum(args[1]);
        if (lease.Release.Version.ToString() != assetWhileLeased.Version.ToString() ||
            lease.Release.PackageId != assetWhileLeased.PackageId ||
            lease.Release.FileName != assetWhileLeased.FileName ||
            lease.Release.Size != newAsset.Size || lease.Release.Sha256 != newAsset.SHA256 ||
            assetWhileLeased.Type != VelopackAssetType.Full)
            throw new InvalidOperationException("Authenticated descriptor did not match Velopack's selected asset.");
        var down = await VerifiedPackageLease.OpenAsync(pin, runtime, lease.Release.Version,
            Sign(AssetManifest(oldAsset)), args[0]);
        if (down is not (ReleaseCheck.NotAnUpgrade, null)) throw new InvalidOperationException("Signed old update was not rejected.");
    }
    Console.WriteLine($"Velopack full-package fixture: {oldAsset.Version} → {newAsset.Version} accepted; reverse rejected. Neither package was installed.");
    checks += 2;
}

Console.WriteLine($"{checks} offline signed update trust checks passed. No installer or feed was invoked.");

static void ExpectSharingViolation(Action attempt)
{
    try { attempt(); }
    catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { return; }
    throw new InvalidOperationException("Windows file sharing did not prevent replacement of the verified package.");
}

static CmsSigner Signer(X509Certificate2 cert) => new(cert)
{
    IncludeOption = X509IncludeOption.EndCertOnly,
    DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1")
};

static X509Certificate2 FixtureCertificate(RSA key)
{
    var request = new CertificateRequest("CN=Lino Test Only", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
}


sealed class FixtureDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("lino-package-lease-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
