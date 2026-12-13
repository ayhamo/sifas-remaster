#!/usr/bin/env bash
# One arcade song with no SIFAS MV of its own, played on a borrowed SIFAS stage (no_mv_test.md; 90360 was made by hand
# this way). usage: bash tools/arcade/batch/nomv_song.sh <arcade music id> <donor mv folder, e.g. 10046_1004603> <place x> <place z>
#   live id = 90000 + music (0360 -> 90360, Special 6010 -> 96010). place = the donor stage's offset (place_probe.sh).
# 1 audio (arc_wav.py: music.awb stream by name; Specials use their base song's audio)  2 dance + camera (arc_dance.py)
# 3 face (arc_face.py, chart-header lip clock, no SIFAS lips)  4 checks + offset.txt (check_song.py)  5 stage cues (arc_stage.py)
# 6 stand-in MV (nomv_manifest.py)  7 copy to unity/Build/Arcade/<live> and unity/Build/ArcadeMV/<live>.
# Stops before step 7 when a check fails.
set -e
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch; R=tools/arcade/batch/drun.sh
M=$(printf "%04d" $((10#$1))); DONOR=$2; PX=$3; PZ=$4; LIVE=$((90000 + 10#$M))   # 10#: 0360 is decimal 360, not octal
# the inventory row on the host venv (was a Docker python); a failed lookup stops here (set -e on the assignment)
LINEUP=$(${PYTHON:-python} -I -X utf8 -c "
import csv, sys
r = next(r for r in csv.DictReader(open(sys.argv[1], encoding='utf-8')) if int(r['music']) == int(sys.argv[2]))
print(r['lineup'].replace(' ', ','))" $B/inventory.csv $((10#$M)))
echo "== $M  live $LIVE  lineup $LINEUP  donor $DONOR  place $PX $PZ"
mkdir -p $B/songs/$M
bash $R /t/arc_wav.py $M
bash $R /t/arc_dance.py $M /o/songs/$M $LINEUP > $B/songs/$M/dance.log 2>&1 || { tail -5 $B/songs/$M/dance.log; exit 1; }
# the arcade audio itself: no offset against it (one line per live id; parallel runs append single lines)
# under offsets.csv.lock, which audio_offset.py holds while it rewrites the file
mkdir -p $B/audio
n=0; until mkdir $B/audio/offsets.csv.lock 2>/dev/null; do   # 5 minutes, as audio_offset.py (a killed run leaves the lock)
  n=$((n + 1)); [ $n -lt 300 ] || { echo "$B/audio/offsets.csv.lock held for 5 minutes: remove it if no audio_offset.py runs"; exit 1; }; sleep 1
done
grep -q "^$LIVE," $B/audio/offsets.csv || echo "$LIVE,arcade,0.0,1.0,1.0,arcade audio itself (no SIFAS song)" >> $B/audio/offsets.csv
rmdir $B/audio/offsets.csv.lock
bash $R /t/arc_face.py $M /o/songs/$M $LINEUP - char $LIVE > $B/songs/$M/face.log 2>&1 || { tail -5 $B/songs/$M/face.log; exit 1; }
bash $R /t/check_song.py $M $LIVE
if grep -q '"result": "fail"' $B/songs/$M/check.json; then echo "not copied (failed checks)"; exit 2; fi
bash $R /t/arc_stage.py $M /o/songs/$M $LIVE $PX $PZ $DONOR
bash $R /t/nomv_manifest.py $DONOR $LIVE $M
# install_song.py: the shared install step (every dance sidecar, stale ones of this song removed, dofcue / props kept)
D=unity/Build/Arcade/$LIVE; mkdir -p unity/Build/ArcadeMV/$LIVE
${PYTHON:-python} -I -X utf8 tools/arcade/batch/install_song.py $B/songs/$M $M $D --need stage.txt,$M.hca
cp $B/nomv/$LIVE/* unity/Build/ArcadeMV/$LIVE/
echo "copied to $D and unity/Build/ArcadeMV/$LIVE"
