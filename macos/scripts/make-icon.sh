#!/usr/bin/env bash
# Makes the app icon from assets/AppIcon-source.png.
# Output: assets/compiled/Assets.car + assets/compiled/AppIcon.icns
#
# The art is full-bleed (fills the square). macOS 26+ cuts it into its own
# rounded shape. A padded icon would get a gray frame around it there.
set -euo pipefail
cd "$(dirname "$0")/.."

src=assets/AppIcon-source.png
bg='#22106a'   # the indigo of the icon background
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# 1. Cut away the outer rounded rim and glow, fill corners with indigo.
box=$(magick "$src" -alpha extract -threshold 90% -format '%@' info:)   # WxH+X+Y
read -r w h x y <<<"$(echo "$box" | tr 'x+' '  ')"
inset=24
magick "$src" -crop "$((w - 2 * inset))x$((h - 2 * inset))+$((x + inset))+$((y + inset))" +repage \
  -background "$bg" -flatten -filter Lanczos -resize '1024x1024!' "$work/master.png"

# 2. Asset catalog with all sizes, 1x and 2x (Retina).
set_dir="$work/Assets.xcassets/AppIcon.appiconset"
mkdir -p "$set_dir"
echo '{"info":{"author":"xcode","version":1}}' > "$work/Assets.xcassets/Contents.json"
images=""
for s in 16 32 128 256 512; do
  for scale in 1 2; do
    px=$((s * scale))
    name="icon_${s}x${s}@${scale}x.png"
    magick "$work/master.png" -filter Lanczos -resize "${px}x${px}" "$set_dir/$name"
    images+="{\"idiom\":\"mac\",\"size\":\"${s}x${s}\",\"scale\":\"${scale}x\",\"filename\":\"$name\"},"
  done
done
echo "{\"images\":[${images%,}],\"info\":{\"author\":\"xcode\",\"version\":1}}" > "$set_dir/Contents.json"

# 3. Compile like Xcode does.
rm -rf assets/compiled
mkdir -p assets/compiled
xcrun actool "$work/Assets.xcassets" --compile assets/compiled \
  --platform macosx --minimum-deployment-target 14.0 --app-icon AppIcon \
  --output-partial-info-plist "$work/partial.plist" >/dev/null
cp "$work/master.png" assets/AppIcon-1024.png
rm -f assets/AppIcon.icns
ls assets/compiled
