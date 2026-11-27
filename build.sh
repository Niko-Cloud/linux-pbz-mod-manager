#!/usr/bin/env bash
# Builds a self-contained Linux release into dist/ (no .NET install needed to run it).
#   ./build.sh            build dist/linux-pbz-mod-manager
#   ./build.sh install    also install it for this user (~/.local/bin, menu entry, icon)
set -euo pipefail
cd "$(dirname "$0")"

RID="${RID:-linux-x64}"
OUT="dist/linux-pbz-mod-manager-$RID"

dotnet publish src/PbzModManager/PbzModManager.csproj -c Release -r "$RID" \
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -o "$OUT"
cp LICENSE NOTICE.md CONTRIBUTORS.md "$OUT/"
echo "Built: $OUT/linux-pbz-mod-manager"

if [[ "${1:-}" == "install" ]]; then
  bin="$HOME/.local/bin"; apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
  icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
  mkdir -p "$bin" "$apps" "$icons"
  install -m 755 "$OUT/linux-pbz-mod-manager" "$bin/linux-pbz-mod-manager"
  install -m 644 src/PbzModManager/Assets/logo.png "$icons/linux-pbz-mod-manager.png"
  install -m 644 packaging/linux-pbz-mod-manager.desktop "$apps/linux-pbz-mod-manager.desktop"
  echo "Installed to $bin/linux-pbz-mod-manager (make sure $bin is on your PATH)."
fi
