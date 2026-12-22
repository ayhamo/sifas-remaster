#!/bin/bash
# out renders: hidden players of unity/Build_out (this WT) through _mgate.sh, settings copy of gate_settings in work/settings.
# usage: [MV=10089_1008901] orender.sh <name> <from s> <to s> <every 60 Hz frames> [player args...]
# -> MAIN/notes/arcade_test/dance_camera/renders/out_<name>/
M=${SIFAS_DEV:?set SIFAS_DEV to this repository}
H=$(cd "$(dirname "$0")" && pwd) || exit 1
WT=$(cd "$H/../../.." && pwd)
N=$1; shift
EXE=.claude/worktrees/$(basename "$WT")/unity/Build_out/SifasRemaster.exe MINCOMMIT=6144 MAXCPU=97 TIMEOUT=900 \
  MVDIR="${SIFAS_DEV:?set SIFAS_DEV to this repository}\\unity\\Build\\library\\win\\mvs\\${MV:-10089_1008901}" \
  $M/notes/arcade_test/batch/_mgate.sh 1 bash $M/notes/arcade_test/dance_camera/render.sh "out_$N" "$@" \
  -settingsdir "$(cygpath -w "$H/work/settings")"
