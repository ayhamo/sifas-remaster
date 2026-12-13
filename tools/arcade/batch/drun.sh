#!/usr/bin/env bash
# usage: bash tools/arcade/batch/drun.sh script.py [args]   host venv (.venv, numpy/pillow/UnityPy), no Docker: tools/pyhost/hostrun.py
# maps the old container paths: /g arcade root, /tools ll3 tools, /bp stage_port, /cat arcade catalog, /slib SIFAS library (the game's copy),
#         /faces notes/arcade_test/faces, /t this folder, /o notes/arcade_test/batch; /deps maps to nothing (venv packages)
P=${PROJECTS_DIR:?set PROJECTS_DIR to the folder holding the game, this repo and the arcade dump}
# DRUN_T / DRUN_O: another checkout's batch scripts and output folder (e.g. a worktree); data and faces stay in the main checkout
# DRUN_B (/b) / DRUN_N (/n): extra folders, e.g. unity/Build/Arcade and a folder for regenerated files; ARC_STAGE_OUT, ARCFK passed on
T=${DRUN_T:-$P/sifas-remaster/tools/arcade/batch}; O=${DRUN_O:-$P/sifas-remaster/notes/arcade_test/batch}
G="$P/lovelivePS4/Love Live! School idol festival ~after school ACTIVITY~"
MSYS_NO_PATHCONV=1 "$P/sifas-remaster/.venv/Scripts/python.exe" -I -X utf8 "$P/sifas-remaster/tools/pyhost/hostrun.py" \
  --map "/g=$G" --map /tools=$P/lovelivePS4/ref/love-live-sif-pc/repository/tools --map /bp=$P/lovelivePS4/stage_port \
  --map "/cat=$P/lovelivePS4/viewer/SIFAC-MVViewer/data" --map "/slib=$P/sifas-remaster/unity/Build/library" \
  --map "/faces=$P/sifas-remaster/notes/arcade_test/faces" --map /deps= --map "/snd=$G/sound" \
  --map "/v=$P/sifas-remaster/tools/arcade/bin" --map "/t=$T" --map "/o=$O" \
  ${DRUN_B:+--map "/b=$DRUN_B"} ${DRUN_N:+--map "/n=$DRUN_N"} --cwd /t -- "$@"
