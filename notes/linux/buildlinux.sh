#!/bin/bash
# Linux / SteamOS IL2CPP player, cross-built with the Windows Unity editor (12-16; the Docker route of 12-13 was deleted).
# Needs the editor's "Linux Build Support (IL2CPP)" module (UnitySetup-Linux-IL2CPP-Support-for-Editor-6000.3.28f1.exe,
# changeset 8f082d2fe476, installed 12-16) and Unity's Linux toolchain package com.unity.toolchain.win-x86_64-linux-x86_64
# (clang + Linux sysroot), which is added to the build's project copy only: the repo's Packages/manifest.json stays as it is.
# Mirrors Assets / Packages / ProjectSettings into .il2cpp/p_linux (its Library kept between builds, the first build seeds it
# from another tag's), adds the UI fonts, runs BuildScript.BuildLinuxIl2cpp hidden in batch mode and installs the player into
# $DEST (default unity/BuildLinux) as SifasRemaster_Linux.x86_64 + SifasRemaster_Linux_Data. The game data folders are not copied.
# Usage: bash notes/linux/buildlinux.sh      (DEST=unity/BuildLinux)
set -e
export MSYS_NO_PATHCONV=1
P0=${SIFAS_DEV:?set SIFAS_DEV to this repository}; R=$P0/unity/SifasRemaster
DEST=${DEST:-unity/BuildLinux}
UNITY="${UNITY:-C:/Program Files/Unity/Hub/Editor/6000.3.28f1/Editor/Unity.exe}"
PROJ=$P0/.il2cpp/p_linux; OUT=$P0/.il2cpp/out_linux; LOG=$P0/.il2cpp/build_linux.log
UIX=$P0/unity/Build/library/ui/export
TOOLCHAIN='"com.unity.toolchain.win-x86_64-linux-x86_64": "2.0.11"'
[ -f "$UNITY" ] || { echo "no Windows Unity at $UNITY"; exit 1; }
[ -d "$(dirname "$UNITY")/Data/PlaybackEngines/LinuxStandaloneSupport" ] || { echo "the editor has no Linux Build Support module"; exit 1; }
mkdir -p "$P0/.il2cpp"
until mkdir "$PROJ.lock" 2>/dev/null; do sleep 10; done
trap 'rmdir "$PROJ.lock" 2>/dev/null' EXIT
mkdir -p "$PROJ"
if [ ! -d "$PROJ/Library" ]; then for s in "$P0"/.il2cpp/p_*/Library; do [ -d "$s" ] && { cp -r "$s" "$PROJ/"; break; }; done; fi
W() { cygpath -w "$1"; }
for d in Assets Packages ProjectSettings; do
  powershell -NoProfile -Command "robocopy '$(W "$R/$d")' '$(W "$PROJ/$d")' /MIR /NFL /NDL /NJH /NJS /NP /XD UiFonts | Out-Null; if (\$LASTEXITCODE -ge 8) { exit 1 }; exit 0"
done
grep -q toolchain.win-x86_64-linux "$PROJ/Packages/manifest.json" || sed -i "0,/\"dependencies\": {/s//\"dependencies\": {\n    $TOOLCHAIN,/" "$PROJ/Packages/manifest.json"
mkdir -p "$PROJ/Assets/Resources/UiFonts"; cp "$UIX"/fonts/*.ttf "$PROJ/Assets/Resources/UiFonts/"
rm -rf "$OUT"
urc=0
powershell -NoProfile -Command "\$env:UI_ANIM_DIR='$UIX/anim'; \$env:BUILD_OUT='$(W "$OUT")'; \$env:BUILD_PRODUCT='SifasRemaster';
  \$p = Start-Process -FilePath '$(W "$UNITY")' -WindowStyle Hidden -Wait -PassThru -ArgumentList '-batchmode','-nographics','-quit',
  '-projectPath','\"$(W "$PROJ")\"','-executeMethod','BuildScript.BuildLinuxIl2cpp','-buildTarget','Linux64','-logFile','\"$(W "$LOG")\"'; exit \$p.ExitCode" || urc=$?
grep -aE "error CS|\[BUILD\] result|Shader error|IL2CPP error|BuildFailedException|toolchain|sysroot" "$LOG" | sort -u | head -40 || true
{ [ -f "$OUT/SifasRemaster.x86_64" ] && grep -aq "\[BUILD\] result: Succeeded" "$LOG"; } || { echo "build failed (exit $urc, $LOG), $DEST untouched"; exit 1; }
rm -rf "$OUT"/*_BackUpThisFolder_ButDontShipItWithYourGame
# named SifasRemaster_Linux (user 12-13): one game folder holds both players, the Windows SifasRemaster_Data and the Linux
# SifasRemaster_Linux_Data side by side (a Unity player reads <executable name>_Data); the data folders are shared
mv "$OUT/SifasRemaster.x86_64" "$OUT/SifasRemaster_Linux.x86_64"; mv "$OUT/SifasRemaster_Data" "$OUT/SifasRemaster_Linux_Data"
mkdir -p "$P0/$DEST"
# a link / junction in DEST is only unlinked, never recursed: rm -rf through a junction deletes the game data
for x in "$P0/$DEST"/*; do [ -e "$x" ] || [ -L "$x" ] || continue
  if [ -L "$x" ] || powershell -NoProfile -c "if ((Get-Item -LiteralPath '$(W "$x")' -Force).LinkType) { exit 0 } else { exit 1 }"; then powershell -NoProfile -c "(Get-Item -LiteralPath '$(W "$x")' -Force).Delete()"; else rm -rf "$x"; fi
done
cp -r "$OUT"/. "$P0/$DEST/"; rm -rf "$OUT"
echo "installed into $DEST"
