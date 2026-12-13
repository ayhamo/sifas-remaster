#!/usr/bin/env bash
# Docker -> venv: out_vcol.py runs on the host venv through tools/pyhost/hostrun.py (--map = the former mounts, /deps = nothing); no Docker.
# Arcade outline colours (outline_fix.md) for every outfit folder of an ArcadeOutfits dir: hd_chars/scripts/out_vcol.py per
# c<member>_<series> folder (arcade char = member for 1-9, member - 90 for 101-109) that has no vcol.bin yet (FORCE=1: all).
# One background shell per PAR slice. Log lines "<folder> vcol.bin: N meshes, M without colour" / "  no colour <mesh> <nv>" /
# "FAIL <folder>"; summary at the end.
# usage: [PAR=4] [FORCE=1] bash notes/arcade_test/batch/out_vcol.sh <ArcadeOutfits dir> <log file>
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W)
[ -L "$1" ] && { echo "$1 is a link (junction, e.g. a test build into the installed unity/Build): pass the folder it points to"; exit 1; }
D=$(cd "$1" && pwd -W); LOG=$2; PAR=${PAR:-4}
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
PY=PYTHON
A=$ROOT/notes/arcade_test
L=$(cd "$D" && for x in c*_*/; do x=${x%/}; [ -f "$x/$x.arch" ] || continue; [ -z "$FORCE" ] && [ -f "$x/vcol.bin" ] && continue; echo $x; done)
echo "$(echo "$L" | grep -c .) outfits" > "$LOG"
[ -z "$L" ] && exit 0
split() { echo "$L" | awk -v p=$PAR -v k=$1 'NR % p == k'; }
for k in $(seq 0 $((PAR - 1))); do
  part=$(split $k | tr '\n' ' ')
  [ -z "$part" ] && continue
  ( for x in $part; do m=${x%%_*}; m=${m#c}; [ $m -gt 100 ] && m=$((m - 90)); c=$(printf c%02d $m); l="$LOG.$k.tmp"
      MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$ROOT/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /dc="$A/dance_camera" \
        --map /s="$A/hd_chars/scripts" --map /deps= --map /o="$D" -- /s/out_vcol.py $c ${x#*_} /o/$x > "$l" 2>&1 || { echo FAIL $x; tail -3 "$l"; }
      grep -v '^  c\|^  [A-Z]' "$l" | grep -v '^    '; done; rm -f "$LOG.$k.tmp" ) >> "$LOG.$k" 2>&1 &
done
wait
cat "$LOG".* >> "$LOG"; rm -f "$LOG".*
echo "done: $(grep -c 'vcol.bin:' "$LOG") written, $(grep -c '^FAIL' "$LOG") failed, $(grep -c 'no colour' "$LOG") meshes without colour" >> "$LOG"
tail -1 "$LOG"
