#!/usr/bin/env bash
# Mirror installer Windows RustDesk terbaru ke VPS, sebagai cadangan untuk PC yang tidak bisa
# mengunduh dari GitHub (mis. Windows 7). Dijalankan oleh publish.ps1 lewat SSH (tidak dipasang di server).
#   <UpdateBase>rustdesk/latest.txt
#   <UpdateBase>rustdesk/rustdesk-X.Y.Z-{x86_64,x86-sciter}.exe
# Argumen 1: folder tujuan di server (default /var/www/rustdesk-remote/rustdesk).
set -euo pipefail

DIR="${1:-/var/www/rustdesk-remote/rustdesk}"
REPO=https://github.com/rustdesk/rustdesk
mkdir -p "$DIR"

tag=$(curl -fsSI "$REPO/releases/latest" | tr -d '\r' | sed -n 's#^[Ll]ocation: .*/tag/v\{0,1\}\([0-9.]*\)$#\1#p')
[ -n "$tag" ] || { echo "tag terbaru tidak ditemukan" >&2; exit 1; }

for arch in x86_64 x86-sciter; do
  f="rustdesk-$tag-$arch.exe"
  if [ ! -s "$DIR/$f" ]; then
    curl -fsSL -o "$DIR/$f.tmp" "$REPO/releases/download/$tag/$f"
    mv "$DIR/$f.tmp" "$DIR/$f"
  fi
done

printf 'version=%s\n' "$tag" > "$DIR/latest.txt.tmp"
mv "$DIR/latest.txt.tmp" "$DIR/latest.txt"

# simpan 2 versi resmi terakhir (2 file per versi); build fork (-custom) diurus publish-rustdesk.ps1
ls -1t "$DIR"/rustdesk-*.exe | grep -v -- '-custom' | tail -n +5 | xargs -r rm -f
