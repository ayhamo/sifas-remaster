#!/bin/sh
# print decompiled functions by rva from the efx_rt decompiles (main checkout) and this folder's c/: fn.sh rva...
H=$(cd "$(dirname "$0")/.." && pwd)
for r in "$@"; do
  for f in /d/Programs/Projects/sifas-remaster-dev/notes/arcade_coverage/efx_rt/c/*.c "$H"/c/*.c; do
    [ -f "$f" ] || continue
    out=$(awk -v R="rva $r " 'index($0,"// =====")==1{p=index($0,R)>0} p' "$f")
    if [ -n "$out" ]; then echo "$out"; break; fi
  done
done
