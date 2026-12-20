#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

if [[ "$(uname -s)" != Darwin ]]; then
  echo "Run this build on macOS." >&2
  exit 1
fi

machine="$(uname -m)"
case "$machine" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) echo "Unsupported architecture: $machine" >&2; exit 1 ;;
esac

swiftc -O -target "${machine}-apple-macosx13.0" ocr.swift -o fanak-ocr
dotnet publish markdown/PortableMarkdown.csproj -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false \
  -o build/markdown
cp build/markdown/fanak-markdown fanak-markdown
chmod +x fanak-ocr fanak-markdown

export QT_QPA_PLATFORM=offscreen
python -m pytest test_fanak.py -q --junitxml=build/test-results.xml

python -m PyInstaller --noconfirm --clean --windowed --onedir --name Fanak \
  --osx-bundle-identifier com.bong15.fanak --icon ../src/Fanak.png \
  --add-data "../src/Fanak.png:." --add-binary "fanak-ocr:." --add-binary "fanak-markdown:." \
  --collect-all jakal_hwpx --collect-all pypdfium2 --collect-all pypdfium2_raw \
  --collect-all pillow_heif --collect-all pikepdf --hidden-import AppKit --hidden-import Foundation \
  fanak.py

python configure_bundle.py dist/Fanak.app
cp README.md dist/Fanak.app/Contents/Resources/사용설명서.md
cp THIRD_PARTY.md dist/Fanak.app/Contents/Resources/ThirdPartyLicenses/NOTICE.md
codesign --force --deep --sign - dist/Fanak.app
codesign --verify --deep --strict dist/Fanak.app

python packaged_smoke.py dist/Fanak.app/Contents/MacOS/Fanak

version="$(python -c 'from fanak_core import APP_VERSION; print(APP_VERSION)')"
archive="Fanak_macOS_${machine}_ver${version}.zip"
ditto -c -k --sequesterRsrc --keepParent dist/Fanak.app "dist/$archive"
shasum -a 256 "dist/$archive"
