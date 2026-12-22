#!/usr/bin/env bash
# Docker -> venv (hostrun.py, no Docker; /x = --map rewrites). usage: bash work/run.sh script.py [args]  -- game data read-only at /g, ll3 tools at /t, hd_chars at /o
H=${H:-$(cd "$(dirname "$0")/.." && pwd -W)}   # this checkout's hd_chars (scripts, work/deps)
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
PY=PYTHON; HR=${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/pyhost/hostrun.py
MSYS_NO_PATHCONV=1 "$PY" -I -X utf8 "$HR" --map /g="$G" --map /t=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools \
  --map /bp=${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/arcade/stage_port --map /f=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_test/faces \
  --map /dc=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_test/dance_camera --map /o=$H --map /ab=${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/arcade/batch --map /deps= --cwd /o -- "$@"
