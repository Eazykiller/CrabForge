#!/bin/sh
# Builds a self-contained Linux x64 release of CrabForge (GUI + CLI) into one folder
# and zips it. Usage: packaging/linux/publish.sh [version] [outdir]
set -eu
cd "$(dirname "$0")/../.."

VERSION="${1:-}"
OUT="${2:-publish/linux-x64}"
RID="linux-x64"
VERPROP=""
[ -n "$VERSION" ] && VERPROP="-p:Version=$VERSION"

rm -rf "$OUT"
dotnet publish src/RageForge.Gui -c Release -r "$RID" $VERPROP --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:TreatWarningsAsErrors=false -o "$OUT"
dotnet publish src/RageForge.Cli -c Release -r "$RID" $VERPROP --self-contained true \
    -p:PublishSingleFile=true -p:TreatWarningsAsErrors=false -o "$OUT"

cp README.md LICENSE COPYING THIRD_PARTY_NOTICES.md "$OUT/"
cp -r licenses "$OUT/"
cp packaging/linux/crabforge.desktop packaging/linux/install.sh "$OUT/"
cp src/RageForge.Gui/Assets/rageforge-256.png "$OUT/crabforge.png"
rm -f "$OUT"/*.pdb
chmod +x "$OUT/RageForge.Gui" "$OUT/rageforge" "$OUT/install.sh"

ZIP="CrabForge-gui-linux-x64.zip"
rm -f "$ZIP"
ZIPABS="$(pwd)/$ZIP"
if command -v zip >/dev/null 2>&1; then
    (cd "$OUT" && zip -qry "$ZIPABS" .)
elif command -v bsdtar >/dev/null 2>&1; then
    (cd "$OUT" && bsdtar -a -cf "$ZIPABS" .)
else
    echo "zip/bsdtar not found, skipping archive" >&2
    exit 0
fi
echo "Published to $OUT and $ZIP"
