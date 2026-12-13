#!/usr/bin/env bash
# Docker -> venv: the sheet runs on the host venv (hostrun.py); the player now runs hidden (hidden_run.ps1) under a player slot, as out_catalog.sh.
# Full-song render of an arcade-HD song (Saint Snow) from a build folder, as the song list plays it (no -arcade / -archd),
# then a contact sheet + checks (hd_chars/scripts/ss_sheet.py). One player.
# usage: bash notes/arcade_test/batch/ss_render.sh <live id> <build dir> <out dir> [track id, default 104] [every frames, default 240]
set -e
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W); cd "$ROOT"
source notes/arcade_test/physwork/btslot.sh   # bt_take / bt_release
LIVE=$1; B=$2; O=$3; TR=${4:-104}; EV=${5:-240}
BX=$B; [ -d "$ROOT/$B" ] && BX=$ROOT/$B   # build dir: relative to the checkout, or absolute
rm -rf "$O/$LIVE"; mkdir -p "$O/$LIVE"
LEN=$(grep -o '^length [0-9.]*' "$BX/Arcade/$LIVE/stage.txt" | cut -d' ' -f2) || true
[ -n "${LEN%.*}" ] || { echo "no 'length' line in $BX/Arcade/$LIVE/stage.txt: not rendered"; exit 1; }
AF="$O/$LIVE/.args"; : > "$AF"   # hidden player: off-screen host window (hidden_run.ps1) under a player slot (physwork/btslot.sh), as out_catalog.sh
for a in -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -mute -fast \
  -mv "$(cygpath -w "$BX/ArcadeMV/$LIVE")" -record $EV -recordfrom 2 -recordto ${LEN%.*} -quit \
  -shotdir "$(cygpath -w "$ROOT/$O/$LIVE")" -logFile "$(cygpath -w "$ROOT/$O/$LIVE")\log.txt" -archdtrack $TR; do printf '%s\n' "$a" >> "$AF"; done
bt_take
rc=0; powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w notes/arcade_test/batch/hidden_run.ps1)" \
  "$(cygpath -w "$BX/SifasRemaster.exe")" 900 1280 720 "$(cygpath -w "$ROOT/$AF")" > /dev/null 2>&1 || rc=$?
bt_release; rm -f "$AF"; [ $rc = 0 ] || echo "player exit $rc"
A=${O#notes/arcade_test/}
MSYS_NO_PATHCONV=1 ${PYTHON:-python} -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" \
  --map /w="$ROOT/notes/arcade_test" --map /deps= -- /w/hd_chars/scripts/ss_sheet.py /w/$A/$LIVE /w/$A/sheet_$LIVE.png
