#!/usr/bin/env bash
# Builds "build/YT Reader.app" from the Swift package.
set -euo pipefail
cd "$(dirname "$0")/.."

# The Command Line Tools lack the SwiftUI macro plugin that the macOS 27 SDK
# needs for @State. Use full Xcode when it is there.
xcode_dir=/Applications/Xcode.app/Contents/Developer
if [[ -z "${DEVELOPER_DIR:-}" && "$(xcode-select -p 2>/dev/null)" == */CommandLineTools* && -d "$xcode_dir" ]]; then
  export DEVELOPER_DIR="$xcode_dir"
fi

swift build -c release
app="build/YT Reader.app"
rm -rf "$app"
[[ -f assets/compiled/Assets.car ]] || ./scripts/make-icon.sh
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp .build/release/YTReader "$app/Contents/MacOS/YTReader"
cp assets/compiled/Assets.car assets/compiled/AppIcon.icns "$app/Contents/Resources/"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>YT Reader</string>
  <key>CFBundleDisplayName</key><string>YT Reader</string>
  <key>CFBundleIdentifier</key><string>local.ytreader</string>
  <key>CFBundleExecutable</key><string>YTReader</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleIconName</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
codesign --force --sign - "$app" >/dev/null
echo "Built: $PWD/$app"
