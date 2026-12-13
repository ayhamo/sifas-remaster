#!/bin/bash
# Hidden smoke test of the Linux player (user 12-13) in Docker: Debian + Xvfb + Mesa llvmpipe (software OpenGL, slow but
# real GL 4.5). Player = $APP (default unity/BuildLinux), the game data folders of the installed game mounted read-only
# next to it. Steps: song select, Solo filter shot, then Daring!! (90500: arcade song, donor Takaramonos) played into the MV.
# Shots + Player.log go to notes/linux/smoke/. Image sifas-linux-run is built once (apt: xvfb, mesa, X libs).
# Usage: [SETTINGS=<settings.json>] [TIMEOUT=s] bash notes/linux/smoketest.sh [steps]   (players run with -mute)
set -e
export MSYS_NO_PATHCONV=1
P0=${SIFAS_DEV:?set SIFAS_DEV to this repository}; G=${SIFAS_GAME:?set SIFAS_GAME to the game folder}
APP=${APP:-$P0/unity/BuildLinux}; OUTD=$P0/notes/linux/smoke
STEPS=${1:-fclear,wait:3,shot:select,sort,wait:1.5,ftab:filter,wait:0.5,fcond:12:10,wait:0.5,fok,wait:3,shot:solo,fclear,wait:2,live:90500,wait:1,mv,wait:3,shot:deck,play,wait:40,shot:mv1,wait:20,shot:mv2,quit}
EXE=$(cd "$APP" && ls *.x86_64 | head -1); [ -n "$EXE" ] || { echo "no .x86_64 in $APP"; exit 1; }
if ! docker image inspect sifas-linux-run >/dev/null 2>&1; then
  docker build -t sifas-linux-run - <<'EOF'
FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends xvfb xauth libgl1 libgl1-mesa-dri libglu1-mesa \
    libxcursor1 libxrandr2 libxi6 libxinerama1 libxss1 libasound2 libpulse0 libgtk-3-0 ca-certificates && rm -rf /var/lib/apt/lists/*
EOF
fi
rm -rf "$OUTD"; mkdir -p "$OUTD/settings"
cp "${SETTINGS:-$P0/notes/arcade_test/batch/gate_settings/settings.json}" "$OUTD/settings/settings.json" 2>/dev/null || true
V=""; for d in Arcade ArcadeMV ArcadeMembers ArcadeOutfits ArcadeStages library; do V="$V -v $G/$d:/app/$d:ro"; done
chmod +x "$APP/$EXE" 2>/dev/null || true
docker rm -f sifas-linux-smoke >/dev/null 2>&1 || true   # a run killed earlier leaves its container
docker run --rm --name sifas-linux-smoke -v "$APP:/app" $V -v "$OUTD:/out" -e LIBGL_ALWAYS_SOFTWARE=1 -e SDL_AUDIODRIVER=dummy \
  sifas-linux-run bash -c "chmod +x /app/$EXE; cd /app && timeout ${TIMEOUT:-1200} xvfb-run -a -s '-screen 0 1280x720x24' ./$EXE -screen-width 1280 -screen-height 720 -screen-fullscreen 0 -mute \
  -uitest '$STEPS' -shotdir /out -settingsdir /out/settings -logFile /out/player.log; echo player exit \$?" || echo "docker exit $?"
grep -aE "\[UI\] list|\[MV\]|\[POST\]|Exception|error|DllNotFound|not found" "$OUTD/player.log" | head -40
ls "$OUTD"
