"""Exercise the offline manifest tool against two actual x64 Lino publish trees."""
import argparse
import json
import shutil
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path


def image(size):
    def chunk(kind, data):
        return (struct.pack(">I", len(data)) + kind + data +
                struct.pack(">I", zlib.crc32(kind + data)))
    return (b"\x89PNG\r\n\x1a\n" +
            chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress((b"\0" + b"\x32\x89\xb2" * size) * size)) +
            chunk(b"IEND", b""))


parser = argparse.ArgumentParser()
parser.add_argument("tool", type=Path, help="Built Lino.MsixFixtureManifest.dll")
parser.add_argument("older_publish", type=Path, help="Self-contained win-x64 Lino 0.1.1")
parser.add_argument("newer_publish", type=Path, help="Self-contained win-x64 Lino 0.1.2")
parser.add_argument("--dotnet", default="dotnet")
args = parser.parse_args()
ns = {"p": "http://schemas.microsoft.com/appx/manifest/foundation/windows10",
      "u": "http://schemas.microsoft.com/appx/manifest/uap/windows10",
      "d": "http://schemas.microsoft.com/appx/manifest/uap/windows10/10",
      "r": "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"}
payload_names = ("LinoBrowser.exe", "LinoBrowser.dll", "LinoBrowser.runtimeconfig.json", "LinoBrowser.deps.json",
                 "WebView2Loader.dll", "hostfxr.dll", "hostpolicy.dll", "coreclr.dll")
logos = {"FixtureLogo.png": 50, "FixtureSquare150.png": 150, "FixtureSquare44.png": 44}


def run(directory):
    return subprocess.run([args.dotnet, str(args.tool.resolve()), str(directory)], capture_output=True, check=False)


def require(condition, message):
    # This suite must not turn invalid packages into passes under Python -O.
    if not condition:
        raise SystemExit(f"MSIX fixture check failed: {message}")


def reject(directory, message):
    result = run(directory)
    require(result.returncode == 1 and not result.stdout and message in result.stderr,
            f"expected {message!r} rejection, got exit {result.returncode}: {result.stderr.decode()}")


with tempfile.TemporaryDirectory(prefix="lino-msix-checks-") as tmp:
    identities = []
    outputs = []
    for index, real in enumerate((args.older_publish, args.newer_publish)):
        stage = Path(tmp, f"stage-{index}")
        assets = stage / "MsixFixtureAssets"
        assets.mkdir(parents=True)
        for file in payload_names:
            shutil.copyfile(real / file, stage / file)
        for file, size in logos.items():
            (assets / file).write_bytes(image(size))
        result = run(stage)
        require(result.returncode == 0, f"manifest tool failed: {result.stderr.decode()}")
        repeated = run(stage)
        require(repeated.returncode == 0 and result.stdout == repeated.stdout and b"\r" not in result.stdout,
                "manifest bytes changed or second run failed")
        outputs.append(result.stdout)
        xml = ET.fromstring(result.stdout)
        ident = xml.find("p:Identity", ns)
        identities.append(ident.attrib)
        app = xml.find("p:Applications/p:Application", ns)
        require(app.get("Executable") == "LinoBrowser.exe" and app.get(f"{{{ns['d']}}}TrustLevel") == "mediumIL",
                "unexpected executable or trust level")
        require(xml.find("p:Capabilities/r:Capability", ns).get("Name") == "runFullTrust", "missing full-trust capability")
        require(xml.find(".//u:Extensions", ns) is None, "fixture exposed package extensions")
        require(ident.get("Name") == "LinoBrowser.DisposableFixture" and
                ident.get("Publisher") == "CN=Lino Browser Disposable Fixture", "unexpected fixture identity")

    versions = [i.pop("Version") for i in identities]
    require(versions == ["1.1.1.0", "1.1.2.0"], f"expected successive fixture versions, got {versions}")
    require(identities[0] == identities[1] and identities[0]["ProcessorArchitecture"] == "x64",
            "package identity changed across versions or is not x64")
    require(outputs[0] != outputs[1], "the two manifest versions produced identical output")

    logo = assets / "FixtureSquare44.png"
    logo.write_bytes(image(45))
    reject(stage, b"FixtureSquare44.png")
    logo.write_bytes(image(44))
    loader = stage / "WebView2Loader.dll"
    original = loader.read_bytes()
    wrong = bytearray(original)
    pe_offset = struct.unpack_from("<I", wrong, 0x3c)[0]
    struct.pack_into("<H", wrong, pe_offset + 4, 0xAA64)
    loader.write_bytes(wrong)
    reject(stage, b"does not match")
    loader.write_bytes(original)
    deps = stage / "LinoBrowser.deps.json"
    original = deps.read_bytes()
    metadata = json.loads(original)
    metadata["runtimeTarget"]["name"] = ".NETCoreApp,Version=v10.0/win-arm64"
    deps.write_text(json.dumps(metadata), encoding="utf-8")
    reject(stage, b"runtime identifier")
    deps.write_bytes(original)
    (stage / "LinoBrowser.runtimeconfig.json").write_text('{"runtimeOptions":{"frameworks":[]}}', encoding="utf-8")
    reject(stage, b"Invalid fixture publish")
    require(not (stage / "AppxManifest.xml").exists(), "generator wrote into the input tree")

print("Two real WPF publishes: deterministic manifest output, stable disposable identity, version order, four rejected inputs.")
