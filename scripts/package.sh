#!/usr/bin/env bash
# Build a test-deployment zip: the plugin DLL (+ optional learned policy) and
# install notes. Contains NO game files: the DLL only references the game.
#   GAME_DIR=/path/to/"Casualties Unknown" scripts/package.sh [policy.json]
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
ver=$(grep -o 'Version = "[0-9.]*"' "$root/plugin/CUNeuralNavigator/NavigatorPlugin.cs" | grep -o '[0-9.]*')
out="$root/build/package/CUNeural"
rm -rf "$root/build/package"; mkdir -p "$out"
OUT_DIR="$root/build" "$root/plugin/build.sh"
cp "$root/build/CUNeuralNavigator.dll" "$out/"
cp "$HostDir/CUNeural.Runtime.dll" "$HostDir/CUNeural.Assist.Core.dll" "$HostDir/CUNeural.Assist.OfficialPC.dll" "$out/"
if [ -n "${1:-}" ]; then cp "$1" "$out/policy.json"; fi
cat > "$out/INSTALL.txt" <<TXT
CUNeural Navigator $ver (test build) - click-to-move accessibility mode
=====================================================================
Requires your own copy of Casualties: Unknown (target: 1.0.1, Windows, pending rendered validation) and
BepInEx 5.4 (x64). This package contains no game files.

1. Install BepInEx x64 5.4.23.6. Set HideManagerGameObject = true in BepInEx.cfg before launch.
2. Copy this "CUNeural" folder into  BepInEx/plugins/
3. In a run: click the round button at the top right, then click a destination.
   Cancel: the button (X), any movement key, or switching windows.
   Settings: the gear button.

설치: BepInEx 5 설치 후 이 폴더를 BepInEx/plugins/ 에 복사하세요.
사용: 우측 상단 둥근 버튼 → 목적지 클릭. 버튼(X)·이동 키·창 전환 시 즉시 정지.

Single-player only. Logs: BepInEx/LogOutput.log, BepInEx/CUNeuralNavigator_trials.csv
Remove: delete BepInEx/plugins/CUNeural.
TXT
(cd "$root/build/package" && rm -f "../CUNeuralNavigator-$ver.zip" && python3 -m zipfile -c "../CUNeuralNavigator-$ver.zip" CUNeuralNavigator)
(cd "$root/build" && sha256sum "CUNeuralNavigator-$ver.zip" | tee "CUNeuralNavigator-$ver.zip.sha256")
