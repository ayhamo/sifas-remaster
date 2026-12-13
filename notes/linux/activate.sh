#!/usr/bin/env bash
# Activate Unity Personal inside the persistent "sifas-linux" container (Linux / SteamOS builds, notes/linux/README.md).
# Run it yourself, it asks for your Unity account; nothing is stored except Unity's own license files (volume sifas-linux-license):
#   docker exec -it sifas-linux bash /work/notes/linux/activate.sh
set -euo pipefail
ULF=/root/.local/share/unity3d/Unity/Unity_lic.ulf
if [ -f "$ULF" ] && [ "${1:-}" != "--force" ]; then echo "Already activated ($ULF). Use --force to redo."; exit 0; fi
# The Personal serial is stored base64-encoded in DeveloperData of the Windows license file (mounted read-only at /seed).
SERIAL=$(grep DeveloperData /seed/Unity_lic.ulf | sed -E 's/.*Value="([^"]+)".*/\1/' | base64 --decode | tr -c 'A-Z0-9-' '\n' | grep -oE '[A-Z0-9]{2}(-[A-Z0-9]{4}){5}' | head -1 || true)
[ -n "$SERIAL" ] && echo "Using the Personal serial from your Windows license file (masked): ${SERIAL:0:2}-****" || echo "No serial in the Windows license file: trying without one"
read -rp  "Unity account email: " UNITY_EMAIL
read -rsp "Unity account password: " UNITY_PASSWORD; echo
unity-editor -batchmode -nographics -quit -logFile /tmp/activate.log -username "$UNITY_EMAIL" -password "$UNITY_PASSWORD" ${SERIAL:+-serial "$SERIAL"} || true
unset UNITY_PASSWORD SERIAL
if [ -f "$ULF" ]; then echo "Activated: $ULF"; else echo "Activation failed. Last log lines:"; grep -iE "licen|error|serial|activation" /tmp/activate.log | tail -20; exit 1; fi
