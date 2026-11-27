#!/usr/bin/env bash
# Builds a self-contained Linux release into dist/ (no .NET install needed to run it).
#   ./build.sh            build dist/linux-pbz-mod-manager-linux-x64
#   ./build.sh install    also install it for this user (~/.local/bin, menu entry, icon)
#   ./build.sh appimage   also pack it as dist/Linux_PBZ_Mod_Manager-<version>-x86_64.AppImage
#                         (needs appimagetool on PATH, or APPIMAGETOOL=/path/to/appimagetool)
# VERSION=1.2.3 sets the app's version (the release workflow passes the tag's).
set -euo pipefail
cd "$(dirname "$0")"

RID="${RID:-linux-x64}"
OUT="dist/linux-pbz-mod-manager-$RID"
VERSION="${VERSION:-}"
version_arg=()
[[ -n "$VERSION" ]] && version_arg=("-p:Version=$VERSION")

rm -rf "$OUT"
dotnet publish src/PbzModManager/PbzModManager.csproj -c Release -r "$RID" \
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none "${version_arg[@]}" -o "$OUT"
cp LICENSE NOTICE.md CONTRIBUTORS.md "$OUT/"
echo "Built: $OUT/linux-pbz-mod-manager"

case "${1:-}" in
  install)
    bin="$HOME/.local/bin"; apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
    icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
    mkdir -p "$bin" "$apps" "$icons"
    install -m 755 "$OUT/linux-pbz-mod-manager" "$bin/linux-pbz-mod-manager"
    install -m 644 src/PbzModManager/Assets/logo.png "$icons/linux-pbz-mod-manager.png"
    install -m 644 packaging/linux-pbz-mod-manager.desktop "$apps/linux-pbz-mod-manager.desktop"
    echo "Installed to $bin/linux-pbz-mod-manager (make sure $bin is on your PATH)."
    ;;
  appimage)
    tool="${APPIMAGETOOL:-appimagetool}"
    command -v "$tool" >/dev/null || { echo "appimagetool not found (set APPIMAGETOOL)." >&2; exit 1; }
    case "$RID" in linux-x64) arch=x86_64 ;; linux-arm64) arch=aarch64 ;; *) echo "No AppImage for $RID." >&2; exit 1 ;; esac
    appdir="dist/AppDir"
    rm -rf "$appdir"
    mkdir -p "$appdir/usr/bin" "$appdir/usr/share/licenses/linux-pbz-mod-manager"
    install -m 755 "$OUT/linux-pbz-mod-manager" "$appdir/usr/bin/linux-pbz-mod-manager"
    cp LICENSE NOTICE.md CONTRIBUTORS.md "$appdir/usr/share/licenses/linux-pbz-mod-manager/"
    install -m 644 packaging/linux-pbz-mod-manager.desktop "$appdir/linux-pbz-mod-manager.desktop"
    install -m 644 src/PbzModManager/Assets/logo.png "$appdir/linux-pbz-mod-manager.png"
    ln -s usr/bin/linux-pbz-mod-manager "$appdir/AppRun"
    name="Linux_PBZ_Mod_Manager-${VERSION:-dev}-$arch.AppImage"
    ARCH="$arch" "$tool" --no-appstream "$appdir" "dist/$name"
    rm -rf "$appdir"
    echo "Built: dist/$name"
    ;;
  "") ;;
  *) echo "Unknown command: $1 (use install or appimage)." >&2; exit 1 ;;
esac
