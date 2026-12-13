#!/usr/bin/env bash
# An arcade-only song whose girls have no SIFAS model (Saint Snow), played on a borrowed SIFAS stage with the girls in full
# arcade HD (ArcHd, notes/arcade_test/SAINT_SNOW.md). nomv_song.sh steps 1-6, then the HD girls (hd_export.py), then install.
# usage: bash tools/arcade/batch/hd_song.sh <music> <donor mv> <place x> <place z> <arcade ids,> <stand-in SIFAS ids,> <outfits,> [build dir]
#   e.g. hd_song.sh 1900 11060_1106003 0.047 1.907 21,22 104,108 d200+d217+d260,d200+d217+d260 unity/BuildSS
#   (an outfit list "a+b+c" exports each; Saint Snow get all three card outfits on every song, 2026-12-02. Physics after it:
#   notes/arcade_test/batch/hd_phys_export.sh. notes/arcade_coverage/saintsnow/tools/ss_export.sh does the same per outfit.)
#   live id = 90000 + music. Stand-ins: donor members the girls take the slot of (their SIFAS bodies are hidden; the UI shows
#   their names). Each girl gets <build>/Arcade/<live>/hd/c<stand-in>_<outfit>.arch, which ArcHd plays from the song list.
#   Outfit "-" = a girl who keeps her SIFAS model (arcade dance only). A SIFAS id the donor does not have gets an extra slot
#   in the player (ArcHd.AddSlots), e.g. 1380 (9 Aqours + Saint Snow on a 9-member donor):
#   hd_song.sh 1380 11036_1103603 0.035 1.844 17,16,19,12,11,15,14,18,13,21,22 107,106,109,102,101,105,104,108,103,111,112 -,-,-,-,-,-,-,-,-,d217,d217 unity/BuildSS
# env: DRUN_O batch output folder (default notes/arcade_test/batch of this checkout; must be under notes/arcade_test).
# Stops before installing when a check fails. Scripts run from this checkout (a worktree works), data from the main checkout.
set -e
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W)
cd "$ROOT"
M=$(printf "%04d" $((10#$1))); DONOR=$2; PX=$3; PZ=$4; ARC=$5; SIF=$6; OUTF=$7; BUILD=${8:-unity/Build}; LIVE=$((90000 + 10#$M))
export DRUN_T=$ROOT/tools/arcade/batch DRUN_O=${DRUN_O:-$ROOT/notes/arcade_test/batch}
O=$DRUN_O; R=tools/arcade/batch/drun.sh; W=${O#$ROOT/notes/arcade_test/}
[ "$W" != "$O" ] || { echo "DRUN_O must be under $ROOT/notes/arcade_test"; exit 1; }
echo "== $M  live $LIVE  girls $ARC as $SIF  outfits $OUTF  donor $DONOR  place $PX $PZ  -> $BUILD"
mkdir -p $O/songs/$M $O/audio
bash $R /t/arc_wav.py $M
bash $R /t/arc_dance.py $M /o/songs/$M $ARC $SIF > $O/songs/$M/dance.log 2>&1 || { tail -5 $O/songs/$M/dance.log; exit 1; }
# under offsets.csv.lock, which audio_offset.py holds while it rewrites the file
n=0; until mkdir $O/audio/offsets.csv.lock 2>/dev/null; do   # 5 minutes, as audio_offset.py (a killed run leaves the lock)
  n=$((n + 1)); [ $n -lt 300 ] || { echo "$O/audio/offsets.csv.lock held for 5 minutes: remove it if no audio_offset.py runs"; exit 1; }; sleep 1
done
grep -q "^$LIVE," $O/audio/offsets.csv || echo "$LIVE,arcade,0.0,1.0,1.0,arcade audio itself (no SIFAS song)" >> $O/audio/offsets.csv
rmdir $O/audio/offsets.csv.lock
bash $R /t/arc_face.py $M /o/songs/$M $ARC - char $LIVE $SIF > $O/songs/$M/face.log 2>&1 || { tail -5 $O/songs/$M/face.log; exit 1; }
bash $R /t/check_song.py $M $LIVE $ARC
if grep -q '"status": "fail"' $O/songs/$M/check.json; then echo "not installed (failed checks)"; exit 2; fi
bash $R /t/arc_stage.py $M /o/songs/$M $LIVE $PX $PZ $DONOR $ARC $SIF
bash $R /t/nomv_manifest.py $DONOR $LIVE $M
# HD girls: the face clock is arc_face.py's chart-header lip clock
# read as JSON: a negative or e-notation lag is a valid value the old grep for [0-9.] could not read
jlag() { ${PYTHON:-python} -I -X utf8 -c "
import json, sys
v = json.load(open(sys.argv[1], encoding='utf-8')).get(sys.argv[2])
print(repr(float(v)) if isinstance(v, (int, float)) else '')" $O/songs/$M/face_check.json $1; }
LAG=$(jlag lip_lag)
[ -n "$LAG" ] || { echo "no lip clock in face_check.json"; exit 1; }
XLAG=$(jlag expr_lag)   # expressions: arcade clock
rm -rf $O/songs/$M/hd
IFS=, read -ra A <<< "$ARC"; IFS=, read -ra S <<< "$SIF"; IFS=, read -ra D <<< "$OUTF"
for k in "${!A[@]}"; do
  [ "${D[$k]}" != "-" ] || continue   # a girl with a SIFAS model (1380: the 9 Aqours): arcade dance on her SIFAS body
  # several outfits of a girl: "d200+d217+d260" (Saint Snow: every card outfit on every song, ArcHd.HdFile picks one;
  # notes/arcade_coverage/saintsnow/NOTES.md). install_song.py replaces hd/ whole, so a re-run must list them all.
  for ou in ${D[$k]//+/ }; do
  HD_CHAR=${A[$k]} HD_ID=${S[$k]} HD_OUTFIT=$ou HD_SONG=$M HD_LAG=$LAG HD_XLAG=$XLAG HD_OUT=/w/$W/songs/$M/hd WT=$ROOT \
    bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py > $O/songs/$M/hd_c${A[$k]}_$ou.log 2>&1 || { tail -5 $O/songs/$M/hd_c${A[$k]}_$ou.log; exit 1; }
  grep -E "^face:|^wrote|unbound" $O/songs/$M/hd_c${A[$k]}_$ou.log
  # per-arch shading data (<stem>.arcshade.json / .bin; hd_export.py writes the outfit-folder names, one per folder)
  rm -f $O/songs/$M/hd/arcshade.json $O/songs/$M/hd/arcshade.bin
  MSYS_NO_PATHCONV=1 ${PYTHON:-python} -I -X utf8 ${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/pyhost/hostrun.py \
    --map /g="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~" --map /t=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools \
    --map /o=$ROOT/notes/arcade_test/hd_chars --map /r=$O/songs/$M/hd --map /deps= -- /o/scripts/arcshade.py outfit /r ${A[$k]} "" c${S[$k]}_$ou.arch
  done
done
# a test build links Arcade / ArcadeMV (or single songs) to the installed unity/Build: never delete or write through a link
for x in $BUILD/Arcade $BUILD/ArcadeMV $BUILD/Arcade/$LIVE $BUILD/ArcadeMV/$LIVE; do [ -L "$x" ] && { echo "$x is a link (junction): install into the folder it points to instead"; exit 1; }; done
# install_song.py: the shared install step (every dance sidecar, stale ones of this song removed, the other steps' files such as
# dofcue_<M>.txt and props kept unless the export rewrites them; built in Arcade/<live>.new, swapped in only when it all worked)
T=$BUILD/Arcade/$LIVE; TM=$BUILD/ArcadeMV/$LIVE
${PYTHON:-python} -I -X utf8 $ROOT/tools/arcade/batch/install_song.py $O/songs/$M $M $T --need stage.txt,$M.hca --hd
# the stand-in MV folder is nomv_manifest.py's alone: a .new copy replaces it whole
rm -rf $TM.new; mkdir -p $TM.new; cp $O/nomv/$LIVE/* $TM.new/; rm -rf $TM; mv $TM.new $TM
echo "installed into $T and $BUILD/ArcadeMV/$LIVE"
