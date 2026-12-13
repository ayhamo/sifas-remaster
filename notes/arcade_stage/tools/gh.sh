#!/bin/sh
# Ghidra 12 headless on a copy of the analysed ll3.exe project (lovelivePS4/scratch/gh/proj -> notes/arcade_stage/gh/proj, not
# committed), read-only: bash notes/arcade_stage/tools/gh.sh <out.c> dec:<rva> refs:<rva> ...  (one run at a time)
H=$(cd "$(dirname "$0")/.." && pwd -W)
S=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_decomp/ghs
mkdir -p "$H/c"
out=$1; shift
MSYS_NO_PATHCONV=1 docker run --rm -e MAXMEM=2G -v ghidra12:/opt/ghidra -v $S:/s:ro -v "$H/gh/proj":/w -v "$H/c":/out eclipse-temurin:25-jdk sh -c "/opt/ghidra/support/analyzeHeadless /w ll3 -process ll3.exe -readOnly -noanalysis -scriptPath /s -postScript Dk2.java /out/$out $* > /out/run.log 2>&1"
grep -E "ERROR|Exception" "$H/c/run.log" | head -5; wc -l "$H/c/$out"
