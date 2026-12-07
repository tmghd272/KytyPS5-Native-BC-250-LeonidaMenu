#!/usr/bin/env bash
# Build the user-owned DLSS network with the original HelixSR setup.
set -euo pipefail

if [[ $# == 0 && -t 0 ]]; then
    read -r -e -p 'Absolute path to the official HelixSR 3.4.1 ZIP: ' archive || exit 2
    [[ -n "$archive" ]] && set -- "$archive"
fi
[[ $# == 1 ]] || { echo 'Usage: AppRun --setup-helix-dlss /path/to/HelixSR-3.4.1.zip' >&2; exit 2; }
bundle="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
share="${KYTYPS5_DATA_ROOT:?}/upscalers"
proton="${KYTY_HLX_PROTON:-$share/proton}"
wine="$proton/bin/wine"
[[ -x "$wine" ]] || { echo 'Register Proton 11 first with --import-upscalers --proton /path/to/files.' >&2; exit 2; }
zip="$(realpath -e -- "$1")"
"$bundle/bin/python3" -I "$bundle/prepare-runtime.py" --import-helix-zip "$zip"

mkdir -p "$share"
exec 9>"$share/.helix-dlss-setup.lock"
flock -w 60 9
work="$(mktemp -d "$share/.dlss-setup.XXXXXXXX")"
trap 'rm -rf -- "$work"' EXIT
"$bundle/bin/python3" -I -m zipfile -e "$zip" "$work"
release="$work/HelixSR-3.4.1"
chmod +x "$release/helixsr-setup.sh"
find "$release/setup" -type f \( -name '*.sh' -o -name launch_synth \) -exec chmod +x {} +
mkdir "$work/bin"
ln -s -- "$wine" "$work/bin/wine"
# The final hook installs add-ons into desktop PC games. Only the synthesis step is used here.
"$bundle/bin/python3" -I - "$release/helixsr-setup.sh" <<'PYSETUP'
from pathlib import Path
import sys
path = Path(sys.argv[1])
source = path.read_text()
hook = 'exec "$PY" "$PKG/helixsr_install.py" "$HERE" "${INST[@]}"'
if source.count(hook) != 1:
    raise SystemExit("Unrecognized HelixSR setup script")
path.write_text(source.replace(hook, "exit 0"))
PYSETUP
echo 'HelixSR will prompt before downloading any NVIDIA component.'
PATH="$work/bin:$PATH" XDG_DATA_HOME="$work/data" HELIXSR_FORCE_PORTABLE=1 \
    "$release/helixsr-setup.sh" --no-fg

dll="$release/HelixSR/helixsr.dll"
dest="$share/dlls/hlx-dlss"
if [[ ! -f "$dll" || "$(stat -c %s -- "$dll")" -lt 20000000 ]]; then
    echo 'HelixSR did not produce the local DLSS network. See its setup output above.' >&2
    exit 1
fi
mkdir -p "$dest"
install -m 644 "$release/HelixSR/helixsr.ini" "$dest/helixsr.ini"
install -m 644 "$dll" "$dest/helixsr.dll.new"
mv -f -- "$dest/helixsr.dll.new" "$dest/helixsr.dll"
echo 'HLX DLSS Model E is ready to select.'
