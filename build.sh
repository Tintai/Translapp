#!/bin/bash
# Build + publish Translapp as a single self-contained Windows exe.
# Usage: ./build.sh            (release publish into publish/win-x64)
#        ./build.sh --debug    (quick local build, no publish)
set -euo pipefail

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$HERE"

# read the single source of truth for the version
VERSION=$(grep -oP 'public const string Version = "\K[0-9]+\.[0-9]+\.[0-9]+' Core/AppInfo.cs | head -1)
if [ -z "$VERSION" ]; then
  echo "Nie można odczytać wersji z Core/AppInfo.cs" >&2
  exit 1
fi
echo "Translapp $VERSION"

if [ "${1:-}" = "--debug" ]; then
  dotnet build Translapp.csproj -c Debug -p:Version="$VERSION"
  exit 0
fi

# a stale incremental build silently ships old code
rm -rf bin obj

dotnet build Translapp.csproj -c Release -p:Version="$VERSION" 2>&1 \
  | grep -E ': error|Ostrzeżenia:|Liczba błędów|Kompilacja' || true

dotnet publish Translapp.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:PublishTrimmed=false \
  -p:Version="$VERSION"

OUT="publish/win-x64"
mkdir -p "$OUT"
rm -f "$OUT/Translapp.exe"
cp bin/Release/net10.0/win-x64/publish/Translapp.exe "$OUT/Translapp.exe"

# Shipped game profiles only. A folder is shipped when it has a profile.json — that is the
# program's own data (role, rules, split settings). A user preset (Presets/StarWars) has no
# profile.json and never goes into a release: that is the user's translation work.
rm -rf "$OUT/Presets"
for d in Presets/*/; do
  [ -f "$d/profile.json" ] || continue
  mkdir -p "$OUT/Presets/$(basename "$d")"
  cp -r "$d". "$OUT/Presets/$(basename "$d")/"
done
ls -R "$OUT/Presets" 2>/dev/null | head -12

# only the exe goes into the release folder; pdb files stay behind
ls -lh "$OUT/Translapp.exe"
md5sum "$OUT/Translapp.exe"
echo "OK — $OUT/Translapp.exe"
