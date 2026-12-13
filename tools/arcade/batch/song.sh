#!/usr/bin/env bash
# One song, step 1 (data): bash tools/arcade/batch/song.sh <arcade music id, e.g. 20 or 1010>
# 1 dance + camera (arc_dance.py)  2 audio offset (audio_offset.py match, if missing)  3 SIFAS lip dump (player -dumplip)
# 4 arcade face (arc_face.py, lip clock measured)  5 checks + offset.txt (check_song.py)  6 copy to unity/Build/Arcade/<SIFAS live>
# Stops before step 6 when a check fails. Needs the player built (unity/Build) and inventory/music table/audio index made.
set -e
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch; R=tools/arcade/batch/drun.sh
M=$(printf "%04d" $((10#$1)))   # 10#: 0020 is decimal 20, not octal
# the inventory row on the host venv (was a Docker python); a failed lookup stops here (set -e on the assignment)
ROW=$(${PYTHON:-python} -I -X utf8 -c "
import csv, sys
r = next((r for r in csv.DictReader(open(sys.argv[1], encoding='utf-8')) if int(r['music']) == int(sys.argv[2])), None)
print(r['sifas_live'], r['lineup'].replace(' ', ',')) if r else None" $B/inventory.csv $((10#$M)))
read LIVE LINEUP <<<"$ROW"
[ -n "$LIVE" ] || { echo "music $1: no SIFAS song"; exit 1; }
echo "== $M  SIFAS $LIVE  lineup $LINEUP"
mkdir -p $B/songs/$M
bash $R /t/arc_dance.py $M /o/songs/$M $LINEUP > $B/songs/$M/dance.log 2>&1 || { tail -5 $B/songs/$M/dance.log; exit 1; }
grep -q "^$LIVE," $B/audio/offsets.csv 2>/dev/null || bash $R /t/audio_offset.py match $LIVE
MV=$(ls -d ${SIFAS_DEV:?set SIFAS_DEV to this repository}/unity/Build/library/win/mvs/${LIVE}_* 2>/dev/null | head -1)
LIP=$B/songs/$M/sifas_lip.txt
if [ -n "$MV" ] && [ ! -s $LIP ]; then
  # hidden player (off-screen host window, hidden_run.ps1) under a player slot (physwork/btslot.sh). -dumplip appends, so it
  # writes to .part, which becomes sifas_lip.txt only after a clean exit: a killed run leaves no partial dump behind
  source notes/arcade_test/physwork/btslot.sh
  AF=$B/songs/$M/.args; rm -f $LIP.part; : > $AF
  for a in -screen-fullscreen 0 -screen-width 640 -screen-height 360 -mute -fast -mv "$(cygpath -w $MV)" -record 60 \
    -recordfrom 1 -recordto 1 -quit -shotdir "$(cygpath -w $B/songs/$M)" -logFile "$(cygpath -w $B/songs/$M/player.log)" \
    -dumplip "$(cygpath -w $LIP.part)"; do printf '%s\n' "$a" >> $AF; done
  bt_take
  rc=0; powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w notes/arcade_test/batch/hidden_run.ps1)" \
    "$(cygpath -w unity/Build/SifasRemaster.exe)" 300 640 360 "$(cygpath -w $AF)" > /dev/null 2>&1 || rc=$?
  bt_release; rm -f $AF $B/songs/$M/rec_*.png
  if [ $rc = 0 ] && [ -s $LIP.part ]; then mv $LIP.part $LIP; else rm -f $LIP.part; echo "lip dump failed (player exit $rc): no SIFAS lips"; fi
fi
RULE=char
bash $R /t/arc_face.py $M /o/songs/$M $LINEUP $([ -s $LIP ] && echo /o/songs/$M/sifas_lip.txt || echo -) "$RULE" $LIVE > $B/songs/$M/face.log 2>&1 || { tail -5 $B/songs/$M/face.log; exit 1; }
bash $R /t/check_song.py $M $LIVE
if grep -q '"result": "fail"' $B/songs/$M/check.json; then echo "not copied (failed checks)"; exit 2; fi
# install_song.py: the shared install step (c*.arcd + .arcs / .arct, .arcc, .arci, face, offset; stale sidecars of this song
# removed, no part of an older lineup left; dofcue / props / stage.txt of other steps kept unless the export rewrites them)
D=unity/Build/Arcade/$LIVE
${PYTHON:-python} -I -X utf8 tools/arcade/batch/install_song.py $B/songs/$M $M $D
echo "copied to $D"
