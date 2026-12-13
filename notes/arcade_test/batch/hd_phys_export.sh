#!/usr/bin/env bash
# Physics data for the song-hd girls (Arcade/<live>/hd/c<slot>_<series>.arch: Saint Snow on 91380 / 919x0, ArcHd's -archd path):
# phys_export.py + coll_export.py, the same exporters as every ArcadeOutfits folder (out_export.sh), written to
# <DEST>/<live>/hd/<arch stem>/phys.json + coll.json (ArcHd.Attach hands that folder to ArcSwing.Attach).
# The arcade character of an arch: its slot id when that is a full arcade girl (111 -> c21 Sarah, 112 -> c22 Leah: id - 90),
# else (a stand-in slot, 91900: c104 / c108) the hd/cAA_<name>_* texture ids paired with the arch slots in sorted order, as
# fk_all.sh pairs them. The exporters take a folder c<member>_<series> holding <folder>.arch; a hard link of the song's arch
# is made under that name in a work folder (deleted at the end), so nothing in the installed data is written.
# usage: bash hd_phys_export.sh <DEST> <live> [<live> ...]     (DEST: a staging folder, never unity/Build)
# (2026-12-01: run for 10011 91380 91900 91910 91930 91940, every song with an hd folder)
set -e
ROOT=$(cd "$(dirname "$0")/../../.." && pwd -W); M=${SIFAS_DEV:?set SIFAS_DEV to this repository}
DEST=$1; shift
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
PY=$M/.venv/Scripts/python.exe; S=$ROOT/notes/arcade_test/hd_chars/scripts
WK=$DEST/.work; rm -rf "$WK"; mkdir -p "$WK"
for live in "$@"; do
  D=$M/unity/Build/Arcade/$live/hd
  hs=$(ls "$D" | sed -n 's/^c\([0-9]*\)_.*\.arch$/\1/p' | sort -un | tr '\n' ' ')
  ha=$(ls "$D" | sed -n 's/^c\([0-9][0-9]\)_[A-Za-z].*\.png$/\1/p' | sort -un | tr '\n' ' ')
  i=0
  for s in $hs; do
    i=$((i + 1)); aid=$(echo $ha | cut -d' ' -f$i)
    if [ $s -gt 110 ]; then aid=$((s - 90)); fi
    for a in "$D"/c${s}_*.arch; do
      # our folder id of arcade char aid (phys_export.py: id < 100 is the char itself, else id - 90): c01-c09 -> 1-9, c11-c22 -> 101-112
      stem=$(basename "$a" .arch); ser=${stem#*_}; aid=$((10#$aid)); mid=$aid; [ $aid -gt 9 ] && mid=$((aid + 90)); f=c${mid}_$ser
      rm -rf "$WK/$f"; mkdir -p "$WK/$f"
      powershell -NoProfile -c "New-Item -ItemType HardLink -Path '$(cygpath -w "$WK/$f/$f.arch")' -Target '$(cygpath -w "$a")' | Out-Null"
      for x in phys_export.py coll_export.py; do
        MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$M/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /s="$S" \
          --map /out="$WK" --map /deps= -- /s/$x /out $f
      done
      mkdir -p "$DEST/$live/hd/$stem"; mv "$WK/$f/phys.json" "$WK/$f/coll.json" "$DEST/$live/hd/$stem/"
      echo "$live hd/$stem <- arcade c$aid $ser"
      rm -f "$WK/$f/$f.arch"; rmdir "$WK/$f"
    done
  done
done
rmdir "$WK"
