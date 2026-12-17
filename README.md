# CUNeural Navigator

**Click-to-move accessibility navigation for Casualties: Unknown.**

An experimental accessibility project by DoubDu / HGSoft, extending
[CUNeural](https://github.com/doubleduoYT/CUNeural). Click a destination with the
mouse; the navigator plans a route and walks, jumps, drops, crawls and climbs there
using the game's normal movement keys — no teleporting, no physics changes.

> Status: **initial usable prototype (v0.1)**. Windows, single player. Tested in the
> real game (C:U 1.0.1 under Wine, headless) with an automated trial runner, and
> extensively in a synthetic simulator — see *Test status* for exactly what was
> and was not verified. Unofficial; not affiliated with the game's developers.

마우스로 목적지를 클릭하면 캐릭터가 일반 이동 키(좌/우/위/아래/점프)만으로 그곳까지
이동합니다. 우측 상단의 둥근 버튼 → 목적지 클릭. 이동 중 버튼(✕)·방향키·점프 키를
누르거나 창 포커스를 잃으면 즉시 멈추고 모든 자동 입력을 해제합니다.

## Use (players)

[Windows 실게임 검증 절차 (미검증)](docs/WINDOWS_VALIDATION.md)

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) into your
   own copy of the game and start it once.
2. Copy `CUNeuralNavigator.dll` (and optionally `policy.json`) to
   `BepInEx/plugins/CUNeuralNavigator/`.
3. In a run, click the **round button at the top right**, then click where you want
   to go. Right-click or Esc cancels picking.

| state (button colour) | meaning |
|---|---|
| blue | picking a destination |
| yellow | finding a route |
| green | moving (button shows ✕ = cancel) |
| light blue | arrived |
| red | unreachable / stuck / stopped after an error |

The ⚙ button opens settings: show route, use jumps / ropes & ladders / crouching /
ledge drops, risk *safe* (no landing damage, no hazards or water) or *tolerant*
(harder landings allowed), and the learned local policy (if `policy.json` is
present). Settings persist in `BepInEx/config/org.cuneural.navigator.cfg`.
Each navigation is logged to `BepInEx/CUNeuralNavigator_trials.csv`.

**It stops and releases every key** when you press any movement key, press the
cancel button, the window loses focus, the game pauses, a menu/minigame/crafting/
trading/wound view opens, the character ragdolls or passes out, controls are
reversed, the state cannot be read, or an error occurs.

## How it works

Destination → goal pose → A\* over simulated movement edges → local controller →
safety gate → virtual movement keys seen only by the game's own input method.
Details: [docs/DESIGN.md](docs/DESIGN.md).

| part | files |
|---|---|
| movement model, planner, controller (Python, reference) | `navigator/physics.py`, `blocknav.py`, `follow.py` |
| same core in C# for the plugin (parity-tested) | `plugin/NavCore/*.cs` |
| BepInEx plugin: game access, world sampling, input, UI, safety | `plugin/CUNeuralNavigator/*.cs` |
| real-game trial runner (test mode only) | `plugin/CUNeuralNavigator/TrialRunner.cs` |
| synthetic levels / RL environment / features | `navigator/levels.py`, `env.py`, `features.py` |
| PPO training, evaluation, ONNX export, checkpoint check | `scripts/train_ppo.py`, `evaluate.py`, `export_policy.py`, `navigator/compat.py` |
| earlier grid prototype (PR #6) | `navigator/planner.py`, `platform*.py`, `session.py` |

## Develop

```sh
pip install -r requirements.txt            # simulator + tests
python -m unittest discover -s tests -v     # includes C# parity if mono/mcs are installed

# plugin (references YOUR local game + BepInEx; nothing from the game is stored here)
GAME_DIR="/path/to/Casualties Unknown" plugin/build.sh

# learned local policy (CPU)
pip install -r requirements-train.txt
PYTHONPATH=. python scripts/train_ppo.py --out runs/bc --init bc --max-minutes 120   # --resume to continue
PYTHONPATH=. python scripts/evaluate.py --episodes 300 deterministic ppo:runs/bc/final.zip
PYTHONPATH=. python scripts/export_policy.py runs/bc/final.zip --out runs/bc/export     # ONNX + policy.json + parity
tensorboard --logdir runs
```

GitHub Actions: `Navigation tests` (every push: Python + C# parity + core build) and
`Train local policy (synthetic)` (manual; time-boxed PPO with checkpoint artifacts,
resume from an earlier run id, held-out evaluation, ONNX export and C# inference
parity).

**Real-game trials** (local only, needs your game copy): set `CUNAV_TRIALS=<folder>`
before starting the game (optional `CUNAV_NAV_TRIALS`, `CUNAV_PHASES=calib,nav,safety`,
`CUNAV_QUIT=1`). The plugin then calibrates its movement model against the real
game, drives itself to planner-chosen destinations and runs the safety checks;
`scripts/summarize_trials.py` and `scripts/replay_video.py` turn the folder into a
report and a labelled telemetry-replay video. Test mode is the only mode that
ignores window focus.

## Test status

See [docs/TEST_REPORT.md](docs/TEST_REPORT.md). Real-game and synthetic results are
reported separately; the replay video is drawn from recorded telemetry (the game
ran headless), not a screen capture.

Not yet verified in the real game: the on-screen UI and mouse picking (the
headless test has no rendering — destinations were set through the same API the
click uses), real keyboard override (covered by unit tests; a real key cannot be
pressed headless), focus loss, climbing ropes/ladders, crawling, water, moving
hazards, and the learned policy. Mobile is out of scope for now.

## Scope and rights

The plugin reads game state and presses movement keys through the game's own
input method; it does not change physics, positions, files or saves. Integration
uses BepInEx/Harmony like CUNeural's bridge — confirm this is acceptable for your
use before distributing. Do not commit game binaries, assets, decompiled code,
credentials or modified builds. Single-player accessibility only. Third-party game
rights remain with their owners. Licensing of this repository will be determined
by its owner.

## Windows local alpha

See [installation and troubleshooting](docs/ALPHA_INSTALL_KO.md).
For the paired build use the .NET 8 SDK and Python 3.10+. Point CuManagedDir and
BepCore to your official PC 1.0.1 Managed and BepInEx 5.4.23.6 core directories.
From clean matching alpha checkouts run
`python scripts/package_alpha.py --assist ../CUNeural_Assist --out build/alpha`.
This produces two local test ZIPs. Install only one copy of the shared Runtime.
The older Mono build is standalone only. No Windows runtime validation yet.
