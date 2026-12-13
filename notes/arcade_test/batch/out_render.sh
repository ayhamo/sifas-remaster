#!/usr/bin/env bash
# Docker -> venv: the sheet runs on the host venv (hostrun.py); the player now runs hidden (hidden_run.ps1) under a player slot, as out_catalog.sh.
# Render of one MV from a build folder with extra player flags (arcade outfits, OUTFITS.md), then a contact sheet + checks
# (hd_chars/scripts/ss_sheet.py). One player.
# usage: bash notes/arcade_test/batch/out_render.sh <live id> <build dir> <out dir> <from s> <to s> <every frames> [player flags...]
#   The MV folder is the one batch/sweep_list.txt names for the live id (SIFAS library or ArcadeMV). Arcade dance: when
#   <build>/Arcade/<live> exists (the song list's Arcade dance setting is on by default). Add -archdtrack <member id> for
#   the close-up checks of that member.
set -e
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W); cd "$ROOT"
MAIN=${SIFAS_DEV:?set SIFAS_DEV to this repository}
source notes/arcade_test/physwork/btslot.sh   # bt_take / bt_release
LIVE=$1; B=$2; O=$3; FROM=$4; TO=$5; EV=$6; shift 6
read -r _ mv _len < <(grep -E "^$LIVE " $MAIN/notes/arcade_test/batch/sweep_list.txt)
case $mv in *:*) ;; *) mv='${SIFAS_DEV:?set SIFAS_DEV to this repository}\unity\Build\library\win\mvs\'$mv ;; esac
BX=$B; [ -d "$ROOT/$B" ] && BX=$ROOT/$B   # build dir: relative to the checkout, or absolute
rm -rf "$O/$LIVE"; mkdir -p "$O/$LIVE"
AF="$O/$LIVE/.args"; : > "$AF"   # hidden player: off-screen host window (hidden_run.ps1) under a player slot (physwork/btslot.sh), as out_catalog.sh
for a in -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -mute -fast \
  -mv "$(cygpath -w "$mv")" -record $EV -recordfrom $FROM -recordto $TO -quit \
  -shotdir "$(cygpath -w "$ROOT/$O/$LIVE")" -logFile "$(cygpath -w "$ROOT/$O/$LIVE")\log.txt" "$@"; do printf '%s\n' "$a" >> "$AF"; done
bt_take
rc=0; powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w notes/arcade_test/batch/hidden_run.ps1)" \
  "$(cygpath -w "$BX/SifasRemaster.exe")" 900 1280 720 "$(cygpath -w "$ROOT/$AF")" > /dev/null 2>&1 || rc=$?
bt_release; rm -f "$AF"; [ $rc = 0 ] || echo "player exit $rc"
A=${O#notes/arcade_test/}
MSYS_NO_PATHCONV=1 ${PYTHON:-python} -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" \
  --map /w="$ROOT/notes/arcade_test" --map /deps= -- /w/hd_chars/scripts/ss_sheet.py /w/$A/$LIVE /w/$A/sheet_$LIVE.png
