#!/usr/bin/env bash
# Runs tools/arcade/batch/nomv_song.sh for every song in nomv_list.txt (nomv_list.py), 4 at a time, skipping songs already
# in unity/Build/ArcadeMV. Per-song log in songs/<music>/nomv.log, summary in nomv_all.log.
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch
one() { m=$(printf %04d $((10#$1))); mkdir -p $B/songs/$m
  if bash tools/arcade/batch/nomv_song.sh $1 $2 $3 $4 > $B/songs/$m/nomv.log 2>&1; then r=ok; else r="FAIL $?"; fi
  echo "$m $r $(tail -1 $B/songs/$m/nomv.log)" >> $B/nomv_all.log; }
export -f one; export B
while read -r m d x z live; do [ -d unity/Build/ArcadeMV/$live ] || echo "$m $d $x $z"; done < $B/nomv_list.txt | xargs -r -P 4 -L 1 bash -c 'one "$@"' _
echo done >> $B/nomv_all.log
