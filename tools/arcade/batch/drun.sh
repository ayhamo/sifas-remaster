#!/usr/bin/env bash
# usage: bash tools/arcade/batch/drun.sh script.py [args]   host Python (numpy/pillow/UnityPy, tools/requirements.txt), no Docker: tools/pyhost/hostrun.py
# maps the old container paths: /g arcade root, /tools ll3 tools, /bp stage_port, /cat arcade catalog, /slib SIFAS library (the game's copy),
#         /faces notes/arcade_test/faces, /t this folder, /o notes/arcade_test/batch; /deps maps to nothing (packages come from the Python install)
# Paths (12-13, after the game / dev split): DEV is this repository (found from this script), the rest come from
#   ARCADE_ROOT  folder holding the arcade dump, ref/love-live-sif-pc and viewer/SIFAC-MVViewer (default ../lovelivePS4 next to DEV)
#   SIFAS_GAME   the game folder whose library/ is read as /slib (default ../sifas-remaster next to DEV)
#   ${PYTHON:-python}       interpreter (default DEV/.venv if present, else python)
DEV=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && { pwd -W 2>/dev/null || pwd; })
A=${ARCADE_ROOT:-$DEV/../lovelivePS4}; GAME=${SIFAS_GAME:-$DEV/../sifas-remaster}
PY=${PYTHON:-$([ -x "$DEV/.venv/Scripts/python.exe" ] && echo "$DEV/.venv/Scripts/python.exe" || echo python)}
# DRUN_T / DRUN_O: another checkout's batch scripts and output folder (e.g. a worktree); data and faces stay in the main checkout
# DRUN_B (/b) / DRUN_N (/n): extra folders, e.g. the game's Arcade folder and a folder for regenerated files; ARC_STAGE_OUT, ARCFK passed on
T=${DRUN_T:-$DEV/tools/arcade/batch}; O=${DRUN_O:-$DEV/notes/arcade_test/batch}
G="$A/Love Live! School idol festival ~after school ACTIVITY~"
MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$DEV/tools/pyhost/hostrun.py" \
  --map "/g=$G" --map "/tools=$A/ref/love-live-sif-pc/repository/tools" --map "/bp=$DEV/tools/arcade/stage_port" \
  --map "/cat=$A/viewer/SIFAC-MVViewer/data" --map "/slib=$GAME/library" \
  --map "/faces=$DEV/notes/arcade_test/faces" --map /deps= --map "/snd=$G/sound" \
  --map "/v=$DEV/tools/arcade/bin" --map "/t=$T" --map "/o=$O" \
  ${DRUN_B:+--map "/b=$DRUN_B"} ${DRUN_N:+--map "/n=$DRUN_N"} --cwd /t -- "$@"
