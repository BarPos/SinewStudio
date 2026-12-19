#!/usr/bin/env bash
# Installs Sinew Studio from a disk image as a person would, then checks it.
#
#   test-dmg.sh <.dmg> <expected version>
#
# Copies the app out of the mounted image into a fresh Applications folder, checks its signature and Info.plist,
# runs the smoke test from inside the app, and starts it once more through Launch Services (open), as a double
# click in Finder does, so the app starts with Finder's working folder and PATH. Last it runs the in-app updater's
# swap on an older copy of the app.
set -euo pipefail

dmg=$1
version=$2
work=$(mktemp -d)
mount="$work/mount"
apps="$work/Applications"
mkdir -p "$mount" "$apps"

hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$mount"
trap 'hdiutil detach "$mount" -force >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
test -L "$mount/Applications" || { echo "the image has no Applications link" >&2; exit 1; }
ditto "$mount/Sinew Studio.app" "$apps/Sinew Studio.app"
hdiutil detach "$mount"
app="$apps/Sinew Studio.app"

codesign --verify --deep --strict --verbose=2 "$app"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$app/Contents/Info.plist")" = "$version"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")" = "sinew-studio"
test -f "$app/Contents/Resources/sinew-studio.icns"
test -x "$app/Contents/MacOS/sinew"
"$app/Contents/MacOS/sinew-studio" --version | tee "$work/version.txt"
grep -q "Sinew Studio $version" "$work/version.txt"

echo "Smoke test from inside the app"
"$app/Contents/MacOS/sinew-studio" --smoke-test | tee "$work/smoke.txt"
grep -q '^smoke test passed' "$work/smoke.txt"

echo "Smoke test started through Launch Services"
open -W -n --stdout "$work/open.txt" --stderr "$work/open-err.txt" "$app" --args --smoke-test
cat "$work/open.txt"
grep -q '^smoke test passed' "$work/open.txt"
grep -q '^ok    startup environment' "$work/open.txt"

echo "In-app update: swap an older copy of the app for the one in the disk image"
old="$work/Updated/Sinew Studio.app"
mkdir -p "$work/Updated"
ditto "$app" "$old"
/usr/libexec/PlistBuddy -c 'Set :CFBundleVersion 0.0.0.0' "$old/Contents/Info.plist"
"$app/Contents/MacOS/sinew-studio" --apply-update "$dmg" "$old"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$old/Contents/Info.plist")" = "$version"
codesign --verify --deep --strict "$old"
test ! -e "$work/Updated/.Sinew Studio.app.new"
test ! -e "$work/Updated/.Sinew Studio.app.old"
"$old/Contents/MacOS/sinew-studio" --version | grep -q "Sinew Studio $version"
echo "The disk image installs, runs and updates"
