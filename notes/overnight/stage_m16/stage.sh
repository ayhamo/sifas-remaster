#!/bin/bash
# m16 data staging into unity/Build. usage: stage.sh plan | stage | restore
# plan: writes manifest.txt (src<TAB>dst); stage: backs up each existing dst into notes/overnight/install/backup_m16_data/<dst>,
# lists new files in added.txt, then copies; restore: copies the backups back and deletes the added files.
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
G=notes/overnight/stage_m16; B=notes/overnight/install/backup_m16_data; MF=$G/manifest.txt; AD=$B/added.txt
case "$1" in
plan)
  : > $MF
  printf '%s\t%s\n' notes/arcade_coverage/night_c/staged/song_table.json unity/Build/Arcade/song_table.json >> $MF
  printf '%s\t%s\n' $G/f_monitor/monitors.json unity/Build/ArcadeStages/_monitor/monitors.json >> $MF
  grep -E '^(DIFF|NEW) ' $G/e/ss_diff.txt | awk '{print $2}' | while read f; do
    l=${f%%/*}; r=${f#*/}; printf '%s\t%s\n' $G/e/ss_e/$f unity/Build/Arcade/$l/$r >> $MF; done
  grep -E '^(DIFF|NEW) ' $G/e/oe_diff.txt | awk '{print $2}' | while read f; do
    printf '%s\t%s\n' $G/e/oe_dest/$f unity/Build/ArcadeOutfits/$f >> $MF; done
  for d in $G/stages_final/st*; do s=$(basename $d)
    for f in arcstage.json arcstage.bin; do printf '%s\t%s\n' $d/$f unity/Build/ArcadeStages/$s/$f >> $MF; done; done
  wc -l < $MF; while IFS=$'\t' read s d; do [ -f "$s" ] || echo "MISSING SRC $s"; done < $MF ;;
stage)
  [ -e $B ] && { echo "$B exists, refusing"; exit 1; }
  mkdir -p $B; : > $AD
  while IFS=$'\t' read s d; do
    if [ -f "$d" ]; then mkdir -p "$B/$(dirname "$d")" && cp -p "$d" "$B/$d" || { echo "backup failed $d"; exit 1; }
    else echo "$d" >> $AD; fi
  done < $MF
  while IFS=$'\t' read s d; do mkdir -p "$(dirname "$d")" && cp "$s" "$d" || { echo "copy failed $d"; exit 1; }; done < $MF
  n=0; while IFS=$'\t' read s d; do cmp -s "$s" "$d" || { echo "MISMATCH $d"; n=$((n+1)); }; done < $MF
  echo "staged $(wc -l < $MF) files, new $(wc -l < $AD), mismatches $n" ;;
restore)
  ( cd $B && find unity -type f ) | while read d; do cp -p "$B/$d" "$d"; done
  while read d; do rm -f "$d"; done < $AD
  echo restored ;;
esac
