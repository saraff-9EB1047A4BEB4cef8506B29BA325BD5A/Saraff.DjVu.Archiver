#!/usr/bin/env bash
set -euo pipefail

CLI_PATH="${1:-artifacts/linux-x64/dvfolio/dvfolio}"
if [ ! -x "$CLI_PATH" ]; then
    echo "Published CLI not found: $CLI_PATH" >&2
    exit 1
fi

TEMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TEMP_DIR"' EXIT

python3 - "$TEMP_DIR/page.png" <<'PY'
import struct
import sys
import zlib

width, height = 320, 80
row = b"\x00" + b"\xff\xff\xff" * width
raw = row * height


def chunk(kind, data):
    return (
        struct.pack(">I", len(data))
        + kind
        + data
        + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    )


png = (
    b"\x89PNG\r\n\x1a\n"
    + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
    + chunk(b"IDAT", zlib.compress(raw))
    + chunk(b"IEND", b"")
)
with open(sys.argv[1], "wb") as stream:
    stream.write(png)
PY

ARCHIVE="$TEMP_DIR/out.djvu"
EXTRACT_DIR="$TEMP_DIR/extract"
PDF="$TEMP_DIR/out.pdf"

"$CLI_PATH" doctor
"$CLI_PATH" profiles list
"$CLI_PATH" create "$ARCHIVE" "$TEMP_DIR/page.png" --profile auto --json
"$CLI_PATH" tree "$ARCHIVE" --json
"$CLI_PATH" extract "$ARCHIVE" --out "$EXTRACT_DIR" --format png --json
if [ -z "$(find "$EXTRACT_DIR" -type f -name '*.png' -print -quit)" ]; then
    echo "Extract produced no PNG files." >&2
    exit 1
fi
"$CLI_PATH" export-pdf "$ARCHIVE" "$PDF"
if [ ! -s "$PDF" ]; then
    echo "Export PDF produced no output." >&2
    exit 1
fi

echo "Smoke test passed: $ARCHIVE"
