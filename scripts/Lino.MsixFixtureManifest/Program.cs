using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: Lino.MsixFixtureManifest <disposable self-contained Windows publish directory>");
    return 2;
}

try
{
    var root = Path.GetFullPath(args[0]);
    string InPublish(string relative) => Path.Combine(root, relative);

    var architecture = ReadMachine(InPublish("LinoBrowser.exe"), Subsystem.WindowsGui) switch
    {
        Machine.Amd64 => "x64",
        Machine.Arm64 => "arm64",
        _ => throw new InvalidDataException("The fixture only accepts Windows x64 or arm64 publish output.")
    };
    var nativeMachine = architecture == "x64" ? Machine.Amd64 : Machine.Arm64;
    foreach (var name in new[] { "WebView2Loader.dll", "hostfxr.dll", "hostpolicy.dll", "coreclr.dll" })
        if (ReadMachine(InPublish(name)) != nativeMachine)
            throw new InvalidDataException($"{name} does not match the browser's architecture.");

    var assembly = AssemblyName.GetAssemblyName(InPublish("LinoBrowser.dll"));
    if (assembly.Name != "LinoBrowser" || assembly.Version is not { } version ||
        version.Major >= 65535 || version.Minor > 65535 || version.Build is < 0 or > 65535 || version.Revision > 0)
        throw new InvalidDataException("Expected a LinoBrowser assembly with a three-part release version.");
    // Test-only, monotone mapping; keep a nonzero package major even while the app is 0.x.
    var packageVersion = new Version(version.Major + 1, version.Minor, version.Build, 0).ToString();

    using var config = JsonDocument.Parse(File.ReadAllBytes(InPublish("LinoBrowser.runtimeconfig.json")));
    var frameworks = config.RootElement.GetProperty("runtimeOptions").GetProperty("includedFrameworks")
        .EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToArray();
    if (!frameworks.Contains("Microsoft.NETCore.App") || !frameworks.Contains("Microsoft.WindowsDesktop.App"))
        throw new InvalidDataException("Expected the self-contained .NET/WPF runtime in the fixture publish.");
    using var deps = JsonDocument.Parse(File.ReadAllBytes(InPublish("LinoBrowser.deps.json")));
    var target = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString();
    if (target is null || !target.EndsWith($"/win-{architecture}", StringComparison.Ordinal))
        throw new InvalidDataException("Publish runtime identifier does not match the browser's architecture.");

    const string Logo = "FixtureLogo.png", Square150 = "FixtureSquare150.png", Square44 = "FixtureSquare44.png";
    foreach (var (name, size) in new[] { (Logo, 50), (Square150, 150), (Square44, 44) })
        CheckPng(Path.Combine(root, "MsixFixtureAssets", name), size);

    XNamespace package = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    XNamespace desktop = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
    XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
    XNamespace restricted = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
    const string Display = "Lino Browser (disposable MSIX fixture)";
    var manifest = new XElement(package + "Package",
        new XAttribute(XNamespace.Xmlns + "uap", uap), new XAttribute(XNamespace.Xmlns + "uap10", desktop),
        new XAttribute(XNamespace.Xmlns + "rescap", restricted), new XAttribute("IgnorableNamespaces", "uap uap10 rescap"),
        new XElement(package + "Identity", new XAttribute("Name", "LinoBrowser.DisposableFixture"),
            new XAttribute("Publisher", "CN=Lino Browser Disposable Fixture"),
            new XAttribute("ProcessorArchitecture", architecture), new XAttribute("Version", packageVersion)),
        new XElement(package + "Properties", new XElement(package + "DisplayName", Display),
            new XElement(package + "PublisherDisplayName", "Disposable fixture only"),
            new XElement(package + "Description", Display), new XElement(package + "Logo", "MsixFixtureAssets\\" + Logo)),
        new XElement(package + "Dependencies", new XElement(package + "TargetDeviceFamily",
            new XAttribute("Name", "Windows.Desktop"), new XAttribute("MinVersion", "10.0.22000.0"),
            new XAttribute("MaxVersionTested", "10.0.22000.0"))),
        new XElement(package + "Resources", new XElement(package + "Resource", new XAttribute("Language", "en-us"))),
        new XElement(package + "Applications", new XElement(package + "Application",
            new XAttribute("Id", "Fixture"), new XAttribute("Executable", "LinoBrowser.exe"),
            new XAttribute(desktop + "RuntimeBehavior", "packagedClassicApp"),
            new XAttribute(desktop + "TrustLevel", "mediumIL"),
            new XElement(uap + "VisualElements", new XAttribute("DisplayName", Display),
                new XAttribute("Description", Display), new XAttribute("BackgroundColor", "transparent"),
                new XAttribute("Square150x150Logo", "MsixFixtureAssets\\" + Square150),
                new XAttribute("Square44x44Logo", "MsixFixtureAssets\\" + Square44)))),
        new XElement(package + "Capabilities", new XElement(restricted + "Capability", new XAttribute("Name", "runFullTrust"))));
    using var writer = XmlWriter.Create(Console.OpenStandardOutput(), new XmlWriterSettings
    {
        Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n"
    });
    new XDocument(manifest).Save(writer);
    return 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException or
    JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
{
    Console.Error.WriteLine("Invalid fixture publish: " + e.Message);
    return 1;
}

static Machine ReadMachine(string path, Subsystem? requiredSubsystem = null)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    if (pe.PEHeaders.PEHeader is not { } header || requiredSubsystem is { } expected && header.Subsystem != expected)
        throw new InvalidDataException($"Invalid Windows PE image or subsystem: {Path.GetFileName(path)}.");
    return pe.PEHeaders.CoffHeader.Machine;
}

static void CheckPng(string path, int size)
{
    using var stream = File.OpenRead(path);
    Span<byte> header = stackalloc byte[24];
    stream.ReadExactly(header);
    if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
        BinaryPrimitives.ReadUInt32BigEndian(header[8..12]) != 13 || !header[12..16].SequenceEqual("IHDR"u8) ||
        BinaryPrimitives.ReadInt32BigEndian(header[16..20]) != size ||
        BinaryPrimitives.ReadInt32BigEndian(header[20..24]) != size)
        throw new InvalidDataException($"{Path.GetFileName(path)} must be a {size}×{size} PNG.");
}
