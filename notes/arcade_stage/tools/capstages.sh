#!/bin/sh
# Arcade reference of every stage: one hidden viewer capture per stage (cap.sh STAGE=<id>) with stghook mode 7 (the draw
# sequence: notes/arcade_stage/tools/drawseq.py) and the viewer's free-orbit camera turning around the stage (CAM), so one run
# gives the arcade's frames from every side and the list of stage meshes it draws.
# usage: [CAM='<viewer camera json>'] [SECS=50] sh capstages.sh <out dir> <stage id>[:<live>] ...
#   stage ids as the viewer lists them (1..19, 90, 91, 101..113, 190; the file st%03d); live defaults: 20001 (mu's, ids < 100)
#   and 1380001 (Aqours). Per stage <out>/st<NNN>/{arcade.mp4, stghook.log, cap.log}.
# Needs notes/arcade_stage/hook/stghook.dll (build_stghook.sh). One capture at a time (cap.sh takes cap.lock).
H=$(cd "$(dirname "$0")/.." && pwd)
C=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_test/stage_fx/arcade_ref
OUT=$1; shift
CAM=${CAM:-'{"mode":1,"zoom":1,"fov":40,"autoRotate":12,"smart":0,"distance":30,"pitch":12,"yaw":0,"targetX":0,"targetY":1.5,"targetZ":0}'}
for a in "$@"; do
  id=${a%%:*}; live=${a#*:}; [ "$live" = "$a" ] && { [ "$id" -lt 100 ] && live=20001 || live=1380001; }
  st=$(printf st%03d "$id"); d="$OUT/$st"; mkdir -p "$d/run"
  cp "$H/hook/stghook.dll" "$d/run/"; : > "$d/run/stghook.mode7"
  CAM="$CAM" STAGE=$id INJECT="$(cygpath -w "$(cd "$d/run" && pwd)/stghook.dll")" sh "$H/../arcade_test/stage_fx/arcade_ref/cap.sh" $live ${SECS:-50} > "$d/cap.log" 2>&1
  echo "$st live $live exit $?"
  v=$(ls -t "$C/video/$live/"*.mp4 2>/dev/null | head -1); [ -n "$v" ] && mv "$v" "$d/arcade.mp4"; rmdir "$C/video/$live" 2>/dev/null
  mv "$d/run/stghook.log" "$d/" 2>/dev/null; rm -rf "$d/run"
done
