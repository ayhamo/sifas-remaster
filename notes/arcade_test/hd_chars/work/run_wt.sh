#!/usr/bin/env bash
# usage: [HD_* env] bash notes/arcade_test/hd_chars/work/run_wt.sh scripts/hd_export.py
# Docker -> venv: runs on the host venv through tools/pyhost/hostrun.py (--map = the former mounts, /deps = nothing), no Docker.
# Like run.sh, but scripts and output from this checkout (e.g. a worktree, WT = its root): /o = <WT>/notes/arcade_test/hd_chars,
# /dc = <WT>/notes/arcade_test/dance_camera (scripts), /w = <WT>/notes/arcade_test (rw, for HD_OUT=/w/...).
# /ab = <WT>/tools/arcade/batch (arc_facesim.py). Data, deps (/deps), faces (/f) and the 0020 c01.arcd for the hips cross-check (/dcout) come from the main checkout, read-only.
WT=${WT:-$(cd "$(dirname "$0")/../../../.." && pwd)}
A=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_test
G="${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/Love Live! School idol festival ~after school ACTIVITY~"
T=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/ref/love-live-sif-pc/repository/tools
M=${SIFAS_DEV:?set SIFAS_DEV to this repository}   # host venv + hostrun (no Docker); the mounts become --map rewrites
MSYS_NO_PATHCONV=1 "$M/.venv/Scripts/python.exe" -I -X utf8 "$WT/tools/pyhost/hostrun.py" --map /g="$G" --map /t=$T   --map /bp=${SIFAS_DEV:?set SIFAS_DEV to this repository}/tools/arcade/stage_port --map /f=$A/faces --map /deps= --map /dcout=$A/dance_camera/out   --map /o="$WT/notes/arcade_test/hd_chars" --map /dc="$WT/notes/arcade_test/dance_camera" --map /w="$WT/notes/arcade_test" --map /ab="$WT/tools/arcade/batch"   --env HD_ARCD=/dcout/c01.arcd --cwd /o -- "$@"
