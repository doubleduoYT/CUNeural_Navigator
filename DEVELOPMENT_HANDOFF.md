# Navigator development handoff

## Recovery
Working branch codex/navigation-validation off Claude's claude/autonomous-navigation
3b3d13e (previous 5150d85, 89ed8cc), PR #7 open against main aa89fa4
(M0 #6 merged). At inspection both push 50005418462 and PR 50005423710
passed, mergeable, no reviews, comments or review threads. See issue #1,
ROADMAP.md, docs/TEST_REPORT.md and docs/playtest. No release approval.

Claude reported 135/136 deterministic arrivals under headless Wine. His synthetic
interim results (40 episodes each) were BC+PPO 100k 75% (9 stalls, 1 timeout,
2.1x planned), scratch 250k 10% (no jumps, 31 input changes). BC alone 4.7%
on 150. No verified final winner. Keep deterministic default.

No original runner attached to this Linux workspace, no training process,
no tracked checkpoints in branch history, zero Navigator Actions artifacts,
only tests registered on default branch, no release or matching Drive files.
Run IDs, live/completed status, actual configurations, logs and final metrics
unknown. Example paths only: runs/{ppo_bc,ppo_scratch}/{final.zip,checkpoints/,tb/,train_meta.json}
are ignored. Recover both original output trees before evaluation. Do not retrain.
Use trusted local files with requirements-train.txt and run
`python scripts/evaluate.py --seed 777 --episodes 150 --out runs/paired deterministic ppo:runs/ppo_bc/final.zip ppo:runs/ppo_scratch/final.zip`.
Check refused list and episode matches before comparison. CUNeural's recurrent
and masked game artifacts are different tasks and incompatible spaces.

## Boundaries and queue
M0 real climbing, water, hazards and injury calibration pending rendered trials.
M1 Windows UI and cancellation pending. M2 policy quality pending recovery.
M3 offline export exists. Scoped local BepInEx/Harmony development approved only.
CUNeural claude/survival-upgrade f98eb1e (separate draft PRs #5/#7/#8,
issues #2/#3/#4/#6) owns training. Assist claude/hopeful-noether-moer26
4e08c78 has Phase 1 core and adapter, Phase 2 starts with fall/ledge assistance.
No destination routing there. Leave mobile port untouched.

## Evaluation tooling
Paired synthetic reports now include checkpoint hashes, per-seed failures,
distinct levels, arrival-time dispersion and successful input counts. Match
the sampled body, level, endpoints and planned time before comparing.

## Windows readiness
See docs/WINDOWS_VALIDATION.md. Added same-frame release tests, cancellation
of selection on focus loss and blocked states, scoped patch cleanup, target
and focus logs. Local Linux tests after dependency setup: 36 pass, Mono parity
skipped. No local game DLLs, Windows or rendered verification. CI builds only
NavCore, not the plugin. Never ship the test ZIP. Check input recovery after
Alt+Tab and physical overrides first.

Verified 5db6398 (Actions 50007514670) and 1786bf8 (50007643636,
37 tests including Mono parity, NavCore built). Follow-up preserves unreachable
markers, ends a pick if the camera is missing and reuses GUI style and movement
bind arrays. Check marker reset on reselection in Windows.

## Recovery and comparison milestone
Verified f95840a (CI 50008134522). Local baseline seed 777, 150 trials on
59 held-out levels, 150 arrivals, mean 1.5099 s (SD 1.2391), 1.5356x planned,
4.5267 input changes, 0.68 jumps and 0.3267 bumps per trial. No hard landings
or hazard ticks. Local runs/baseline/eval.json predates the can_jump field.
Use the paired command above to regenerate all rows with the same evaluator.

Downloaded and inspected CUNeural run 47889900310 model artifacts
16117057631 (maskable), 16117779415 (recurrent_masked), 16118571434
(recurrent_dynmask). All refused before inference. See docs/TEST_REPORT.md.
No training started. The resume guard now refuses missing checkpoints,
selects by SB3 step count rather than download timestamp, preserves prior
rolling files during cleanup and logs future invocation arguments. Validate
on copies if training is later requested. No SB3 training smoke run.

## Runtime contract integration
Verified af9567c (50008531559). Integrated codex/runtime-v1 0848038
(50008531721). Its two local replay tests passed and contracts/runtime-v1
matched Assist codex/phase2 8a1b31a byte for byte. Assist has advanced from
the recovery snapshot. See codex/fall-assist 1e9428a for the combined tests.
These contracts do not arbitrate between installed plugins in a live game.
Do not enable concurrent writers. PR #7 still points to 3b3d13e. Review the
delta from that commit before integrating this branch. No parallel PR opened.

## Shared host alpha
Branch codex/live-alpha from b6937d1 (PR #7 was merged upstream). Initial
integration 80a3eba passed Actions 50022330421. All 42 tests including C# parity
passed locally. Build with GAME_DIR and HostDir pointing to the built 0.1.0
OfficialPC host folder. Only the host patches game input. Navigator registers a
NavigationClient on the same Runtime, with the deterministic controller by default.
Never install next to the older hook-owning plugin. See the matching Assist alpha
packaging tools and docs. No training or release. Run the stop trial last, since it
latches the emergency stop. Set CUNAV_PHASES=nav,safety,stop only in an isolated
batch profile. CUNAV_TRACE=1 enables local CSV in batch mode. The harness waits for
a playable world, so arrange a disposable run first.

Wine x64 / official 1.0.1 with a separate temporary menu launcher and an isolated
profile produced six combined arrivals over two runs, mostly walk and one walk+crawl.
The final combined run and the separate Navigator run passed cancel, pause, unreachable
and latched stop trials. Navigator alone arrived on one route. No graphical UI
or physical keyboard validation, no certification of jump or climb performance.
