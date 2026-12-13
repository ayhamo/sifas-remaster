#!/usr/bin/env bash
# out (12-08): skin8.bin + arcshade.json / .bin sidecars for the song hd arches (MAIN unity/Build/Arcade/<live>/hd/c<sid>_<outfit>.arch).
#   Exports each (arcade char, outfit) once with HD_SONG=- (meshes, skin and materials do not depend on the song), then copies
#   the sidecars as <arch stem>.skin8.bin / .arcshade.json / .arcshade.bin to out_w/data/Arcade/<live>/hd/. ArcHd.ReadSkin8
#   checks every entry's vertex and bone counts against the loaded arch, and drops a mismatching file.
#   Char map as in missing_tex/songarch.txt: c104 / c111 = Sarah (21), c108 / c112 = Leah (22).
# usage: bash notes/overnight/out_tools/songarch_all.sh
WT=$(cd "$(dirname "$0")/../../.." && pwd); cd "$WT"
M=${SIFAS_DEV:?set SIFAS_DEV to this repository}; O=$WT/notes/arcade_test/out_w; mkdir -p $O/stage $O/logs
ex() {  # arcade char, outfit
  local st=$O/stage/s$1_$2; rm -rf $st; mkdir -p $st
  HD_CHAR=$1 HD_ID=$1 HD_OUTFIT=$2 HD_SONG=- HD_OUT=/w/out_w/stage/s$1_$2 WT="$(cygpath -w "$WT")" \
    bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py > $O/logs/s$1_$2.log 2>&1
  if grep -q Traceback $O/logs/s$1_$2.log || [ ! -f $st/arcshade.json ]; then echo "FAIL s$1_$2"; else echo "OK s$1_$2 $(ls $st/*.skin8.bin 2>/dev/null | wc -l)"; fi
}
for p in "21 d200" "21 d217" "21 d260" "22 d200" "22 d217" "22 d260" "1 d004"; do ex $p & done; wait
for a in $M/unity/Build/Arcade/*/hd/*.arch; do
  live=$(basename $(dirname $(dirname $a))); stem=$(basename $a .arch); sid=${stem%%_*}; sid=$((10#${sid#c})); o=${stem#*_}
  case $sid in 104|111) c=21;; 108|112) c=22;; *) c=$sid;; esac
  st=$O/stage/s${c}_$o; d=$O/data/Arcade/$live/hd; mkdir -p $d
  [ -f $st/arcshade.json ] || { echo "NOSTAGE $live $stem"; continue; }
  cp $st/arcshade.json $d/$stem.arcshade.json; cp $st/arcshade.bin $d/$stem.arcshade.bin
  s8=$(ls $st/*.skin8.bin 2>/dev/null | head -1); [ -n "$s8" ] && cp $s8 $d/$stem.skin8.bin
  echo "$live $stem <- s${c}_$o $([ -n "$s8" ] && echo skin8)"
done
