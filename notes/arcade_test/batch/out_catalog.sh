#!/usr/bin/env bash
# Docker -> venv: the sheet step runs on the host venv through tools/pyhost/hostrun.py; no Docker.
# Outfit picture catalogue (OUTFITS.md): for each series of a group one player run of a song with all 9 members, every member
# in that series' arcade outfit, -arcoutfitshots <sec> (each girl alone, frontal, then quit), then out_catalog.py makes the
# sheet. One player at a time, each run inside the off-screen host window (hidden_run.ps1: no window, no focus) and under
# a player slot (physwork/btslot.sh: _lock.1-10 of the main checkout, waited for; only the slot taken is released). EXTRA = more player args (e.g. "-arcswing 1"). SHEET = sheet file name.
# FILL = "<id>:<series>,..": outfits for the members not in <member ids> (a series they all have), so they are hidden in the
# shots too (a shot hides only arcade-outfit members); their own shots are deleted after the run.
# NOSHEET=1: shots only (icons: EXTRA="-arcoutfitplain" gives out_<id>_k.png / _w.png for out_icons.py).
# usage: [EXTRA=..] [FILL=..] [SHEET=catalog.png] bash notes/arcade_test/batch/out_catalog.sh <build dir> <shots dir> <group name> <live id> <sec> <member ids> <series...>
set -e
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W); cd "$ROOT"
MAIN=${SIFAS_DEV:?set SIFAS_DEV to this repository}
source notes/arcade_test/physwork/btslot.sh   # two player slots: bt_take / bt_release (bt.lock or bt2.lock)
B=$1; O=$2; G=$3; LIVE=$4; SEC=$5; IDS=$6; shift 6
BX=$B; [ -d "$ROOT/$B" ] && BX=$ROOT/$B   # build dir: relative to the checkout, or absolute
read -r _ mv _len < <(grep -E "^$LIVE " $MAIN/notes/arcade_test/batch/sweep_list.txt)
case $mv in *:*) ;; *) mv='${SIFAS_DEV:?set SIFAS_DEV to this repository}\unity\Build\library\win\mvs\'$mv ;; esac
for ser in "$@"; do   # not "s": btslot.sh bt_take loops over s
  D="$O/$ser"; rm -rf "${D:?}"; mkdir -p "$D"
  L=$(for m in ${IDS//,/ }; do printf "%s:%s," $m $ser; done)${FILL:+$FILL,}
  AF="$D/.args"; : > "$AF"
  for a in -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -mute -fast -mv "$(cygpath -w "$mv")" \
    -arcdance 0 -arccam 0 -arcoutfit "${L%,}" -arcoutfitshots $SEC -shotdir "$(cygpath -w "$ROOT/$D")" \
    -logFile "$(cygpath -w "$ROOT/$D")\log.txt" $EXTRA; do printf '%s\n' "$a" >> "$AF"; done
  bt_take
  rc=0; powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w notes/arcade_test/batch/hidden_run.ps1)" \
    "$(cygpath -w "$BX/SifasRemaster.exe")" 600 1280 720 "$(cygpath -w "$ROOT/$AF")" > /dev/null 2>&1 || rc=$?
  bt_release; rm -f "$AF"
  for f in ${FILL//,/ }; do rm -f "$D/out_${f%%:*}.png" "$D/out_${f%%:*}_k.png" "$D/out_${f%%:*}_w.png"; done
  [ $rc = 0 ] || echo "player exit $rc ($ser)"
  echo "$ser shots $(ls $D/out_*.png 2>/dev/null | wc -l) exceptions $(grep -c Exception $D/log.txt)"
done
[ -z "$NOSHEET" ] || exit 0   # plain icon shots (EXTRA=-arcoutfitplain): no sheet, out_icons.py cuts them
A=${O#notes/arcade_test/}
MSYS_NO_PATHCONV=1 ${PYTHON:-python} -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" \
  --map /c=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/viewer/SIFAC-MVViewer/data --map /w="$ROOT/notes/arcade_test" --map /deps= -- \
  /w/hd_chars/scripts/out_catalog.py "$G" /w/$A /c/catalog.json /w/$A/${SHEET:-catalog.png} $IDS
