#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

if [[ "$(uname -s)" != Darwin ]]; then
  echo "Run this build on macOS." >&2
  exit 1
fi

machine="$(uname -m)"
if [[ "$machine" != arm64 ]]; then
  echo "Fanak macOS is distributed for Apple Silicon (arm64)." >&2
  exit 1
fi

swiftc -O -target "${machine}-apple-macosx13.0" ocr.swift -o fanak-ocr
dotnet publish markdown/PortableMarkdown.csproj -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false \
  -o build/markdown
cp build/markdown/fanak-markdown fanak-markdown
chmod +x fanak-ocr fanak-markdown
python fetch_model.py

export QT_QPA_PLATFORM=offscreen
python -m pytest test_fanak.py -q --junitxml=build/test-results.xml

python -m PyInstaller --noconfirm --clean --windowed --onedir --name Fanak \
  --osx-bundle-identifier com.bong15.fanak --icon ../src/Fanak.png \
  --add-data "../src/Fanak.png:." --add-binary "fanak-ocr:." --add-binary "fanak-markdown:." \
  --add-data "update_install.sh:." \
  --add-data "models/u2netp.onnx:models" --collect-all onnxruntime --collect-all imageio_ffmpeg \
  --collect-all jakal_hwpx --collect-all pypdfium2 --collect-all pypdfium2_raw \
  --collect-all pillow_heif --collect-all pikepdf --hidden-import AppKit --hidden-import Foundation \
  fanak.py

python configure_bundle.py dist/Fanak.app
# The bundle signature seals filenames as well as contents; use an ASCII guide name inside it.
cp README.md dist/Fanak.app/Contents/Resources/Fanak-Guide.md
cp THIRD_PARTY.md dist/Fanak.app/Contents/Resources/ThirdPartyLicenses/NOTICE.md
codesign --force --deep --sign - dist/Fanak.app
verify_app() {
  if ! codesign --verify --deep --strict "$1"; then
    codesign --verify --deep --strict --verbose=4 "$1"
    return 1
  fi
}
verify_app dist/Fanak.app

version="$(python -c 'from fanak_core import APP_VERSION; print(APP_VERSION)')"
dmg="$PWD/dist/Fanak_macOS_arm64_ver${version}.dmg"
temporary="$(mktemp -d "${TMPDIR:-/tmp}/fanak-dmg.XXXXXX")"
mountpoint="$temporary/mounted"
mounted=false
cleanup() {
  if [[ "$mounted" == true ]] || grep -Fq " on $mountpoint " <<< "$(mount)"; then
    if ! hdiutil detach "$mountpoint"; then
      echo "The temporary disk image remains mounted at $mountpoint" >&2
      return
    fi
  fi
  rm -rf -- "$temporary"
}
trap cleanup EXIT

# A drag-to-Applications image preserves the app's executable permissions, framework links and signature.
mkdir -p "$temporary/staging" "$mountpoint" "$temporary/installed"
ditto dist/Fanak.app "$temporary/staging/Fanak.app"
verify_app "$temporary/staging/Fanak.app"
ln -s /Applications "$temporary/staging/Applications"
cp README.md "$temporary/staging/사용설명서.md"
# APFS preserves filename normalization. HFS+ can change Unicode names and invalidate the app signature.
hdiutil create -ov -volname "FoxDrop" -srcfolder "$temporary/staging" -fs APFS -format UDRW "$temporary/writable.dmg"
hdiutil convert "$temporary/writable.dmg" -format UDZO -ov -o "$dmg"
hdiutil verify "$dmg"
hdiutil attach -readonly -nobrowse -mountpoint "$mountpoint" "$dmg"
mounted=true
test "$(readlink "$mountpoint/Applications")" = /Applications
verify_app "$mountpoint/Fanak.app"

# Exercise the actual app copied out of the disk image, as Finder does during installation.
installed="$temporary/installed/Fanak.app"
ditto "$mountpoint/Fanak.app" "$installed"
verify_app "$installed"
python packaged_smoke.py "$installed/Contents/MacOS/Fanak"
python - "$installed" <<'PY'
import subprocess
import sys
from AppKit import NSBundle, NSFileManager

shown = str(NSFileManager.defaultManager().displayNameAtPath_(sys.argv[1]))
assert shown.removesuffix(".app") == "FoxDrop", f"Finder shows {shown}"
assert NSBundle.bundleWithPath_(sys.argv[1]).localizedInfoDictionary()["CFBundleName"] == "FoxDrop"
print("PASS: Finder and the menu bar show FoxDrop")
subprocess.run(["/usr/bin/open", "-W", "-n", "-a", sys.argv[1], "--args", "--gui-smoke"], check=True, timeout=90)
print("PASS: app copied from DMG launches via macOS Launch Services")
PY
hdiutil detach "$mountpoint"
mounted=false
python packaged_update_smoke.py "$dmg" "$installed"
if [[ "${GITHUB_ACTIONS:-}" == true ]]; then
  python live_update_smoke.py
fi
shasum -a 256 "$dmg"
