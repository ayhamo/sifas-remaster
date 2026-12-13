#!/usr/bin/env bash
# Builds unity/SifasRemaster/Assets/Plugins/x86_64/SifasTexDecode.dll from src/ with mingw-w64 in Docker (nothing installed on the PC).
cd "$(dirname "$0")/../../.." || exit 1
R=$(pwd -W 2>/dev/null || pwd)
mkdir -p unity/SifasRemaster/Assets/Plugins/x86_64
MSYS_NO_PATHCONV=1 docker run --rm -v "$R":/r -w /r/tools/d3d11/texdecode/src debian:bookworm-slim sh -c \
  "apt-get -qq update >/dev/null && apt-get -qq install -y g++-mingw-w64-x86-64 >/dev/null && \
   x86_64-w64-mingw32-g++ -O2 -std=c++11 -shared -static -static-libgcc -static-libstdc++ -D__LITTLE_ENDIAN__ \
     -o /r/unity/SifasRemaster/Assets/Plugins/x86_64/SifasTexDecode.dll sifas_texdecode.cpp etc.cpp unitycrunch.cpp && echo built"
