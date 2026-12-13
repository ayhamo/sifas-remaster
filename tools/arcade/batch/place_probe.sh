#!/usr/bin/env bash
# Stage placement of a ported song (its arcade formation fitted onto its own SIFAS stage, ArcPlace.FitPlacement), for
# songs that borrow that stage (arc_stage.py place x z). usage: place_probe.sh <SIFAS live from batch/sweep_list.txt>
# Appends "<live> <x> <z> <rms> <samples>" to notes/arcade_test/batch/place.txt.
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch; live=$1
read -r _ mv _ < <(grep -E "^$live " $B/sweep_list.txt)
L='${SIFAS_DEV:?set SIFAS_DEV to this repository}\unity\Build\library\win\mvs'
case $mv in *:*) ;; *) mv=$(printf '%s\%s' "$L" $mv) ;; esac
MVDIR=$mv bash notes/arcade_test/dance_camera/render.sh "place_$live" 1 1 600 > /dev/null 2>&1
R=notes/arcade_test/dance_camera/renders/place_$live
l=$(grep -a "\[ARC\] placement: SIFAS" $R/log.txt | head -1)
rm -rf "notes/arcade_test/dance_camera/renders/place_${live:?}"
v=$(echo "$l" | sed -nE 's/.*\+ \(([-0-9.]+), ([-0-9.]+)\) m, rms ([0-9.]+) m over ([0-9]+).*/\1 \2 \3 \4/p')
# only a parsed placement goes into place.txt: a failed render (no placement line) used to append a bare id or the raw line
[ -n "$v" ] || { echo "$live: no placement in the player log (render failed?)"; exit 1; }
echo "$live $v" >> $B/place.txt
