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

echo "SARAFF DjVuFolio installed to $APP_DIR"
echo "Run: djvufolio [archive.djvu]"
echo "CLI: dvfolio doctor"
