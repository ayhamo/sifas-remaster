#!/bin/bash
# Build of this checkout into <dest> (default unity/BuildTest), keeping Arcade / ArcadeMV / ArcadeOutfits / ArcadeMembers / shots.
# Since 2026-11-25 this uses the Windows Unity editor through buildwin.sh (the Docker Unity container is gone). IL2CPP player
# since the arcade-outfit-physics merge (BuildScript.BuildWindowsIl2cpp, IL2CPP-safe ArcDance.BakeKey); MONO=1 builds the Mono
# player. Project copy .il2cpp/p_main (its own Library, builds queue on its lock).
# Usage: bash notes/arcade_test/batch/build6m.sh [unity/BuildTest|unity/Build]
D=$(cd "$(dirname "$0")" && pwd)
SS_ROOT=${SIFAS_DEV:?set SIFAS_DEV to this repository} SS_DEST=${1:-unity/BuildTest} SS_TAG=main MONO=${MONO:-0} exec bash "$D/buildwin.sh"
