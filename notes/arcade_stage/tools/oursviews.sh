#!/bin/bash
# Our side of the stage comparison (capstages.sh is the arcade's): one hidden render per stage of 91380 with -arcstage stNNN and
# the free-orbit test camera (CameraModes -cammode set:<yaw>:<pitch>:<dist>:<x>:<y>:<z>) stepping through fixed views, one per
# 2 song seconds from 20 s, a frame recorded 1 s after each: 8 yaws (0, 45 .. 315) at the viewer orbit of capstages.sh
# (distance 30, pitch 12, target (0, 1.5, 0), fov 40), 2 overhead views (pitch 60 / 85, distance 40), 8 ground views (distance
# 4, pitch -8, target (0, 1.6, 0), fov 50: the low orbit, looking out at the far scenery).
# SONG=<music> plays another arcade MV (default 91380; a song of the stage's group runs its show: e.g. 90150 on mu's stages).
# usage: EXE=<repo-relative exe> [SR=<win path of an -arcstagedir root>] [SONG=<music>] bash oursviews.sh <render name prefix> <stage> ...
#   -> notes/arcade_test/dance_camera/renders/<prefix>_<stage>/rec_*.png (21 .. 55 s, see VIEWS for the order)
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
P=$1; shift
GS=$(cygpath -w "$PWD/notes/arcade_test/batch/gate_settings")
S="20:free;20:fov:40"; t=20
for y in 0 45 90 135 180 225 270 315; do S="$S;$t:set:$y:12:30:0:1.5:0"; t=$((t + 2)); done
S="$S;$t:set:0:60:40:0:0:0"; t=$((t + 2)); S="$S;$t:set:0:85:40:0:0:0"; t=$((t + 2)); S="$S;$t:fov:50"
for y in 0 45 90 135 180 225 270 315; do S="$S;$t:set:$y:-8:4:0:1.6:0"; t=$((t + 2)); done
for st in "$@"; do
  MVDIR="${SIFAS_DEV:?set SIFAS_DEV to this repository}\\unity\\Build\\ArcadeMV\\${SONG:-91380}" TIMEOUT=600 bash notes/arcade_test/dance_camera/render.sh ${P}_$st 21 55 120 \
    -arccam 1 -arcstage $st -settingsdir "$GS" ${SR:+-arcstagedir "$SR"} -cammode "$S"
done
