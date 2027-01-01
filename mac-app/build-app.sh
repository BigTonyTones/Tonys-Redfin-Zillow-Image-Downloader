#!/bin/zsh
# Builds "Tonys Image Downloader.app" into the folder above this one. Needs Xcode.
set -e
cd "${0:a:h}"
name="Tonys Image Downloader"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
app="$work/$name.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# One app for both Apple silicon and Intel Macs.
jobs=()
for arch in arm64 x86_64; do
  xcrun swiftc -O -swift-version 5 -target $arch-apple-macos13.0 Sources/*.swift -o "$work/$arch" &
  jobs+=($!)
done
for job in $jobs; do wait $job; done
lipo -create "$work/arm64" "$work/x86_64" -output "$app/Contents/MacOS/$name"

cp Info.plist "$app/Contents/"
cp -R ui "$app/Contents/Resources/"
xcrun actool AppIcon.icon --compile "$app/Contents/Resources" --app-icon AppIcon --platform macosx \
  --minimum-deployment-target 13.0 --output-partial-info-plist "$work/icon.plist" --errors --warnings > "$work/actool.log" \
  || { cat "$work/actool.log"; exit 1; }

codesign --force --sign - "$app"
rm -rf "../$name.app"
ditto "$app" "../$name.app"
echo "Built $name.app"
