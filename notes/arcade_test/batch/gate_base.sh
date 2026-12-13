#!/usr/bin/env bash
# Gate dumps (BAKE_PLAN.md): per-frame dump of each song, sweep.py + flick.py + contact.py + gate_check.py (the song's dof / face /
# stage files and the player log; compare/check_<prefix>_<live>.json, baseline.py cmp fails on its errors), dump deleted afterwards.
# usage: [EXTRA="-archandgap 0"] gate_base.sh <prefix> <live> [<live> ...]
#   Every dump runs with -arcclip 1 (cloth clipping rows, measure/clip/CLIP.md): compare/clip.py writes
#   compare/clip_<prefix>_<live>.json from the player log, and baseline.py cmp judges it against baseline_clip.json. CLIP=0 leaves
#   the flag out (that song's clip rows are then reported as not measured). Read-only: no motion or sweep row changes.
#   PAR players at a time (default 2); host venv via tools/pyhost/hostrun.py, no Docker; results in measure/compare/{sweep,flick,contact}_<prefix>_<live>.json, summary in batch/gate_<prefix>_<live>.log.
#   palm_added needs the arcade skeleton: batch/songs/fk_<music>/arcfk_cNN.npz (ARCFK=1 bash tools/arcade/batch/drun.sh
#   /t/arc_dance.py <music> /o/songs/fk_<music> <lineup>; music and lineup from batch/v5_list.txt).
#   ARC=<abs data folder> scores against another Arcade data folder (default unity/Build/Arcade; e.g. a build's own folder with
#   finger-scale sidecars). TOOLS=<abs compare folder> scores with that folder's sweep / flick / contact (a worktree's), on these
#   dumps and into this measure/compare (MEASURE_ROOT). One process per song (compare/gate_song.py: each member's dump loaded once
#   for the three tools, same JSON). SWEEP= (one sweep.py in place of measure/compare/sweep.py) is gone: that sweep read its own
#   folder's ../remaster (no dumps there), and flick / contact imported the main sweep.load whatever SWEEP said.
#   CHECK=<abs folder with gate_check.py> / CS=<abs Assets/Scripts>: the data / log check of another checkout (a worktree's
#   face line types, its scripts' error messages); default this checkout's.
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch; MS=notes/arcade_test/measure; P=$1; shift
one() {
  live=$1
  # no result of an earlier run with this prefix may stay: a tool that fails now leaves no file, and baseline.py cmp fails on that
  rm -f $MS/compare/{sweep,flick,contact,check,clip}_${P}_$live.json
  # -arcclip 1: the cloth clipping rows (ArcBodyCheck, measure/clip/CLIP.md); CLIP=0 leaves it out
  cl="-arcclip 1"; [ "$CLIP" = 0 ] && cl=""
  bash $MS/work/th_dump.sh $live $P $cl $EXTRA
  mu=$(awk -v l=$live '$2 == l { print $1 }' $B/v5_list.txt); [ -z "$mu" ] && [ $live -ge 90000 ] && mu=$(printf %04d $((live - 90000))); fk=""; [ -n "$mu" ] && compgen -G "$B/songs/fk_$mu/arcfk_c*.npz" > /dev/null && fk=":/s/fk_$mu"
  R=${SIFAS_DEV:?set SIFAS_DEV to this repository}
  hp() { MSYS_NO_PATHCONV=1 $R/.venv/Scripts/python.exe -I -X utf8 $R/tools/pyhost/hostrun.py --map /m=$R/$MS --map /arc=${ARC:-$R/unity/Build/Arcade} --map /t=${TOOLS:-$R/$MS/compare} --env MEASURE_ROOT=/m --map /s=$R/$B/songs --map /cs=${CS:-$R/unity/SifasRemaster/Assets/Scripts} --map /gc=${CHECK:-$R/$MS/compare} --map /deps= -- "$@"; }
  { hp /t/gate_song.py ${P}_$live:$live$fk
    hp /gc/gate_check.py --scripts /cs --data /arc/$live --log /m/remaster/${P}_$live/player_log.txt --out /m/compare/check_${P}_$live.json;
    hp /t/clip.py /m/remaster/${P}_$live /m/compare/clip_${P}_$live.json; } > $B/gate_${P}_$live.log 2>&1
  rm -rf "$MS/remaster/${P:?}_${live:?}"
}
export -f one; export B MS P EXTRA ARC TOOLS CHECK CS CLIP
FLAG=${FLAG:-$B/.sweep_running}; touch $FLAG   # FLAG: own flag file when another sweep runs (it removes it at the end)
powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w $B/minimize_players.ps1)" "$(cygpath -w $FLAG)" &
printf '%s\n' "$@" | xargs -r -P ${PAR:-2} -I{} bash -c 'one {}'
rm -f $FLAG
for l in "$@"; do cat $B/gate_${P}_$l.log; done   # this run's lives only (not the logs of an earlier run with this prefix)
