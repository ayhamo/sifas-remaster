#!/usr/bin/env bash
# Docker -> venv: hd_export.py (via run_wt.sh), phys_export.py and coll_export.py run on the host venv through tools/pyhost/hostrun.py; no Docker.
# Export arcade outfits (OUTFITS.md) into the canonical folder: for each "<member> <arcade id> <series> ok" line of the list
# (hd_chars/scripts/out_index.py list) whose folder is not there yet: hd_export.py (HD_SONG=-) into a stage folder,
# .arch renamed to the folder name, then phys_export.py + coll_export.py on the stage, then the folder moved into DEST.
# An outfit whose export fails (exit code, Traceback, "no texture") stays out of DEST; its log is kept in <work>/logs.
# usage: [PAR=4] bash notes/arcade_test/batch/out_export.sh <list file> <DEST ArcadeOutfits dir> <work dir under notes/arcade_test>
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W); cd "$ROOT"
LIST=$1; DEST=$2; WK=$3; PAR=${PAR:-4}
[ -L "$DEST" ] && { echo "$DEST is a link (junction, e.g. a test build into the installed unity/Build): pass the folder it points to"; exit 1; }
A=$ROOT/notes/arcade_test
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
PY=PYTHON
mkdir -p "$A/$WK/stage" "$A/$WK/logs"
one() {   # <member> <arcade id> <series>
  local m=$1 c=$2 s=$3 o=c$1_$3; local st="$A/$WK/stage/$o" lg="$A/$WK/logs/$o.log"
  rm -rf "$st"
  HD_CHAR=$c HD_ID=$m HD_OUTFIT=$s HD_SONG=- HD_OUT=/w/$WK/stage/$o WT="$ROOT" \
    bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py > "$lg" 2>&1
  local rc=$?
  if [ $rc != 0 ] || grep -q "Traceback\|no texture" "$lg" || [ ! -f "$st/c$(printf %02d $m)_$s.arch" ]; then
    echo "FAIL $o rc $rc"; return; fi
  [ -f "$st/$o.arch" ] || mv "$st/c$(printf %02d $m)_$s.arch" "$st/$o.arch"
  MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /s="$A/hd_chars/scripts" \
    --map /out="$A/$WK/stage" --map /deps= -- /s/phys_export.py /out $o >> "$lg" 2>&1 &&
  MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /s="$A/hd_chars/scripts" \
    --map /out="$A/$WK/stage" --map /deps= -- /s/coll_export.py /out $o >> "$lg" 2>&1
  rc=$?
  if [ $rc != 0 ] || grep -q "Traceback" "$lg" || ! grep -q "^$o OK" "$lg" || [ ! -f "$st/phys.json" ] || [ ! -f "$st/coll.json" ]; then
    echo "FAIL $o phys/coll rc $rc"; return; fi
  mv "$st" "$DEST/$o" && echo "OK $o"
}
export -f one; export A WK ROOT G T PY DEST
awk '$4 == "ok"' "$LIST" | while read -r m c s _; do [ -d "$DEST/c${m}_$s" ] || echo "$m $c $s"; done |
  xargs -P "$PAR" -L 1 bash -c 'one $0 $1 $2'
