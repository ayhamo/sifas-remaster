#!/bin/sh
# Headless Ghidra, read-only, on lovelivePS4/scratch/gh/proj (ll3.exe). usage: gh.sh <out.c> keys...  (keys: see Dk.java)
P=${ARCADE_ROOT:?set ARCADE_ROOT to your arcade dump folder}/scratch/gh
W=${SIFAS_DEV:?set SIFAS_DEV to this repository}/.worktrees/saintsnow/notes/arcade_test/hd_chars/work/coll
out=$1; shift
MSYS_NO_PATHCONV=1 docker run --rm -v ghidra12:/opt/ghidra -v $W/ghs:/s:ro -v $P/proj:/w -v $W/gh:/out eclipse-temurin:25-jdk sh -c "/opt/ghidra/support/analyzeHeadless /w ll3 -process ll3.exe -readOnly -noanalysis -scriptPath /s -postScript Dk.java /out/$out $* > /out/run.log 2>&1"
grep -E "ERROR|Exception" $W/gh/run.log | head -5; wc -l $W/gh/$out
