#!/bin/bash
# Builds the macOS player ON A MAC (user 12-13) and puts SifasRemaster.app into the game folder, next to Arcade, library, ...
# Needs: Unity Hub with Unity 6000.3.28f1 and its "Mac Build Support (Mono)" module (IL2CPP=1: the IL2CPP module and Xcode),
# a free Unity Personal licence signed in through the Hub, and the game folder (its library/ui/export has the UI fonts and
# animations the build bakes in). Builds this checkout's unity/SifasRemaster in place.
# Usage: bash notes/macos/build_on_mac.sh <game folder> [Unity binary]      IL2CPP=1 for the faster IL2CPP player
set -e
DEV=$(cd "$(dirname "$0")/../.." && pwd)
GAME=$(cd "${1:?usage: build_on_mac.sh <game folder> [Unity binary]}" && pwd)
UNITY=${2:-/Applications/Unity/Hub/Editor/6000.3.28f1/Unity.app/Contents/MacOS/Unity}
P=$DEV/unity/SifasRemaster; OUT=$DEV/unity/BuildMac; LOG=$DEV/unity/build_mac.log
[ -x "$UNITY" ] || { echo "no Unity at $UNITY (install 6000.3.28f1 with Mac Build Support in Unity Hub, or pass its path)"; exit 1; }
[ -d "$GAME/library/ui/export/anim" ] || { echo "$GAME has no library/ui/export/anim: give the game folder"; exit 1; }
mkdir -p "$P/Assets/Resources/UiFonts"; cp "$GAME"/library/ui/export/fonts/*.ttf "$P/Assets/Resources/UiFonts/"
rm -rf "$OUT"; mkdir -p "$OUT"
BUILD_OUT="$OUT" UI_ANIM_DIR="$GAME/library/ui/export/anim" MAC_IL2CPP="${IL2CPP:-0}" "$UNITY" -batchmode -nographics -quit \
  -projectPath "$P" -executeMethod BuildScript.BuildMac -buildTarget OSXUniversal -logFile "$LOG" || true
grep -aE "error CS|\[BUILD\] result|Shader error|BuildFailedException" "$LOG" | sort -u | head -40 || true
{ [ -d "$OUT/SifasRemaster.app" ] && grep -aq "\[BUILD\] result: Succeeded" "$LOG"; } || { echo "build failed, see $LOG"; exit 1; }
rm -rf "$OUT"/*_BackUpThisFolder_ButDontShipItWithYourGame
rm -rf "$GAME/SifasRemaster.app"; cp -R "$OUT/SifasRemaster.app" "$GAME/"
codesign --force --deep -s - "$GAME/SifasRemaster.app"   # ad-hoc signature: Apple Silicon runs no unsigned code
echo "installed $GAME/SifasRemaster.app (open it from there: the game folders must stay next to it)"
