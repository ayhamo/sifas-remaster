#!/bin/bash
# Linux / SteamOS IL2CPP player in Docker (user 12-13). Mirrors Assets / Packages / ProjectSettings into .il2cpp/p_linux (its
# Library kept between builds), adds the UI fonts, runs BuildScript.BuildLinuxIl2cpp in the persistent container "sifas-linux"
# (unityci/editor Linux IL2CPP image, licence in volume sifas-linux-license: notes/linux/README.md) and installs the player into
# $DEST (default unity/BuildLinux). The game data folders are not copied: point the player at them (README).
# Usage: bash notes/linux/buildlinux.sh      (DEST=unity/BuildLinux)
set -e
export MSYS_NO_PATHCONV=1
P0=${SIFAS_DEV:?set SIFAS_DEV to this repository}; R=$P0/unity/SifasRemaster
DEST=${DEST:-unity/BuildLinux}
PROJ=$P0/.il2cpp/p_linux; OUT=$P0/.il2cpp/out_linux; LOG=$P0/.il2cpp/build_linux.log
UIX=$P0/unity/Build/library/ui/export
docker inspect -f '{{.State.Running}}' sifas-linux 2>/dev/null | grep -q true || { echo "container sifas-linux not running (notes/linux/README.md)"; exit 1; }
mkdir -p "$PROJ"
W() { cygpath -w "$1"; }
for d in Assets Packages ProjectSettings; do
  powershell -NoProfile -Command "robocopy '$(W "$R/$d")' '$(W "$PROJ/$d")' /MIR /NFL /NDL /NJH /NJS /NP /XD UiFonts | Out-Null; if (\$LASTEXITCODE -ge 8) { exit 1 }; exit 0"
done
mkdir -p "$PROJ/Assets/Resources/UiFonts"; cp "$UIX"/fonts/*.ttf "$PROJ/Assets/Resources/UiFonts/"
rm -rf "$OUT"; mkdir -p "$OUT"
urc=0
docker exec -e UI_ANIM_DIR=/game/library/ui/export/anim -e BUILD_OUT=/work/.il2cpp/out_linux -e BUILD_PRODUCT=SifasRemaster sifas-linux \
  unity-editor -batchmode -nographics -quit -projectPath /work/.il2cpp/p_linux -executeMethod BuildScript.BuildLinuxIl2cpp \
  -buildTarget Linux64 -logFile /work/.il2cpp/build_linux.log || urc=$?
grep -aE "error CS|\[BUILD\] result|Shader error|IL2CPP error|BuildFailedException|No valid Unity Editor license" "$LOG" | sort -u | head -40 || true
{ [ -f "$OUT/SifasRemaster.x86_64" ] && grep -aq "\[BUILD\] result: Succeeded" "$LOG"; } || { echo "build failed (exit $urc, $LOG), $DEST untouched"; exit 1; }
rm -rf "$OUT"/*_BackUpThisFolder_ButDontShipItWithYourGame
# named SifasRemaster_Linux (user 12-13): one game folder holds both players, the Windows SifasRemaster_Data and the Linux
# SifasRemaster_Linux_Data side by side (a Unity player reads <executable name>_Data); the data folders are shared
mv "$OUT/SifasRemaster.x86_64" "$OUT/SifasRemaster_Linux.x86_64"; mv "$OUT/SifasRemaster_Data" "$OUT/SifasRemaster_Linux_Data"
mkdir -p "$P0/$DEST"
# a link / junction in DEST (e.g. data folders for a test) is only unlinked, never recursed: rm -rf through a junction deletes the game data
for x in "$P0/$DEST"/*; do [ -e "$x" ] || [ -L "$x" ] || continue
  if [ -L "$x" ] || powershell -NoProfile -c "if ((Get-Item -LiteralPath '$(W "$x")' -Force).LinkType) { exit 0 } else { exit 1 }"; then powershell -NoProfile -c "(Get-Item -LiteralPath '$(W "$x")' -Force).Delete()"; else rm -rf "$x"; fi
done
cp -r "$OUT"/. "$P0/$DEST/"; rm -rf "$OUT"
echo "installed into $DEST"
