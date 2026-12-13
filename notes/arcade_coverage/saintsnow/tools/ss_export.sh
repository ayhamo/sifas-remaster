#!/usr/bin/env bash
# Saint Snow: every outfit of theirs (d200, d217, d260; the census in ../NOTES.md) for every song that plays them, as arcade HD
# girls (hd_export.py with the song's dance and face, the same exporter and arguments as tools/arcade/batch/hd_song.sh), plus
# their physics (phys_export.py / coll_export.py, as batch/hd_phys_export.sh) and the arch packed (szpack, as installed).
# Nothing in unity/Build is written: everything goes to <work>/<live>/hd (the files to stage into <Build>/Arcade/<live>/hd).
#   step 1 (lags):   arc_face.py of the song into <work>/face/<music> (face_check.json: lip_lag / expr_lag; not installed)
#   step 2 (export): one girl x outfit x song: hd_export.py -> <work>/raw/<music>/<stem>.arch + textures + arcshade
#   step 3 (phys):   phys / coll of that arch -> <work>/<live>/hd/<stem>/phys.json + coll.json
#   step 4 (pack):   szpack the arch into <work>/<live>/hd/<stem>.arch, the textures and arcshade copied next to it
# usage: bash ss_export.sh <work dir under notes/arcade_test of this checkout> <music> <outfit> [<outfit> ...]
#   e.g. bash ss_export.sh notes/arcade_test/ss_hd 1930 d200      (smoke test: the installed combination, compare with it)
set -e
WT=$(cd "$(dirname "$0")/../../../.." && pwd -W); cd "$WT"
M=${SIFAS_DEV:?set SIFAS_DEV to this repository}; PY=$M/.venv/Scripts/python.exe
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
S=$WT/notes/arcade_test/hd_chars/scripts
WK=$1; MU=$(printf "%04d" $((10#$2))); shift 2; LIVE=$((90000 + 10#$MU))
W=${WK#notes/arcade_test/}; [ "$W" != "$WK" ] || { echo "work dir must be under notes/arcade_test"; exit 1; }
# the girls as hd_song.sh exported them (SAINT_SNOW.md): 1380 Sarah / Leah on the extra slots 111 / 112 of the 9 Aqours,
# 1900-1940 on the stand-ins 104 (Sarah) / 108 (Leah)
if [ "$MU" = 1380 ]; then ARC=17,16,19,12,11,15,14,18,13,21,22; SIF=107,106,109,102,101,105,104,108,103,111,112; IDS="21:111 22:112"
else ARC=21,22; SIF=104,108; IDS="21:104 22:108"; fi
mkdir -p "$WK/face/$MU" "$WK/raw/$MU" "$WK/$LIVE/hd" "$WK/logs"
if [ ! -f "$WK/face/$MU/face_check.json" ]; then
  DRUN_N=$WT/$WK bash $M/tools/arcade/batch/drun.sh /t/arc_face.py $MU /n/face/$MU $ARC - char $LIVE $SIF > "$WK/logs/face_$MU.log" 2>&1 || { tail -5 "$WK/logs/face_$MU.log"; exit 1; }
fi
jlag() { "$PY" -I -X utf8 -c "
import json, sys
v = json.load(open(sys.argv[1], encoding='utf-8')).get(sys.argv[2])
print(repr(float(v)) if isinstance(v, (int, float)) else '')" "$WK/face/$MU/face_check.json" $1; }
LAG=$(jlag lip_lag); XLAG=$(jlag expr_lag)
[ -n "$LAG" ] && [ -n "$XLAG" ] || { echo "no lip / expression clock in face_check.json"; exit 1; }
echo "== $MU live $LIVE lip_lag $LAG expr_lag $XLAG"
for ser in "$@"; do
  for p in $IDS; do
    a=${p%%:*}; id=${p##*:}; stem=c${id}_$ser; lg="$WK/logs/${MU}_c${a}_$ser.log"
    HD_CHAR=$a HD_ID=$id HD_OUTFIT=$ser HD_SONG=$MU HD_LAG=$LAG HD_XLAG=$XLAG HD_OUT=/w/$W/raw/$MU WT=$WT \
      bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py > "$lg" 2>&1 || { tail -5 "$lg"; exit 1; }
    grep -q "Traceback\|no texture" "$lg" && { echo "FAIL $stem (see $lg)"; exit 1; }
    [ -f "$WK/raw/$MU/$stem.arch" ] || { echo "FAIL $stem: no arch"; exit 1; }
    # physics: the exporters take a folder c<member>_<series> holding <folder>.arch, member = our id of arcade char a (c21 -> 111)
    f=c$((a + 90))_$ser; rm -rf "$WK/raw/.p/$f"; mkdir -p "$WK/raw/.p/$f"; cp "$WK/raw/$MU/$stem.arch" "$WK/raw/.p/$f/$f.arch"
    for x in phys_export.py coll_export.py; do
      MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$M/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /s="$S" \
        --map /out="$WT/$WK/raw/.p" --map /deps= -- /s/$x /out $f >> "$lg" 2>&1 || { tail -5 "$lg"; exit 1; }
    done
    grep -q "^$f OK" "$lg" || { echo "FAIL $stem phys (see $lg)"; exit 1; }
    mkdir -p "$WK/$LIVE/hd/$stem"; mv "$WK/raw/.p/$f/phys.json" "$WK/raw/.p/$f/coll.json" "$WK/$LIVE/hd/$stem/"; rm -rf "$WK/raw/.p/$f"
    # shading: hd_export.py writes the outfit-folder names arcshade.json / .bin (one per folder); a song's hd folder holds
    # several archs, so each gets its own <stem>.arcshade.json / .bin (arcshade.py outfit <dir> <arc id> "" <arch>)
    rm -f "$WK/raw/$MU/arcshade.json" "$WK/raw/$MU/arcshade.bin"
    MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$M/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /o="$WT/notes/arcade_test/hd_chars" \
      --map /r="$WT/$WK/raw/$MU" --map /deps= -- /o/scripts/arcshade.py outfit /r $a "" $stem.arch >> "$lg" 2>&1 || { tail -5 "$lg"; exit 1; }
    # the arch packed as installed (szpack, lossless; PackedFile reads it), the textures and shading data next to it
    cp "$WK/raw/$MU/$stem.arch" "$WK/$LIVE/hd/"
    "$PY" -I -X utf8 tools/arcade/szpack.py packin "$WK/$LIVE/hd" --names $stem.arch >> "$lg" 2>&1 || { tail -5 "$lg"; exit 1; }
    cp "$WK/raw/$MU/$stem.arcshade.json" "$WK/raw/$MU/$stem.arcshade.bin" "$WK/$LIVE/hd/"
    cp -n "$WK/raw/$MU"/*.png "$WK/$LIVE/hd/"
    echo "$LIVE hd/$stem <- c$a $ser: $(grep -E '^wrote|^face:' "$lg" | tr '\n' ' ')"
  done
done
rmdir "$WK/raw/.p" 2>/dev/null || true
