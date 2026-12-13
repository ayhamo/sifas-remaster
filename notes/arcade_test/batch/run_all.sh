#!/usr/bin/env bash
# Runs song.sh for every music id in todo.txt, 4 at a time; per-song log in songs/<id>/run.log, summary in run_all.log
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch
one() { m=$(printf %04d $((10#$1))); mkdir -p $B/songs/$m; if bash tools/arcade/batch/song.sh $1 > $B/songs/$m/run.log 2>&1; then r=ok; else r="FAIL $?"; fi; echo "$m $r $(tail -1 $B/songs/$m/run.log)" >> $B/run_all.log; }
export -f one; export B
rm -f $B/run_all.log
xargs -P 4 -n 1 bash -c 'one "$@"' _ < <(tr ' ' '\n' < $B/todo.txt | grep .)
echo done >> $B/run_all.log
