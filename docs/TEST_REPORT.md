# Test report (v0.1)

Two kinds of evidence, kept apart:

* **Real game** — Casualties: Unknown 1.0.1 (Windows build) under Wine, headless
  (`-batchmode -nographics`), BepInEx 5.4.23.2, driven by the plugin's automated
  trial runner. Every movement came from the navigator's virtual keys.
* **Synthetic** — the block-world simulator in `navigator/` on held-out procedural
  levels (seeds never used for training).

## Real game

Full numbers per session: [playtest/README.md](playtest/README.md)
([JSON](playtest/real_game_trials.json)). Telemetry replay (drawn from the recorded
positions and the terrain the plugin sampled; the game ran headless, so this is
**not** a screen recording): [playtest/real_game_replay.mp4](playtest/real_game_replay.mp4).

Each session is a freshly generated run world. Destinations are chosen by the
trial runner from places the planner considers reachable, so the numbers measure
whether the character actually gets there — not how much of the map is reachable.

| | result |
|---|---|
| navigation attempts (deterministic controller, 11 worlds) | **175 / 176 arrived** (sessions 11–12 used the DLL taken from the release zip: 40/40) |
| the one failure | session 3 trial 4: the body came to rest where the planner had no standing pose; the agent waited indefinitely and the trial runner cancelled it after 60 s. **Fixed after that session** (rest poses snap up to one block inwards; after 4 s without a valid pose the agent stops with *stuck*); sessions 7–12 ran the fixed build, the same spot was not revisited |
| arrival error \|x\| | median 0.03–0.29 blocks per session, max 0.71 |
| route types that arrived | walking/steps (all), crawling under low ceilings (20), jumps (4), ledge drops (4) |
| time / planned time | median 1.5–2.7 (the planner's time model is optimistic about starting and stopping) |
| cancel button mid-route (API) | 8/8: status *Cancelled*, all keys released, character stopped |
| game paused mid-route | 6/6: *Cancelled (paused)*, all keys released (not run in session 11: no destination left) |
| destination inside rock | 10/11 *Unreachable*, no key pressed; 1 session could not run it (character already ragdolled, navigation correctly refused) |
| ragdoll / incapacitated | navigation refuses to start or stops (seen in sessions 3 run, 7) |
| sessions skipped | session 6: game hung while loading the world under Wine (before any navigator action); session 9: character on a tiny ledge with only a fatal drop out — nothing safe to test |

Movement-model calibration (real vs simulator, same start state and key program,
on the sampled terrain): walking and crouch-walking agree within 0.12–0.18 blocks
over 85 steps (≈10 blocks) in most worlds. Jump programs in the spawn shelters hit
the ceiling in both the game and the simulator (apex 0.77 vs 0.69 blocks), so jump
height in open air was checked only indirectly, through the jump routes that arrived.
Raw calibration key programs are not planned routes: in session 11 the raw run-and-jump program carried the character off a ledge (12 blocks down) before the navigation trials, which then all arrived. Longer run-and-jump programs diverge after landing (different landing cell on
uneven terrain) — the planner rejects jump edges whose perturbed take-offs land
on different rows for that reason.

Bugs found by the real-game runs and fixed (all also covered by tests now):
goal pose chosen at the left edge of the clicked spot; stopping only for the
current half-block edge (≈1.3 block overshoot); jump edges rejected by an
over-strict landing-speed limit; standing poses on a ledge lip (one fall of 54
blocks in an early run); water spawn with no valid start; surfaces not aligned
to the block grid; waiting forever without a valid pose.

### Not verified in the real game

* the on-screen button, marker, route dots, settings panel and mouse picking
  (headless runs have no rendering; destinations were set through
  `SetDestinationWorld`, the same call the click uses after `ScreenToWorldPoint`);
* cancelling by a real keyboard key and by window focus loss (cannot be produced
  headless; the code path is the same as the tested cancel; unit-tested in the core);
* ropes/ladders (no climbing route came up in the sampled worlds), water,
  moving hazards, injured bodies (all sessions had healthy legs);
* the learned policy (see below).

## Synthetic (held-out levels)

`scripts/evaluate.py`, 150 episodes, same seeds for each controller:

| controller | success | notes |
|---|---|---|
| deterministic route follower | **100 %** | 0.68 jumps and 4.5 input changes per episode, no hard landings, no hazard contact |
| behaviour cloning only (92 % action accuracy) | 4.7 % | classic compounding error: stalls/timeouts |
| PPO after BC, 50 k steps | 50 % (40 episodes) | |
| PPO after BC, 100 k steps | 75 % (40 episodes) | 9 stalls, 1 timeout; 2.1× planned time |
| PPO from scratch, 250 k steps | 10 % (40 episodes) | no jumps learned, 31 input changes per episode |
| CUNeural checkpoint transfer | refused | incompatible spaces (pixels/LSTM/other actions) — see DESIGN.md |

Unit tests: 35 (physics, planner incl. hazards/drops/crawl/jump limits, agent
stop accuracy, manual-input cancel, unreachable, liquid escape, stuck detection,
reward anti-hacking, checkpoint compatibility, C#↔Python parity of the planner,
follower, agent and features). ONNX and plugin-JSON exports match PyTorch to
2·10⁻⁶ with identical argmax; the C# MLP matches to 3·10⁻⁶.

**Learned policy in the real game:** a first 10-trial session with the 50 k-step
policy arrived 2/10 and stopped itself (*stuck*) in the rest. Replaying the same
situation in the simulator reproduced the real stall position exactly
(x = 510.53), and showed the deployed policy was reading the deterministic
follower's route index instead of the training environment's; that was fixed
(`LearnedPolicy.Advance`), but the policy is still too weak. The deterministic
controller is the default; the learned policy is off unless enabled in settings.

## Codex reproduction (synthetic only)

Seed 777, 150 episodes, 59 distinct held-out levels. Deterministic control
arrived 150/150 in 1.5099 s on average (SD 1.2391 s). Mean time/planned
1.5356, input changes 4.5267, jumps 0.68, bumps 0.3267. No hard landings
or hazard ticks. The spread spans different routes and body conditions.
No final Navigator PPO archives were available for paired evaluation.

CUNeural Actions run 47889900310 provided three final models. Static inspection
of maskable, recurrent_masked and recurrent_dynmask found image observations
(uint8, 4×84×84) and six MultiDiscrete components. Navigator expects 133
float32 values and one Discrete(10) action. All three were refused without
running inference. No transfer performance is inferred.
