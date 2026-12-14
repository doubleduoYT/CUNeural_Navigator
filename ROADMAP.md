# Development roadmap

## M0 — deterministic baseline
- [x] Define target and grid route planner.
- [ ] Verify synthetic obstacles, unreachable targets and manual cancellation in CI/local tests.
- [x] Introduce explicit directed motion edges (walk, jump, climb, drop), with nonnegative costs and hazard limits.
- [x] Add platform-specific target session and synthetic motion tests.
- [ ] Calibrate motion templates, body clearance and hazard costs against authorized actual-game observations.

## M1 — authorized external adapter
- Reuse CUNeural screen capture, calibration and input adapter where compatible.
- Translate click coordinates to a stable local/world target; track camera movement and uncertainty.
- Default to single-player only; manual override releases all held inputs immediately.
- Stop on unknown state, blocked route, loss of focus or timeout.
- Acceptance: reproducible recorded trials with success rate, route time, intervention rate and injury/fall metrics.

## M2 — goal-conditioned policy
- Add relative target coordinates and local waypoints to observations; define symmetric actions.
- Train on procedural synthetic platform worlds, then permitted real-game sessions.
- Compare deterministic control, PPO from scratch and compatible CUNeural encoder initialization.
- Reward target progress and arrival; penalize unsafe falls, injury, stuck actions and time.
- Evaluate held-out terrain and goals, and report mock and actual-game results separately.

## M3 — deployment
- Export compatible policy to ONNX and verify numerical parity.
- Package a local offline accessibility controller; document installation, stop controls and limitations.
- Native integration remains gated on an authorized interface and owner approval.
