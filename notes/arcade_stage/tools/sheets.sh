#!/bin/bash
# Comparison sheets of every stage that has both sides: <work>/sheets/stNNN.png from capstages.sh (orbit: <work>/allst, low:
# <work>/allst_low) and oursviews.sh renders (renders/<prefix>_stNNN). usage: bash sheets.sh <work dir> <our render prefix>
W=$1; P=$2; R=${SIFAS_DEV:?set SIFAS_DEV to this repository}/notes/arcade_test/dance_camera/renders
PY=PYTHON
mkdir -p "$W/sheets"
for d in "$W"/allst/st*; do
  st=$(basename "$d"); [ -f "$d/arcade.mp4" ] && [ -d "$R/${P}_$st" ] || continue
  low=(); [ -f "$W/allst_low/$st/arcade.mp4" ] && low=(--low "$W/allst_low/$st/arcade.mp4")
  "$PY" -I -X utf8 "$(dirname "$0")/stagesheet.py" "$W/sheets/$st.png" "$st" "$d/arcade.mp4" "$R/${P}_$st" "${low[@]}"
done
