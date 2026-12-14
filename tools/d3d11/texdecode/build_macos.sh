#!/usr/bin/env bash
# Builds unity/SifasRemaster/Assets/Plugins/macOS/libSifasTexDecode.dylib (macOS player, user 12-13): arm64 + x86_64 in one
# universal file, macOS 11 or newer. Cross-compiled on the PC with Zig (pip install ziglang; it brings clang, libc++ and the
# macOS headers, and ad-hoc signs arm64 output as Apple Silicon requires); fatmacho.py joins the two (lipo is Mac-only).
set -e
cd "$(dirname "$0")/../../.."
PY=${PYTHON:-$([ -x .venv/Scripts/python.exe ] && echo .venv/Scripts/python.exe || echo python)}
export ZIG_GLOBAL_CACHE_DIR="$PWD/.zig-cache" ZIG_LOCAL_CACHE_DIR="$PWD/.zig-cache"   # on this drive, not the user profile
OUT=unity/SifasRemaster/Assets/Plugins/macOS; mkdir -p "$OUT"
T=$(mktemp -d -p "$PWD/tools/d3d11/texdecode" .mac.XXXX); trap 'rm -rf "$T"' EXIT
for a in aarch64 x86_64; do
  "$PY" -m ziglang c++ -target $a-macos.11.0 -O2 -std=c++11 -shared -fvisibility=hidden -D__LITTLE_ENDIAN__ -Wl,-install_name,@rpath/libSifasTexDecode.dylib -g0 -s \
    -o "$T/$a.dylib" tools/d3d11/texdecode/src/sifas_texdecode.cpp tools/d3d11/texdecode/src/etc.cpp tools/d3d11/texdecode/src/unitycrunch.cpp
done
"$PY" -I tools/d3d11/texdecode/fatmacho.py "$OUT/libSifasTexDecode.dylib" "$T/aarch64.dylib" "$T/x86_64.dylib"
