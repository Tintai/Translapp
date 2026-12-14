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

# Only SHIPPED profiles: a folder with profile.json is program data (the game's own role,
# rules, split settings). A user preset (Presets/StarWars) has no profile.json and stays
# out of the package — that is the user's translation work.
if [ -d publish/win-x64/Presets ]; then
  cp -r publish/win-x64/Presets "$PKG/"
fi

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
