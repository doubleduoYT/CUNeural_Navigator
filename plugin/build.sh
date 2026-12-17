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
refs=()
for d in Assembly-CSharp UnityEngine UnityEngine.CoreModule UnityEngine.Physics2DModule UnityEngine.IMGUIModule \
         UnityEngine.InputLegacyModule UnityEngine.TextRenderingModule UnityEngine.UI UnityEngine.UIModule netstandard; do
  [ -f "$managed/$d.dll" ] && refs+=("-r:$managed/$d.dll")
done
refs+=("-r:$core/BepInEx.dll" "-r:$core/0Harmony.dll")
mcs -target:library -langversion:7.2 -optimize+ -nostdlib -r:"$managed/mscorlib.dll" -r:"$managed/System.dll" -r:"$managed/System.Core.dll" \
    "${refs[@]}" -out:"$out/CUNeuralNavigator.dll" \
    "$here"/NavCore/*.cs "$here"/CUNeuralNavigator/*.cs
echo "built $out/CUNeuralNavigator.dll"
