#!/usr/bin/env bash
# Builds Sinew Studio.app from a dotnet publish folder and puts it in a disk image with a link to Applications.
#
#   make-dmg.sh <publish folder> <version, e.g. 2026.12.20.3> <output .dmg>
#
# The app is signed ad hoc (no Apple Developer ID; Studio is not code-signed for now), which Apple silicon needs
# for every program. macOS therefore asks once before the first start: see the release notes.
set -euo pipefail

publish=$1
version=$2
out=$3
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

root="$work/root"
app="$root/Sinew Studio.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# The program, its native libraries and the bundled sinew, without the debug symbols.
for item in "$publish"/*; do
  case "$item" in
    *.dbg|*.pdb|*.dSYM) ;;
    *) cp -R "$item" "$app/Contents/MacOS/" ;;
  esac
done
test -x "$app/Contents/MacOS/sinew-studio" || { echo "sinew-studio is not in $publish" >&2; exit 1; }
cp "$here/../sinew-studio.icns" "$app/Contents/Resources/"

short=$(echo "$version" | cut -d. -f1-3)
sed -e "s/@VERSION@/$version/g" -e "s/@SHORT_VERSION@/$short/g" "$here/Info.plist" > "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"

# Everything in Contents/MacOS is code: sign each library and helper, then the app, which seals the rest.
while IFS= read -r -d '' file; do
  if file -b "$file" | grep -q 'Mach-O'; then
    codesign --force --sign - --timestamp=none "$file"
  else
    echo "error: $file is not a program or library; it does not belong in Contents/MacOS" >&2
    exit 1
  fi
done < <(find "$app/Contents/MacOS" -type f ! -name sinew-studio -print0)
codesign --force --sign - --timestamp=none --identifier io.github.barpos.sinewstudio "$app"
codesign --verify --deep --strict --verbose=2 "$app"

ln -s /Applications "$root/Applications"
rm -f "$out"
# On GitHub's macOS runners hdiutil sometimes fails with "Resource busy" while a background scan holds the new
# disk image (actions/runner-images#7522). That is not a problem with the image, so try again a few times.
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "Sinew Studio" -srcfolder "$root" -fs HFS+ -format UDZO -ov "$out"; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "error: hdiutil create failed 5 times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again in $((attempt * 10)) s" >&2
  rm -f "$out"
  sleep $((attempt * 10))
done
hdiutil verify "$out"
echo "Built $out"
