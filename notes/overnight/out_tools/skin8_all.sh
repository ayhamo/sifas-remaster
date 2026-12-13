#!/usr/bin/env bash
# out (12-08): hd_export.py (HD_SONG=-) for every outfit folder of MAIN's ArcadeOutfits into a stage under this worktree, then
#   check that the .arch is byte-identical to the installed one (unpacked), and keep the new data: skin8.bin (8 influences)
#   and arcshade.json / .bin (dbl, missing-texture registers) in out_w/data/ArcadeOutfits/<folder>/. Stage folders deleted.
# usage: [PAR=8] bash notes/overnight/out_tools/skin8_all.sh [folder ...]
WT=$(cd "$(dirname "$0")/../../.." && pwd); cd "$WT"
M=${SIFAS_DEV:?set SIFAS_DEV to this repository}; PY=$M/.venv/Scripts/python.exe
O=$WT/notes/arcade_test/out_w; mkdir -p $O/stage $O/logs $O/data/ArcadeOutfits
one() {
  local f=$1; local m=${f%%_*}; m=${m#c}; local s=${f#*_}; local c=$m; [ $m -gt 100 ] && c=$((m - 90))
  local st=$O/stage/$f lg=$O/logs/$f.log; rm -rf $st; mkdir -p $st
  HD_CHAR=$c HD_ID=$m HD_OUTFIT=$s HD_SONG=- HD_OUT=/w/out_w/stage/$f WT="$(cygpath -w "$WT")" \
    bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py > $lg 2>&1
  local a=$st/c$(printf %02d $m)_$s
  if grep -q Traceback $lg || [ ! -f $a.arch ]; then echo "FAIL $f export"; return; fi
  if ! "$PY" -I -X utf8 -c "import sys; sys.path.insert(0, sys.argv[3]); import szpack; a = open(sys.argv[1], 'rb').read(); b = open(sys.argv[2], 'rb').read(); b = szpack.unpack_bytes(b) if b[:4] == b'SZPK' else b; sys.exit(a != b)" "$a.arch" "$M/unity/Build/ArcadeOutfits/$f/$f.arch" "$M/tools/arcade"; then echo "DIFF $f arch"; return; fi
  mkdir -p $O/data/ArcadeOutfits/$f
  local k=; [ -f $a.skin8.bin ] && cp $a.skin8.bin $O/data/ArcadeOutfits/$f/skin8.bin && k=skin8
  cp $st/arcshade.json $st/arcshade.bin $O/data/ArcadeOutfits/$f/
  rm -rf $st; echo "OK $f $k"
}
export -f one; export O M PY WT
if [ $# -gt 0 ]; then printf '%s\n' "$@"; else ls $M/unity/Build/ArcadeOutfits | grep -E '^c[0-9]+_d[0-9]+$'; fi | xargs -P ${PAR:-8} -I{} bash -c 'one {}'
