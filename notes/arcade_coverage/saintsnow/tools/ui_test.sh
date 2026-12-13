#!/usr/bin/env bash
# UiTest of the Saint Snow outfit picker on a test build, hidden (hidden_run.ps1), gate settings copy (never the user's
# settings), deck keys under the -uitest prefix (removed again by dclean). Shots and log in renders/<name>.
# usage: bash ui_test.sh <exe rel to the main checkout> <name> "<uitest steps>"
cd ${SIFAS_DEV:?set SIFAS_DEV to this repository}
EXE=$1; N=$2; ST=$3
D=notes/arcade_test/dance_camera/renders/$N; rm -rf $D; mkdir -p $D; W=$(cygpath -w "$(pwd)/$D")
AF=$D/.args; : > $AF
for a in -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -mute -shotdir "$W" -logFile "$W\\log.txt" \
  -settingsdir '${SIFAS_DEV:?set SIFAS_DEV to this repository}\notes\arcade_test\batch\gate_settings' -uitest "$ST"; do printf '%s\n' "$a" >> $AF; done
powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w notes/arcade_test/batch/hidden_run.ps1)" \
  "$(cygpath -w "$(pwd)/$EXE")" ${TIMEOUT:-400} 1280 720 "$(cygpath -w "$(pwd)/$AF")" > /dev/null 2>&1
echo "exit $?"; rm -f $AF
echo "$N: $(ls $D/*.png 2>/dev/null | wc -l) images, exceptions $(grep -ac Exception $D/log.txt)"
