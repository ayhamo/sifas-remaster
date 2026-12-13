#!/usr/bin/env bash
# Plain icon shots (-arcoutfitplain) for every installed outfit without icon.png (OUTFITS.md), one player run per group and
# series: the members missing the icon wear the series, the rest of the group a filler outfit (hidden, shots deleted).
# Each run takes a player slot in out_catalog.sh (physwork/btslot.sh). Then out_icons.py on the shots dir.
# usage: bash notes/arcade_test/batch/out_iconshots.sh
cd "$(dirname "$0")/../../.."
C=${SIFAS_DEV:?set SIFAS_DEV to this repository}/unity/Build/ArcadeOutfits
O=notes/arcade_test/outfits_all/icons/shots
for g in mu aq; do
  if [ $g = mu ]; then ALL="1 2 3 4 5 6 7 8 9"; GN="mu's"; LIVE=10089; FS=d001; else ALL="101 102 103 104 105 106 107 108 109"; GN=Aqours; LIVE=11001; FS=d090; fi
  for s in $(for m in $ALL; do for d in $C/c${m}_d*; do [ -f $d/icon.png ] || basename $d | cut -d_ -f2; done; done | sort -u); do
    ids=""; fill=""
    for m in $ALL; do
      if [ -d $C/c${m}_$s ] && [ ! -f $C/c${m}_$s/icon.png ]; then ids=$ids$m,; else fill=$fill$m:$FS,; fi
    done
    [ -n "$ids" ] || continue
    NOSHEET=1 EXTRA=-arcoutfitplain FILL=${fill%,} bash notes/arcade_test/batch/out_catalog.sh unity/BuildArcG $O "$GN" $LIVE 20.0 ${ids%,} $s
  done
done
