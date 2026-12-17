# Development roadmap

## M0 — deterministic baseline
- [x] Define target and grid route planner.
- [x] Verify synthetic obstacles, unreachable targets and manual cancellation in CI/local tests.
- [x] Introduce explicit directed motion edges (walk, jump, climb, drop), with nonnegative costs and hazard limits.
- [x] Add platform-specific target session and synthetic motion tests.
- [x] Calibrate walking, crouching and jump motion and body clearance against real-game trials (see docs/TEST_REPORT.md).
- [ ] Calibrate hazard costs, climbing and swimming in the real game (not yet observed).

## M1 — in-game adapter (BepInEx plugin, v0.1)
- [x] Click → world target via the game camera; target stays fixed in world space as the camera moves.
- [x] Single-player only; manual input, cancel button, pause, menus, console, focus loss and unknown state release all keys.
- [x] Stop on blocked route, stuck, timeout, incapacitation.
- [x] Reproducible recorded trials with success rate, route time and fall metrics (135/136 arrived, headless).
- [ ] Verify on-screen UI and mouse picking in a rendered (non-headless) session.
- [ ] Owner approval for distributing a BepInEx plugin (native integration).
- Screen-capture adapter from CUNeural was not used: the plugin reads state directly (see docs/DESIGN.md).

## M2 — goal-conditioned policy
- [x] Relative target coordinates and local waypoints in observations (nav-obs-v1); symmetric actions.
- [x] Train on procedural synthetic worlds (GitHub Actions workflow + local CPU).
- [x] Compare deterministic control, BC+PPO and PPO from scratch; CUNeural checkpoints refused as incompatible.
- [x] Reward progress and arrival; penalize unsafe falls, hazards, stalls, input churn and time.
- [ ] A learned policy that matches the deterministic controller (not yet: see docs/TEST_REPORT.md).

## M3 — deployment
- [x] Export to ONNX and plugin JSON with numerical parity checks (Python and C#).
- [x] Offline package (`scripts/package.sh`, plugin DLL only, no game files); installation and limits in README.
- [ ] Native integration remains gated on owner approval.
