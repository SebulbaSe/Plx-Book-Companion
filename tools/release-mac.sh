#!/bin/bash
# Builds the macOS app for download: signed with Developer ID, notarized by Apple, zipped.
# It builds the last commit, in a folder of its own: the app keeps the paths it was built in,
# and they should not name anyone's home folder.
#
#   tools/release-mac.sh              build, sign, notarize, staple, zip
#   tools/release-mac.sh --no-notary  build and sign only, to try the hardened runtime
#
# SIGN_IDENTITY   the certificate; default: the "Developer ID Application" one in the keychain
# NOTARY_KEY, NOTARY_KEY_ID, NOTARY_ISSUER   an App Store Connect API key (.p8 file, key id, issuer id)
#
# The result is artifacts/PlxBook-Companion-Mac.zip and its SHA-256. The name has no version number:
# releases/latest/download/PlxBook-Companion-Mac.zip then always gives the newest version.
set -euo pipefail
cd "$(dirname "$0")/.."

project=src/PlxBookCompanion
framework=net11.0-maccatalyst
version=$(sed -n 's:.*<ApplicationDisplayVersion>\(.*\)</ApplicationDisplayVersion>.*:\1:p' $project/PlxBookCompanion.csproj)
identity=${SIGN_IDENTITY:-$(security find-identity -v -p codesigning | sed -n 's/.*"\(Developer ID Application: .*\)"/\1/p' | head -1)}
[ -n "$identity" ] || { echo "No Developer ID Application certificate in the keychain."; exit 1; }
notarize=yes; [ "${1:-}" = --no-notary ] && notarize=no
if [ $notarize = yes ]; then : "${NOTARY_KEY:?}" "${NOTARY_KEY_ID:?}" "${NOTARY_ISSUER:?}"; fi

work=$(mktemp -d); source=/private/tmp/PlxBookCompanion-release
trap 'rm -rf "$work" "$source"' EXIT
rm -rf "$source"; mkdir "$source"
git archive HEAD | tar -x -C "$source"
dotnet publish "$source/$project/PlxBookCompanion.csproj" -c Release -f $framework -r maccatalyst-arm64 -p:CodesignKey=- -p:CreatePackage=false

app="$work/PlxBook Companion.app"
ditto "$source/$project/bin/Release/$framework/maccatalyst-arm64/PlxBook Companion.app" "$app"

# Debug symbols in the executable name the build machine's folders.
strip -S "$app/Contents/MacOS/PlxBookCompanion" 2>/dev/null

# From the inside out: every library first, then the app with its entitlements.
# The runtime needs allow-jit under the hardened runtime.
entitlements="$work/entitlements.plist"
cp $project/Platforms/MacCatalyst/Entitlements.plist "$entitlements"
plutil -replace 'com\.apple\.security\.cs\.allow-jit' -bool true "$entitlements"
find "$app/Contents" -type f \( -name '*.dylib' -o -name '*.so' \) -print0 |
  xargs -0 codesign --force --timestamp --options runtime --sign "$identity"
codesign --force --timestamp --options runtime --entitlements "$entitlements" --sign "$identity" "$app"
codesign --verify --deep --strict --verbose=1 "$app"
if grep -rqaF "$HOME/" "$app"; then echo "The app holds paths from $HOME."; exit 1; fi

mkdir -p artifacts
zip="$PWD/artifacts/PlxBook-Companion-Mac.zip"
rm -f "$zip"
if [ $notarize = yes ]; then
  ditto -c -k --keepParent "$app" "$work/upload.zip"
  xcrun notarytool submit "$work/upload.zip" --wait --timeout 30m \
    --key "$NOTARY_KEY" --key-id "$NOTARY_KEY_ID" --issuer "$NOTARY_ISSUER" | tee "$work/notary.txt"
  grep -q "status: Accepted" "$work/notary.txt" || { echo "Not accepted: see notarytool log <id>."; exit 1; }
  xcrun stapler staple "$app"
  spctl --assess --type execute --verbose=2 "$app"
fi
ditto -c -k --keepParent "$app" "$zip"
echo "Version $version"; shasum -a 256 "$zip"
