#!/bin/sh
# Runs mvlib.py inside python:3.12-slim (deps + vgmstream r2168 set up in the throwaway container).
# Usage (Git Bash): MSYS_NO_PATHCONV=1 sh scripts/mvlib_docker.sh <mvlib args>
exec docker run --rm -v "${SIFAS_DEV:?set SIFAS_DEV to this repository}/vendor/sifas-mv-poc:/w" python:3.12-slim sh -c '
  pip install -q UnityPy==1.10.18 lz4 wannacri >/dev/null 2>&1
  apt-get -qq update >/dev/null && apt-get -qq install -y curl unzip ffmpeg >/dev/null 2>&1
  mkdir -p /v && cd /v && curl -sfL -o v.zip https://github.com/vgmstream/vgmstream/releases/download/r2168/vgmstream-linux.zip && unzip -q v.zip
  cd /w && python -I -u scripts/mvlib.py "$@"' mvlib "$@"
