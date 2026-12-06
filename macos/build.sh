#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:-$root/macos/out}"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
app="$out/Hub.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
sdk="$(xcrun --sdk macosx --show-sdk-path)"
for arch in arm64 x86_64; do
  xcrun swiftc -sdk "$sdk" -target "$arch-apple-macos13.0" -swift-version 5 \
    -parse-as-library -O "$root/macos/Hub.swift" -o "$tmp/Hub-$arch"
done
lipo -create "$tmp/Hub-arm64" "$tmp/Hub-x86_64" -output "$app/Contents/MacOS/Hub"
install -m 644 "$root/macos/Info.plist" "$app/Contents/Info.plist"
iconset="$tmp/Hub.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$root/Hub.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  sips -z "$((size*2))" "$((size*2))" "$root/Hub.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/Hub.icns"
codesign --force --sign - "$app"
codesign --verify --strict "$app"
lipo "$app/Contents/MacOS/Hub" -verify_arch arm64 x86_64
ditto -c -k --sequesterRsrc --keepParent "$app" "$out/Hub-macOS-universal.zip"
