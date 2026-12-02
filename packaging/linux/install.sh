#!/bin/sh
# Installs a published CrabForge Linux build for the current user:
#   ~/.local/opt/crabforge            program files
#   ~/.local/bin/crabforge, rageforge launchers
#   ~/.local/share/applications       desktop entry
# Run from the extracted release folder (or pass the folder as $1).
set -eu

SRC="${1:-$(cd "$(dirname "$0")" && pwd)}"
DEST="$HOME/.local/opt/crabforge"
BIN="$HOME/.local/bin"
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICONS="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"

if [ ! -x "$SRC/RageForge.Gui" ] && [ ! -f "$SRC/RageForge.Gui" ]; then
    echo "RageForge.Gui not found in $SRC" >&2
    exit 1
fi

mkdir -p "$DEST" "$BIN" "$APPS" "$ICONS"
cp -a "$SRC/." "$DEST/"
chmod +x "$DEST/RageForge.Gui"
[ -f "$DEST/rageforge" ] && chmod +x "$DEST/rageforge"

ln -sf "$DEST/RageForge.Gui" "$BIN/crabforge"
[ -f "$DEST/rageforge" ] && ln -sf "$DEST/rageforge" "$BIN/rageforge"

[ -f "$DEST/crabforge.png" ] && cp "$DEST/crabforge.png" "$ICONS/crabforge.png"
sed "s|@EXEC@|$DEST/RageForge.Gui|" "$DEST/crabforge.desktop" > "$APPS/crabforge.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" >/dev/null 2>&1 || true

echo "Installed to $DEST"
echo "Start with: crabforge   (make sure $BIN is on PATH)"
