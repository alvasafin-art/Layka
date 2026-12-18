#!/usr/bin/env bash
# Installs the portable tarball for the current user: binary, launcher, icons and the .lk file type.
#
# This is the per-user path for the tarball. A .deb or .rpm does all of this through the package
# manager instead, and an AppImage needs none of it.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
SOURCE="$HERE"
[ -f "$SOURCE/layka" ] || { echo "No published build found next to this script." >&2; exit 1; }

PREFIX="${PREFIX:-$HOME/.local}"
APPDIR="$PREFIX/lib/layka"
install -Dm755 "$SOURCE/layka" "$APPDIR/layka"
find "$SOURCE" -maxdepth 1 -name '*.so' -exec install -m644 {} "$APPDIR/" \;
for directory in scripts ai examples depth-processing model-licenses licenses; do
  if [ -d "$SOURCE/$directory" ]; then
    cp -R "$SOURCE/$directory" "$APPDIR/"
  fi
done
for notice in LICENSE THIRD-PARTY-NOTICES.txt; do
  install -Dm644 "$SOURCE/$notice" "$APPDIR/$notice"
done
mkdir -p "$PREFIX/bin"
ln -sf "$APPDIR/layka" "$PREFIX/bin/layka"

install -Dm644 "$SOURCE/layka.svg"          "$PREFIX/share/icons/hicolor/scalable/apps/layka.svg"
for size in 16 32 48 64 128 256; do
  [ -f "$SOURCE/icons/layka-$size.png" ] &&
    install -Dm644 "$SOURCE/icons/layka-$size.png" \
                   "$PREFIX/share/icons/hicolor/${size}x${size}/apps/layka.png"
done
install -Dm644 "$SOURCE/layka.desktop"      "$PREFIX/share/applications/layka.desktop"
install -Dm644 "$SOURCE/layka-mime.xml"     "$PREFIX/share/mime/packages/layka.xml"
install -Dm644 "$SOURCE/layka.metainfo.xml" "$PREFIX/share/metainfo/org.layka.Layka.metainfo.xml"

command -v update-mime-database    >/dev/null && update-mime-database "$PREFIX/share/mime" || true
command -v update-desktop-database >/dev/null && update-desktop-database "$PREFIX/share/applications" || true
command -v gtk-update-icon-cache   >/dev/null && gtk-update-icon-cache -q "$PREFIX/share/icons/hicolor" || true

echo "Installed. Launch Layka from your application menu, or run: layka"
case ":$PATH:" in
  *":$PREFIX/bin:"*) ;;
  *) echo "Note: $PREFIX/bin is not on your PATH." ;;
esac
