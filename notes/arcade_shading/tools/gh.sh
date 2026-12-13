#!/bin/sh
# Ghidra 12 headless on the analysed ll3.exe project, read-only (copy of notes/arcade_coverage/render/gh.sh):
# bash notes/arcade_shading/tools/gh.sh <out.c> dec:<rva> refs:<rva> ins:<lo>~<hi>~<regex> ...  (one run at a time)
# a :ro mount of lovelivePS4/scratch/gh/proj aborts ("Project ll3 is read-only"), so this runs on a copy of it (not committed)
P=${SIFAS_DEV:?set SIFAS_DEV to this repository}/.claude/worktrees/agent-a93862e00725e31b7/notes/arcade_shading/gh/proj
S=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_decomp/ghs
W=${SIFAS_DEV:?set SIFAS_DEV to this repository}/.claude/worktrees/agent-a93862e00725e31b7/notes/arcade_shading/c
mkdir -p $W
out=$1; shift
MSYS_NO_PATHCONV=1 docker run --rm -e MAXMEM=2G -v ghidra12:/opt/ghidra -v $S:/s:ro -v $P:/w -v $W:/out eclipse-temurin:25-jdk sh -c "/opt/ghidra/support/analyzeHeadless /w ll3 -process ll3.exe -readOnly -noanalysis -scriptPath /s -postScript Dk2.java /out/$out $* > /out/run.log 2>&1"
grep -E "ERROR|Exception" $W/run.log | head -5; wc -l $W/$out
