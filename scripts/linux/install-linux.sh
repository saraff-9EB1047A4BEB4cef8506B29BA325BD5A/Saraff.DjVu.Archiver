#!/usr/bin/env bash
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "Run as root: sudo ./install-linux.sh" >&2
    exit 1
fi

SOURCE_DIR="$(cd "$(dirname "$0")" && pwd)"
APP_DIR="/opt/saraff-djvufolio"

install -d "$APP_DIR"
rm -rf "$APP_DIR/DjVuFolio" "$APP_DIR/dvfolio"
cp -a "$SOURCE_DIR/DjVuFolio" "$APP_DIR/DjVuFolio"
cp -a "$SOURCE_DIR/dvfolio" "$APP_DIR/dvfolio"

ln -sfn "$APP_DIR/DjVuFolio/DjVuFolio" /usr/local/bin/djvufolio
ln -sfn "$APP_DIR/dvfolio/dvfolio" /usr/local/bin/dvfolio

if [ -f "$SOURCE_DIR/SARAFF.DjVuFolio.desktop" ]; then
    install -m 644 "$SOURCE_DIR/SARAFF.DjVuFolio.desktop" /usr/share/applications/SARAFF.DjVuFolio.desktop
fi
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database /usr/share/applications >/dev/null 2>&1 || true
fi

echo "SARAFF DjVu Folio installed to $APP_DIR"
echo "Run: djvufolio [archive.djvu]"
echo "CLI: dvfolio doctor"
echo "Per-user context menu and .djvu association: dvfolio integrate install"
echo "  (run as your desktop user, not with sudo)"

if ! ldconfig -p 2>/dev/null | grep -Eq 'libfuse3\.so\.[34]' || ! command -v fusermount3 >/dev/null 2>&1; then
    echo "Virtual disk (mount) requires fuse3/libfuse3 and fusermount3."
    echo "Install them, for example: sudo apt install fuse3"
fi
