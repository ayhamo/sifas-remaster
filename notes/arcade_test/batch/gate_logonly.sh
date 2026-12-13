#!/usr/bin/env bash
# Log-only gate for the SIFAS library MVs the dance gate does not play (every MV folder in sifas-remaster/library/win/mvs except
# the one per song in sweep_list.txt): each plays to its end once (one recorded frame there, hidden player) with the player
# args in EXTRA, then compare/gate_check.py checks its log (managed exceptions, tagged Debug.LogError lines). There is no arcade
# data to score these against. A run without its last frame did not reach the end (crash or timeout).
# usage: [PAR=n] [EXTRA="..."] gate_logonly.sh <prefix> [<mv folder name> ...]   (no names: all of them)
#   -> measure/compare/check_<prefix>_<mv>.json, summary in batch/logonly_<prefix>.txt (one line per MV: ok / errors / no end)
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch; MS=notes/arcade_test/measure; P=$1; shift
L=${SIFAS_DEV:?set SIFAS_DEV to this repository}/unity/Build/library/win/mvs
one() {
  mv=$1; R=${SIFAS_DEV:?set SIFAS_DEV to this repository}
  wav=$(sed -n 's/.*"bgm_file": *"\([^"]*\)".*/\1/p' $L/$mv/manifest.json)
  len=$($R/.venv/Scripts/python.exe -I -X utf8 -c "import wave,sys;w=wave.open(sys.argv[1]);print(int(w.getnframes()/w.getframerate()))" "$L/$mv/$wav" 2>/dev/null)
  [ -z "$len" ] && { echo "$mv no-audio" >> $B/logonly_$P.txt; return; }
  end=$((len - 1)); N=lo_${P}_$mv; D=notes/arcade_test/dance_camera/renders/$N
  MVDIR="$(cygpath -w $L/$mv)" TIMEOUT=900 bash notes/arcade_test/dance_camera/render.sh $N $end $end 600 -ssaa 1 $EXTRA > /dev/null 2>&1
  MSYS_NO_PATHCONV=1 $R/.venv/Scripts/python.exe -I -X utf8 $R/$MS/compare/gate_check.py --scripts $R/unity/SifasRemaster/Assets/Scripts \
    --log $R/$D/log.txt --out $R/$MS/compare/check_${P}_$mv.json > /dev/null 2>&1
  e=$($R/.venv/Scripts/python.exe -I -X utf8 -c "import json,sys;print(len(json.load(open(sys.argv[1]))['errors']))" $MS/compare/check_${P}_$mv.json)
  # dance MVs record their last frame; movie and audio-only entries (no dance, no frame recorder) log "[MV] finished" instead
  if ls $D/rec_*.png > /dev/null 2>&1 || grep -q '^\[MV\] finished' $D/log.txt 2>/dev/null; then r=end; else r=no-end; fi
  echo "$mv $r errors=$e" >> $B/logonly_$P.txt
  if [ "$r" = end ] && [ "$e" = 0 ]; then rm -rf "$D"; else rm -f $D/rec_*.png; mv -f $D/log.txt $MS/compare/log_${P}_$mv.txt; rm -rf "$D"; fi
}
export -f one; export B MS P EXTRA L
FLAG=${FLAG:-$B/.sweep_running}; touch $FLAG
powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w $B/minimize_players.ps1)" "$(cygpath -w $FLAG)" &
if [ $# -gt 0 ]; then printf '%s\n' "$@"; else ls $L | grep -vxFf <(awk '{ n = split($2, a, "/"); print a[n] }' $B/sweep_list.txt); fi | xargs -r -P ${PAR:-2} -I{} bash -c 'one {}'
rm -f $FLAG
