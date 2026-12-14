#!/bin/bash
# Packages the release: exe + instructions + sha256, ready to copy to Windows.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$HERE"

VERSION=$(grep -oP 'public const string Version = "\K[0-9]+\.[0-9]+\.[0-9]+' Core/AppInfo.cs | head -1)
PKG="publish/Translapp-${VERSION}-win-x64"

rm -rf "$PKG"
mkdir -p "$PKG"

cp publish/win-x64/Translapp.exe "$PKG/"
cp README.md "$PKG/"

# Presets sa danymi uzytkownika i NIE trafiaja do paczki. Program nie ma wlasnej
# terminologii — pusty folder tworzy sie przy pierwszym uzyciu.

cd publish
rm -f "Translapp-${VERSION}-win-x64.zip" "Translapp-${VERSION}-win-x64.zip.sha256"
rm -f "Translapp-${VERSION}-win-x64.zip"
(cd . && zip -q -9 -r "Translapp-${VERSION}-win-x64.zip" "Translapp-${VERSION}-win-x64")

sha256sum "Translapp-${VERSION}-win-x64.zip" | tee "Translapp-${VERSION}-win-x64.zip.sha256"

echo
echo "--- kontrola spójności ---"
md5sum "win-x64/Translapp.exe"
unzip -p "Translapp-${VERSION}-win-x64.zip" "Translapp-${VERSION}-win-x64/Translapp.exe" | md5sum
echo "--- zawartosc paczki ---"
unzip -l "Translapp-${VERSION}-win-x64.zip" | tail -12
ls -lh "Translapp-${VERSION}-win-x64.zip"
