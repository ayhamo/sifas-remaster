#!/usr/bin/env bash
# Arcade shading data (hd_chars/scripts/arcshade.py) for every outfit folder of an ArcadeOutfits dir, plus arcshade_lights.json.
# Only adds files (arcshade.json / .bin, pass textures not there yet, mostly into _shared); the .arch and textures stay.
# usage: [PAR=6] bash notes/arcade_shading/tools/shade_all.sh <ArcadeOutfits dir> [log dir]
# A folder whose run fails is listed as FAIL (its log kept in <log dir>).
D=$(cd "$1" && pwd -W); L=${2:-$(dirname "$0")/../logs}; mkdir -p "$L"; L=$(cd "$L" && pwd -W); PAR=${PAR:-6}
S=$(cd "$(dirname "$0")/../../arcade_test/hd_chars" && pwd -W)
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
P=${SIFAS_DEV:?set SIFAS_DEV to this repository}
run() { MSYS_NO_PATHCONV=1 "$P/.venv/Scripts/python.exe" -I -X utf8 "$P/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T --map /o="$S" --map /deps= -- /o/scripts/arcshade.py "$@"; }
one() { local o=$1; run outfit "$D/$o" > "$L/$o.log" 2>&1 && ! grep -q "Traceback" "$L/$o.log" && echo "OK $o" || echo "FAIL $o"; }
export -f run one; export D L S G T P
run lights "$D" "$P/notes/arcade_test/batch/inventory.csv" > "$L/_lights.log" 2>&1 && echo "OK lights" || echo "FAIL lights"
ls "$D" | grep -E '^c[0-9]+_d[0-9]+$' | xargs -P "$PAR" -I{} bash -c 'one {}'
