#!/usr/bin/env bash
set -euo pipefail

# Build installer artifacts from a self-contained publish without uploading them.
if [[ $# != 4 ]]; then
  echo 'Usage: pack-windows-local.sh PUBLISH_DIR OUTPUT_DIR VERSION win-x64|win-arm64' >&2
  exit 2
fi
publish=$(realpath "$1")
output=$(realpath -m "$2")
version=$3
rid=$4
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
vpk=${VPK:-vpk}
[[ "$rid" == win-x64 || "$rid" == win-arm64 ]] || { echo 'Unsupported runtime' >&2; exit 2; }
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Expected a stable x.y.z version' >&2; exit 2; }
[[ -f "$publish/LinoBrowser.exe" && -f "$publish/lino-agent.exe" && -f "$publish/LICENSE" ]] || {
  echo 'Expected a complete Lino browser publish directory' >&2; exit 2;
}
[[ "$output" != "$publish" && "$output" != "$publish/"* ]] || {
  echo 'Package output must be outside the publish directory' >&2; exit 2;
}
mkdir -p "$output"
if [[ -n $(find "$output" -mindepth 1 -maxdepth 1 -print -quit) ]]; then
  echo 'Use an empty output directory for a local package' >&2; exit 2
fi
"$vpk" '[win]' pack --packId LinoBrowser.Windows --packTitle 'Lino Browser (Windows port)' \
  --packVersion "$version" --packDir "$publish" --outputDir "$output" --mainExe LinoBrowser.exe \
  --runtime "$rid" --channel "$rid" --delta None --icon "$root/src/Lino.Windows/Assets/Lino.ico"
