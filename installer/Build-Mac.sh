#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")/.."
runtime=${1:-osx-arm64}
case "$runtime" in
    osx-arm64|osx-x64) ;;
    *) echo "Use osx-arm64 or osx-x64." >&2; exit 1 ;;
esac

export DOTNET_NOLOGO=1
project=SimplicateTimeTracker.csproj
version=$(dotnet msbuild "$project" -nologo -getProperty:Version)
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid project version." >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
name="Simplicate Time Tracker"
app="$work/image/$name.app"
resources="$app/Contents/Resources"
binaries="$app/Contents/MacOS"
mkdir -p "$resources" dist

# Bundle managed code into the executable and keep native libraries available for signing.
dotnet publish "$project" -c Release -r "$runtime" --self-contained true -p:DebugType=None -p:PublishSingleFile=true -o "$binaries"
chmod +x "$binaries/SimplicateTimeTracker"
cp LICENSE Quickstart.txt "$resources/"
cp installer/Info.plist "$app/Contents/"
plutil -replace CFBundleShortVersionString -string "$version" "$app/Contents/Info.plist"
plutil -replace CFBundleVersion -string "$version" "$app/Contents/Info.plist"

icons="$work/Tracker.iconset"
mkdir "$icons"
for size in 16 32 128 256 512; do
    sips -s format png -z "$size" "$size" Tracker.ico --out "$icons/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    sips -s format png -z "$double" "$double" Tracker.ico --out "$icons/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$resources/Tracker.icns"

# Sign nested native code before the outer bundle. Local test builds use ad-hoc signatures.
sign=(codesign --force --sign "${MAC_SIGNING_IDENTITY:--}")
if [[ -n "${MAC_SIGNING_IDENTITY:-}" ]]; then
    sign+=(--timestamp --options runtime)
fi
for binary in "$binaries"/*.dylib; do
    "${sign[@]}" "$binary"
done
"${sign[@]}" --entitlements installer/Tracker.entitlements "$app"
codesign --verify --deep --strict --verbose "$app"

ln -s /Applications "$work/image/Applications"
disk="dist/SimplicateTimeTracker-$version-$runtime.dmg"
hdiutil create -ov -volname "$name" -srcfolder "$work/image" -format UDZO "$disk"
if [[ -n "${MAC_SIGNING_IDENTITY:-}" ]]; then
    codesign --force --timestamp --sign "$MAC_SIGNING_IDENTITY" "$disk"
fi
hdiutil verify "$disk"
