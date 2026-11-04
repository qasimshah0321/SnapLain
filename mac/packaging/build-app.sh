#!/usr/bin/env bash
# Builds SnapLain.app and a .dmg. Run on a Mac with the .NET 8 SDK.
#
#   ./build-app.sh                       # Apple Silicon, ad-hoc signed (runs on this Mac)
#   ./build-app.sh --arch x64            # Intel
#   ./build-app.sh --arch universal      # both, merged with lipo
#   SIGN_IDENTITY="Developer ID Application: Name (TEAMID)" ./build-app.sh
#   SIGN_IDENTITY=... NOTARY_PROFILE=snaplain ./build-app.sh   # also notarize + staple
#
# NOTARY_PROFILE is a keychain profile made once with:
#   xcrun notarytool store-credentials snaplain --apple-id you@example.com --team-id TEAMID
set -euo pipefail

ARCH=arm64
while [[ $# -gt 0 ]]; do
  case "$1" in
    --arch) ARCH="$2"; shift 2 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done

HERE="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$HERE/../src/SnapLain/SnapLain.csproj"
OUT="$HERE/Output"
WORK="$HERE/.build"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -1)"
APP="$OUT/SnapLain.app"

rm -rf "$WORK" "$APP"
mkdir -p "$WORK" "$OUT"

publish() {
  dotnet publish "$PROJECT" -c Release -r "osx-$1" --self-contained true \
    -p:DebugType=none -p:SatelliteResourceLanguages=en -o "$WORK/$1"
}

if [[ "$ARCH" == universal ]]; then
  publish arm64
  publish x64
  # Same file set for both; merge every Mach-O binary, keep managed files from arm64.
  cp -R "$WORK/arm64" "$WORK/universal"
  while IFS= read -r -d '' f; do
    rel="${f#"$WORK/arm64/"}"
    if file "$f" | grep -q 'Mach-O'; then
      lipo -create "$f" "$WORK/x64/$rel" -output "$WORK/universal/$rel"
    fi
  done < <(find "$WORK/arm64" -type f -print0)
else
  publish "$ARCH"
fi
PUBLISHED="$WORK/$ARCH"

# ---- bundle ---------------------------------------------------------------------------------
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISHED/." "$APP/Contents/MacOS/"
sed "s/\$(Version)/$VERSION/g" "$HERE/Info.plist" > "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"

ICONSET="$WORK/SnapLain.iconset"
mkdir -p "$ICONSET"
SRC_ICON="$HERE/../src/SnapLain/Assets/emblem.png"
for size in 16 32 128 256 512; do
  sips -z $size $size "$SRC_ICON" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
  double=$((size * 2))
  sips -z $double $double "$SRC_ICON" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/SnapLain.icns"

# ---- sign -----------------------------------------------------------------------------------
# Inside-out: every dylib, then the bundle. "-" is an ad-hoc signature (fine for your own Mac).
IDENTITY="${SIGN_IDENTITY:--}"
SIGN_ARGS=(--force --timestamp --options runtime --entitlements "$HERE/SnapLain.entitlements" --sign "$IDENTITY")
[[ "$IDENTITY" == - ]] && SIGN_ARGS=(--force --sign - --entitlements "$HERE/SnapLain.entitlements")
find "$APP/Contents/MacOS" -name '*.dylib' -print0 | xargs -0 codesign "${SIGN_ARGS[@]}"
codesign "${SIGN_ARGS[@]}" "$APP/Contents/MacOS/SnapLain"
codesign "${SIGN_ARGS[@]}" "$APP"
codesign --verify --deep --strict "$APP"

# ---- dmg ------------------------------------------------------------------------------------
DMG="$OUT/SnapLain-$VERSION-$ARCH.dmg"
STAGE="$WORK/dmg"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
rm -f "$DMG"
hdiutil create -volname "SnapLain $VERSION" -srcfolder "$STAGE" -ov -format UDZO "$DMG" >/dev/null
[[ "$IDENTITY" != - ]] && codesign --force --sign "$IDENTITY" "$DMG"

if [[ -n "${NOTARY_PROFILE:-}" ]]; then
  xcrun notarytool submit "$DMG" --keychain-profile "$NOTARY_PROFILE" --wait
  xcrun stapler staple "$DMG"
fi

echo "Built $APP"
echo "Built $DMG"
