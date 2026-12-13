#!/usr/bin/env bash
# Downloads the Ruffle Flash emulator locally into Tank.Flash/ruffle/ so the game runs 100% offline
# without reaching unpkg.com. Tank.Web automatically serves /ruffle/ruffle.js when this folder exists
# (unless DDTANK_RUFFLE_URL / Web.RuffleUrl is explicitly set). For Docker, run this before
# "docker compose up -d --build" so the files are baked into the image.
# Usage: ./deploy/download-ruffle.sh [version]    (default: 0.8.0)
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:-0.8.0}"
DEST="Tank.Flash/ruffle"
URL="https://registry.npmjs.org/@ruffle-rs/ruffle/-/ruffle-${VERSION}.tgz"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

echo "Downloading @ruffle-rs/ruffle@${VERSION} from ${URL} ..."
curl -fL --retry 3 -o "$tmp/ruffle.tgz" "$URL"
tar -xzf "$tmp/ruffle.tgz" -C "$tmp"

[ -f "$tmp/package/ruffle.js" ] || { echo "Error: ruffle.js not found in archive"; exit 1; }

rm -rf "$DEST"
mkdir -p "$DEST"
cp -a "$tmp"/package/*.js "$tmp"/package/*.wasm "$DEST"/
for map in "$tmp"/package/*.js.map; do
  [ -e "$map" ] && cp -a "$map" "$DEST"/
done

echo "Installed Ruffle ${VERSION} to ${DEST}/ ($(ls -1 "$DEST" | wc -l) files)."
echo "Tank.Web will now serve /ruffle/ruffle.js locally without needing internet access."
