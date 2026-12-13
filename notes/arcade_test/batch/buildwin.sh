#!/bin/bash
# IL2CPP build of a remaster worktree with the Windows Unity editor (no Docker). Same inputs and install as build6ss.sh:
# Assets / Packages / ProjectSettings of $SS_ROOT/unity/SifasRemaster are mirrored into a Windows project copy
# (.il2cpp/p_<tag>, its Library kept between builds), the UI fonts added, BuildScript.BuildWindowsIl2cpp run hidden in
# batch mode, and the player installed into $SS_ROOT/$SS_DEST keeping Arcade / ArcadeMV / ArcadeOutfits / ArcadeMembers / ArcadeStages / shots /
# BakeCache (the hand bake cache, ArcDance.BakeCachePath) / library (the SIFAS library copy the game plays from, 2026-11-29).
# The IL2CPP debug folder (*_BackUpThisFolder_ButDontShipItWithYourGame, symbols only) is not installed.
# Needs: Unity 6000.3.28f1 + Windows Build Support (IL2CPP) at D:\Program Files\Unity\6000.3.28f1, VS 2022 Build Tools
# (Desktop C++). Builds of one tag queue on the mkdir lock <project>.lock.
# Usage: SS_DEST=unity/BuildArcB SS_TAG=arcb bash notes/arcade_test/batch/buildwin.sh   (MONO=1 builds the Mono player)
set -e
export MSYS_NO_PATHCONV=1
P0=${SIFAS_DEV:?set SIFAS_DEV to this repository}
ROOT=${SS_ROOT:-$P0}; R=$ROOT/unity/SifasRemaster
DEST=${SS_DEST:-unity/BuildSS}; T=${SS_TAG:-ss}
urc=0
UNITY="${UNITY:-C:/Program Files/Unity/Hub/Editor/6000.3.28f1/Editor/Unity.exe}"
UIX=${SIFAS_DEV:?set SIFAS_DEV to this repository}/unity/Build/library/ui/export
PROJ=$P0/.il2cpp/p_$T; OUT=$P0/.il2cpp/out_$T; LOG=$P0/.il2cpp/build_$T.log
METHOD=BuildScript.BuildWindowsIl2cpp; [ "${MONO:-0}" = 1 ] && METHOD=BuildScript.BuildWindows
[ -f "$UNITY" ] || { echo "no Windows Unity at $UNITY"; exit 1; }
mkdir -p "$P0/.il2cpp"; n=0
until mkdir "$PROJ.lock" 2>/dev/null; do   # a build takes up to ~40 min; 3 hours means a lock left by a killed build
  [ $n = 0 ] && echo "waiting for $PROJ.lock (another build of tag $T)"; n=$((n + 1))
  [ $n -lt 1080 ] || { echo "$PROJ.lock held for 3 hours: remove it if no build of tag $T runs"; exit 1; }; sleep 10
done
trap 'rmdir "$PROJ.lock" 2>/dev/null' EXIT
mkdir -p "$PROJ"
# first build of a tag: start from another tag's imported Library instead of a full import
if [ ! -d "$PROJ/Library" ]; then for s in "$P0"/.il2cpp/p_*/Library; do [ -d "$s" ] && { cp -r "$s" "$PROJ/"; break; }; done; fi
W() { cygpath -w "$1"; }
for d in Assets Packages ProjectSettings; do
  powershell -NoProfile -Command "robocopy '$(W "$R/$d")' '$(W "$PROJ/$d")' /MIR /NFL /NDL /NJH /NJS /NP /XD UiFonts | Out-Null; if (\$LASTEXITCODE -ge 8) { exit 1 }; exit 0"
done
mkdir -p "$PROJ/Assets/Resources/UiFonts"; cp "$UIX"/fonts/*.ttf "$PROJ/Assets/Resources/UiFonts/"
rm -rf "$OUT"
# hidden: never show an editor window
powershell -NoProfile -Command "\$env:UI_ANIM_DIR='$UIX/anim'; \$env:BUILD_OUT='$(W "$OUT")'; \$env:BUILD_PRODUCT='${BUILD_PRODUCT:-SifasRemaster}';
  \$p = Start-Process -FilePath '$(W "$UNITY")' -WindowStyle Hidden -Wait -PassThru -ArgumentList '-batchmode','-nographics','-quit',
  '-projectPath','\"$(W "$PROJ")\"','-executeMethod','$METHOD','-buildTarget','Win64','-logFile','\"$(W "$LOG")\"'; exit \$p.ExitCode" || urc=$?
grep -aE "error CS|\[BUILD\] result|Shader error|IL2CPP error|BuildFailedException" "$LOG" | sort -u | head -40 || true
# good = the exe is there AND the build reported success (BuildScript exits 1 on a failed result; an exe alone can be a partial build)
{ [ -f "$OUT/SifasRemaster.exe" ] && grep -aq "\[BUILD\] result: Succeeded" "$LOG"; } || { echo "build failed (Unity exit $urc, $LOG), $DEST untouched"; exit 1; }
# a player running from the target locks its files: the delete below would stop half way (set -e) and leave a broken build
if [ -d "$ROOT/$DEST" ] && powershell -NoProfile -Command "\$d = '$(W "$ROOT/$DEST")' + '\'; if (Get-Process | Where-Object { \$_.Path -and \$_.Path.StartsWith(\$d, [StringComparison]::OrdinalIgnoreCase) }) { exit 0 } else { exit 1 }"; then
  echo "a process runs from $DEST: close it, then build again; $DEST untouched"; exit 1
fi
rm -rf "$OUT"/*_BackUpThisFolder_ButDontShipItWithYourGame
mkdir -p "$ROOT/$DEST"
# kept: the data folders (ArcadeStages too: a test build's junction into unity/Build would be emptied through it); any other
# link / junction is only unlinked, never recursed (rm -rf on a junction deletes the target's files)
for x in "$ROOT/$DEST"/*; do [ -e "$x" ] || [ -L "$x" ] || continue; case "$(basename "$x")" in Arcade|ArcadeMV|ArcadeOutfits|ArcadeMembers|ArcadeStages|shots|BakeCache|library) ;; *) if [ -L "$x" ] || powershell -NoProfile -c "if ((Get-Item -LiteralPath '$(cygpath -w "$x")' -Force).LinkType) { exit 0 } else { exit 1 }"; then powershell -NoProfile -c "(Get-Item -LiteralPath '$(cygpath -w "$x")' -Force).Delete()"; else rm -rf "$x"; fi;; esac; done
cp -r "$OUT"/. "$ROOT/$DEST/"; rm -rf "$OUT"
A=notes/arcade_test/hd_chars/scripts/arcphys.json; if [ -d "$ROOT/$DEST/ArcadeOutfits" ] && [ ! -L "$ROOT/$DEST/ArcadeOutfits" ] && [ -f "$ROOT/$A" ]; then cp "$ROOT/$A" "$ROOT/$DEST/ArcadeOutfits/arcphys.json"; echo "arcphys.json -> $DEST/ArcadeOutfits"; fi
A=notes/arcade_test/hd_chars/scripts/hairlinks.json; if [ -d "$ROOT/$DEST/ArcadeOutfits" ] && [ ! -L "$ROOT/$DEST/ArcadeOutfits" ] && [ -f "$ROOT/$A" ]; then cp "$ROOT/$A" "$ROOT/$DEST/ArcadeOutfits/hairlinks.json"; echo "hairlinks.json -> $DEST/ArcadeOutfits"; fi   # the arcade hair link masks (ArcSwingHair.cs, -swingarchair)
# (both copies skipped when ArcadeOutfits is a junction into the installed unity/Build: a test build must not rewrite the installed lists)
echo "installed into $DEST ($METHOD)"
