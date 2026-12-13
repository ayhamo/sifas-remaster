#!/usr/bin/env bash
# Arcade reference skeletons (batch/songs/fk_<music>/arcfk_cNN.npz) for every song in sweep_list.txt that has none: gate_base.sh
# scores palm_added and filters thumb_palm with them (without one, palm_added is not measured and thumb_palm counts the arcade's
# own contacts). Music and lineup from v5_list.txt; songs >= 90000 (arcade-only): music = live - 90000, lineup = the cNN.arcd
# files in unity/Build/Arcade/<live> (SIFAS id -> arcade id: id - 90 above 100; full arcade girls from hd/, see below). usage: [PAR=3] bash fk_all.sh
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
B=notes/arcade_test/batch
job() {
  live=$1
  si=""; read -r mu lu < <(awk -v l=$live '$2 == l { print $1, $3 }' $B/v5_list.txt)
  if [ -z "$mu" ]; then
    [ $live -ge 90000 ] || { echo "$live: no music"; return; }
    mu=$(printf %04d $((live - 90000)))
    # full arcade girls (hd/, e.g. Saint Snow): hd/cNNN_*.arch are their SIFAS slots, hd/cAA_<name>_* textures their arcade ids,
    # paired in sorted order (91900: 104 -> 21 Sarah, 108 -> 22 Leah; 91380: 111 -> 21, 112 -> 22)
    D=unity/Build/Arcade/$live
    hs=$(ls $D/hd 2>/dev/null | sed -n 's/^c\([0-9]*\)_.*\.arch$/\1/p' | sort -un | tr '\n' ' ')
    ha=$(ls $D/hd 2>/dev/null | sed -n 's/^c\([0-9][0-9]\)_[A-Za-z].*\.png$/\1/p' | sort -un | tr '\n' ' ')
    sl=$(ls $D | sed -n 's/^c\([0-9]*\)\.arcd$/\1/p' | sort -n | tr '\n' ' ')
    lu=$(awk -v s="$sl" -v hs="$hs" -v ha="$ha" 'BEGIN { n = split(s, a, " "); split(hs, x, " "); split(ha, y, " ")
      for (i in x) m[x[i] + 0] = y[i] + 0
      for (i = 1; i <= n; i++) { v = a[i] + 0; ar = (v in m) ? m[v] : (v > 100 ? v - 90 : v); printf "%s%d", (i > 1 ? "," : ""), ar; printf "%s%d", (i > 1 ? "," : ""), v > "/dev/stderr" } }' 2> $B/songs/.sif_$live)
    si=$(cat $B/songs/.sif_$live); rm -f $B/songs/.sif_$live
  fi
  compgen -G "$B/songs/fk_$mu/arcfk_c*.npz" > /dev/null && { echo "$live: fk_$mu there"; return; }
  ARCFK=1 bash tools/arcade/batch/drun.sh /t/arc_dance.py $mu /o/songs/fk_$mu $lu $si > $B/songs/fk_$mu.log 2>&1
  n=$(ls $B/songs/fk_$mu/arcfk_c*.npz 2>/dev/null | wc -l)
  echo "$live: fk_$mu $n npz (lineup $lu)"; [ $n -gt 0 ] && rm -f $B/songs/fk_$mu.log
}
export -f job; export B
awk '{ print $1 }' $B/sweep_list.txt | xargs -P ${PAR:-3} -I{} bash -c 'job {}'
