#!/usr/bin/env bash
# Run one of this folder's scripts on the host venv with the arcade mounts (tools/arcade/batch/drun.sh; /n = this folder).
# usage: bash notes/arcade_coverage/saintsnow/tools/run.sh <script.py> [args]
H=$(cd "$(dirname "$0")" && pwd -W)
s=$1; shift
DRUN_N="$H" bash ${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/arcade/batch/drun.sh "/n/$s" "$@"
