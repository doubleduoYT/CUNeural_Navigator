#!/usr/bin/env bash
# Build CUNeuralNavigator.dll against YOUR OWN local copy of the game and BepInEx.
# Nothing from the game is copied into this repository; the DLLs are only referenced.
#   GAME_DIR=/path/to/"Casualties Unknown" plugin/build.sh
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
: "${GAME_DIR:?set GAME_DIR to the folder that holds CasualtiesUnknown.exe}"
managed="$GAME_DIR/CasualtiesUnknown_Data/Managed"
core="$GAME_DIR/BepInEx/core"
out="${OUT_DIR:-$here/../build}"
mkdir -p "$out"
: "${HostDir:?Set HostDir to the shared PC host build directory}"
dotnet build "$here/CUNeuralNavigator" -c Release -p:CuManagedDir="$managed" -p:BepCore="$core" -p:HostDir="$HostDir" -o "$out"
