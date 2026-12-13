#!/bin/sh
# out (12-08): one hidden arcade viewer capture (song camera, 1280x720, frame-perfect) into this worktree's
# notes/overnight/out_tools/work/cap/<name> (not committed). Same steps as stage_fx/arcade_ref/cap.sh: cap.lock, the viewer's
# settings.json copied before and restored byte-identical after (arcade_truth/tools/viewer_run.sh).
# usage: [CARDS='{"5":20311}'] acap.sh <name> <live> <secs>
T=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_truth
H=$(cd "$(dirname "$0")" && pwd) || exit 1
N=${1:?name}; L=${2:?live}; SECS=${3:?secs}; CARDS=${CARDS:-'{}'}
O=$H/work/cap/$N; [ -e "$O" ] && { echo "$O exists"; exit 1; }; mkdir -p "$O" || exit 1
. "$T/tools/viewer_run.sh"; vr_take
CAM=${CAM:-'{"mode":0,"zoom":1,"fov":30,"autoRotate":0,"smart":0}'}
vr_setview $L "$(cygpath -w "$O")" 1280 720 "$CAM" "$CARDS" '[0,0,0,0,0,0,0,0,0]' \
  '{"encoder":"libx264","container":"mp4","recQuality":90,"recordWholeSong":true,"bgMode":0,"stage":0}' || exit 1
rc=0; powershell -NoProfile -ExecutionPolicy Bypass -File "$T/tools/selftest_run.ps1" -Live $L -Secs $SECS -Mode 0 -TimeoutSec $((SECS * 6 + 240)) -FramePerfect || rc=$?
[ $rc = 0 ] || echo "capture FAILED (selftest_run.ps1 exit $rc)"
vr_restore || rc=1
exit $rc
