#!/usr/bin/env bash
# Before / after renders for the sheets: every scenario twice (switch off, -arcshading 1), hidden players via render.sh,
# into notes/arcade_test/dance_camera/renders/shs_<name>_off|on. PAR pairs at a time.
# usage: [PAR=3] [EXE=unity/BuildShade/SifasRemaster.exe] bash notes/arcade_shading/tools/render_pairs.sh [scenario names...]
P=${SIFAS_DEV:?set SIFAS_DEV to this repository}; M=$P/unity/Build/library/win/mvs
export EXE=${EXE:-unity/BuildShade/SifasRemaster.exe}
MUSE="1:d017,2:d024,3:d027,4:d001,5:d033,6:d010,7:d050,8:d019,9:d055"
D004="1:d004,2:d004,3:d004,4:d004,5:d004,6:d004,7:d004,8:d004,9:d004"
D016="1:d016,2:d016,3:d016,4:d016,5:d016,6:d016,7:d016,8:d016,9:d016"
AQ="101:d109,102:d117,103:d090,104:d101,105:d106,106:d110,107:d111,108:d112,109:d113"
# name | mv | from to every | args
SC=(
"d004_wide|10014_1001403|30 80 600|-arcoutfit $D004 -arcdance 1 -arccam 1"
"d004_close|10014_1001403|30 80 600|-arcoutfit $D004 -arcdance 1 -arccam 0 -cammode 0:follow:1"
"muse_bright|10003_1000301|30 80 600|-arcoutfit $MUSE -arcdance 1 -arccam 1"
"aqours_wide|11017_1101703|30 80 600|-arcoutfit $AQ -arcdance 1 -arccam 1"
"aqours_close|11017_1101703|30 80 600|-arcoutfit $AQ -arcdance 1 -arccam 0 -cammode 0:follow:2"
"dark_snow|10011_1001103|30 80 600|-arcoutfit $D004 -arcdance 1 -arccam 1"
"angelic_d016|10009_1000901|30 80 600|-arcoutfit $D016 -arcdance 1 -arccam 1"
)
one() {
  IFS='|' read -r n mv t a <<< "$1"
  for s in off on; do
    x=""; [ $s = on ] && x="-arcshading 1" || x="-arcshading 0"
    MVDIR="$(cygpath -w $M/$mv)" bash $P/notes/arcade_test/dance_camera/render.sh shs_${n}_$s $t $a $x
  done
}
export -f one; export P M
sel=("$@")
for s in "${SC[@]}"; do
  n=${s%%|*}
  if [ ${#sel[@]} -eq 0 ] || [[ " ${sel[*]} " == *" $n "* ]]; then printf '%s\0' "$s"; fi
done | xargs -0 -P "${PAR:-3}" -I{} bash -c 'one "$@"' _ {}
