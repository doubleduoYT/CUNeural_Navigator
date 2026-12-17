# Design

## Pipeline

```
mouse click ──► destination (world) ──► goal pose (planner)
                                             │
game state (read-only) ─► terrain grid ─► A* over movement edges ─► route
                       └► body model (injuries, encumbrance)        │
                                                                    ▼
             safety gate ◄── local controller (deterministic or learned PPO MLP)
                 │
                 ▼
     virtual movement keys (left/right/up/down/jump) ─► the game's own input code
```

All decisions happen once per physics step (`fixedDeltaTime` 0.02 s). The
character moves only through the same five movement keys a player uses.

## Coordinates and destination tracking

The planner works in **block space**: `x = world.x + halfWidth`,
`y = world.y + halfHeight` (the game's own `WorldToBlockPos`), feet at the bottom
of the body collider. The vertical phase is aligned with the ground under the
player at the first sample. The clicked screen point is converted once with
`Camera.ScreenToWorldPoint`; the destination is then a world position, so camera
movement (the game's camera follows the cursor) does not move it.

The goal pose is the valid standing pose whose body covers the clicked point,
otherwise the nearest one (horizontally nearest first). A click into solid rock
far from any standing place is reported as *unreachable* and nothing is pressed.

## World sampling (plugin)

Every 2 s while the body is supported, a window around the player and the goal
(±24 blocks horizontally, ±16 vertically, at most 320×160) is rasterised:

| cell | source |
|---|---|
| solid | non-trigger colliders on the `Ground` layer (0.8×0.8 overlap at the cell centre) or a non-air world block |
| climbable | `Climbable.allClimbables` polylines |
| hazard 1.0 | hot blocks, and the bounds of trap/turret/saw/spike/fan/laser/cactus/barbed-fence objects |
| hazard 0.5 | liquid cells (swimming is not modelled, so safe mode avoids water) |

If terrain or the body's abilities changed, the agent replans from where it is
(not counted as a failure).

## Movement model and edges

`navigator/physics.py` (ported 1:1 to `plugin/NavCore/Physics.cs`) reproduces the
parts of the game's `Body.Update`/`FixedUpdate` that matter for movement: force
towards the move direction capped at the live maximum speed, ground slowdown
`(1 − 0.2·leg)` per step, gravity 55 with the 2.5× fall multiplier after the jump
key is released, coyote time 0.11 s, jump cooldown 0.25 s, one-block step-up,
crouch halving the collider, climbing. Constants were read from the live game
and are re-read from the body every sample, so injuries (`legSpeedMult`),
`forceWalk` (tutorial: no jumping), encumbrance etc. change the plan.

Nodes are `(half-block x, feet row, stand|crouch|climb)`. Edges:

* **walk / step / crawl** – half-block moves on supported ground;
* **jump** – 22 simulated input programs per direction (run-up, delayed
  direction, full jumps and short hops), **drop** – 4 ways of walking off a ledge;
* **grab / climb / dismount** on ropes and ladders.

A program edge is kept only if the simulated body lands on a valid pose without
bumping and with a landing speed under the safe limit, and if it still lands
safely (same row, within 1.5 blocks) when the take-off is displaced by ±0.25
block / ±2 u/s. Standing poses need ground under the middle of the body (not
just under one edge) because the controller stops within about half a block.

A* uses travel time as cost (+0.35 s per jump to discourage needless jumps,
+hazard weight) with an admissible time heuristic.

## Local controller

* **Deterministic** (`RouteFollower`): aligns at take-off points, plays the
  edge's input program, steers in the air after the last directional input,
  coasts to stop at the end of each straight run using the measured
  deceleration, and declares a deviation (→ replan) if the body comes to rest
  where the route does not expect it. Replans ≤ 6, no progress for 4 s → *stuck*.
* **Learned** (optional): goal-conditioned PPO MLP (2×128 tanh) choosing one of
  10 key combinations per step from the `nav-obs-v1` observation. It runs inside
  the same agent, so planning, replanning and every safety stop are unchanged.

### Observation `nav-obs-v1` (133 floats, clipped to ±2)

velocity (2) · grounded/climbing/crouch (3) · current edge end relative (2) ·
next edge end relative (2) · current edge start relative (2) · goal relative (2) ·
edge kind one-hot (8) · leg multiplier, can-jump, jump-cooldown (3) ·
local terrain 9×11 window (solid 1, hazard −1, climbable 0.5) · previous action one-hot (10).

### Reward (synthetic training)

Potential-based progress on the planned route's remaining time
(`Φ = −remaining seconds`, so detours and dithering cannot farm reward),
+3 on arrival; per-step time −0.004; penalties: each jump −0.05, action change
−0.003, wall bump −0.02, hazard contact −0.3/step, hard landing −1, ragdoll −3
(episode ends), no progress for 4 s −1 (episode ends), replan −0.1. A test
checks that idling and jump-spamming score below the route follower.

## Why no CUNeural weights are transferred

CUNeural's policies are pixel policies — `Box(uint8, (stack, 84, 84))` with CNN or
CNN+LSTM (RecurrentPPO) — over game actions (`Discrete` actions or the
`cu-actions-v2` MultiDiscrete). The navigator's local policy needs structured
state (route-relative targets, terrain window, body ability) and a 10-way
movement action. Neither the observation encoder nor the action head maps onto
these, and the navigator reads the state directly instead of estimating it from
pixels, which is why an MLP (not CNN+LSTM) is used. `navigator/compat.py`
inspects a Stable-Baselines3 checkpoint without unpickling it and refuses any
checkpoint whose spaces, policy type or `obs_spec` differ; `export_policy.py`
and the plugin's `MlpPolicy` enforce the same check.

Options compared (`scripts/evaluate.py`): deterministic controller; PPO from
scratch; PPO initialised by behaviour cloning of the deterministic controller;
CUNeural transfer → refused as incompatible (reported, never run). Reusing only
CUNeural's feature extractor is not applicable for the same reason (it encodes
pixels, which this observation does not contain).

## Safety

* Navigation stops and releases every virtual key on: any real movement key,
  the cancel button, window focus loss, pause, console, minigame, crafting,
  trading, wound view, free camera, reversed controls, movement lock, ragdoll,
  unconsciousness/death, a missing player, or any exception.
* The virtual keys are only seen inside `PlayerCamera.HandleInput` (and the
  `HandleAttacks` call it makes); every other key passes through unchanged. A
  destination click is hidden from the attack button so it never swings a weapon.
* Danger: falls are limited to landings below the game's limb-damage speed
  (×0.85 in safe mode); hazards are excluded in safe mode.
* No velocity, position, physics, time-scale or game-file changes.
* Single-player only; nothing is sent over the network.
