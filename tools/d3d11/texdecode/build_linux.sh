#!/usr/bin/env bash
# Builds unity/SifasRemaster/Assets/Plugins/x86_64/libSifasTexDecode.so (Linux / SteamOS player) from src/ in Docker.
# Debian bookworm, libstdc++ / libgcc static: needs glibc 2.35 or newer (objdump below prints the highest version used).
cd "$(dirname "$0")/../../.." || exit 1
R=$(pwd -W 2>/dev/null || pwd)
mkdir -p unity/SifasRemaster/Assets/Plugins/x86_64
MSYS_NO_PATHCONV=1 docker run --rm -v "$R":/r -w /r/tools/d3d11/texdecode/src debian:bookworm-slim sh -c \
  "apt-get -qq update >/dev/null && apt-get -qq install -y --no-install-recommends g++ binutils >/dev/null && \
   g++ -O2 -std=c++11 -shared -fPIC -fvisibility=hidden -static-libgcc -static-libstdc++ -D__LITTLE_ENDIAN__ \
     -o /r/unity/SifasRemaster/Assets/Plugins/x86_64/libSifasTexDecode.so sifas_texdecode.cpp etc.cpp unitycrunch.cpp && echo built && objdump -T /r/unity/SifasRemaster/Assets/Plugins/x86_64/libSifasTexDecode.so | grep -o \"GLIBC_[0-9.]*\" | sort -uV | tail -1 && objdump -T /r/unity/SifasRemaster/Assets/Plugins/x86_64/libSifasTexDecode.so | grep sifas_"
