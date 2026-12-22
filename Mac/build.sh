#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(tr -d '[:space:]' < VERSION)
app=build/Luminous.app
res=$app/Contents/Resources
mkdir -p "$app/Contents/MacOS" "$res/Assets" build/Luminous.iconset dist
cp Mac/Info.plist "$app/Contents/"
rsync -a --delete Assets/ "$res/Assets/"
for n in 16 32 128 256 512; do
    sips -z "$n" "$n" Assets/icon.png --out "build/Luminous.iconset/icon_${n}x${n}.png" >/dev/null
    sips -z "$((2*n))" "$((2*n))" Assets/icon.png --out "build/Luminous.iconset/icon_${n}x${n}@2x.png" >/dev/null
done
iconutil -c icns build/Luminous.iconset -o "$res/Luminous.icns"
swiftc -O -target "arm64-apple-macos12" -framework Accelerate -framework AppKit -framework AudioToolbox -framework AVFoundation -framework CoreAudio -framework CoreMedia -framework QuartzCore -framework UniformTypeIdentifiers -framework WebKit Mac/*.swift -o "build/Luminous-arm64"
swiftc -O -target "x86_64-apple-macos12" -framework Accelerate -framework AppKit -framework AudioToolbox -framework AVFoundation -framework CoreAudio -framework CoreMedia -framework QuartzCore -framework UniformTypeIdentifiers -framework WebKit Mac/*.swift -o "build/Luminous-x86_64" 2>/dev/null \
    || swiftc -O -target "x86_64-apple-macos14" -framework Accelerate -framework AppKit -framework AudioToolbox -framework AVFoundation -framework CoreAudio -framework CoreMedia -framework QuartzCore -framework UniformTypeIdentifiers -framework WebKit Mac/*.swift -o "build/Luminous-x86_64"
lipo -create build/Luminous-arm64 build/Luminous-x86_64 -output "$app/Contents/MacOS/Luminous"
codesign --force --sign - "$app"
codesign --verify --strict "$app"
ditto -c -k --sequesterRsrc --keepParent "$app" "dist/Luminous-${version}-macOS.zip"
