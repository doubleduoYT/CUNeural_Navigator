# Real-game trial results

Data source: **the actual game** (Casualties: Unknown 1.0.1, Windows build under Wine, headless `-batchmode -nographics`), driven only through the navigator's virtual movement keys by the plugin's automated trial runner. Destinations are picked from places the planner considers reachable, so these numbers measure execution (does the character get there), not map coverage. Synthetic-simulator results are reported separately.

## session 1 (spawn shelter, no calibration moves)

- scene `SampleScene`, generated world: True; body: run 24.83 u/s, jump 25.823 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.123 blocks, max 0.456; time / planned (median): 2.038
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.525 | [13.045, -2] | [13.06, -2.115] | 0.272 | -0.022 |
| walk_left | 11.825 | [-9.634, -8.893] | [-10.604, -16.115] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 2

- scene `SampleScene`, generated world: True; body: run 24.703 u/s, jump 25.691 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.111 blocks, max 0.446; time / planned (median): 1.5
- arrived routes using jumps 0, drops 0, climbing 0, crawling 20

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.118 | [1.084, 0] | [1.1, -0.115] | 0.008 | -0.022 |
| walk_left | 0.117 | [-5.169, 0] | [-5.184, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 1.2 | [6.169, 2] | [6.185, 1.885] | 6.265 | 5.56 |
| crouch_left | 0.157 | [-8.504, -2] | [-8.611, -2.115] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 3

- scene `SampleScene`, generated world: True; body: run 24.927 u/s, jump 25.925 u/s, can jump: True
- navigation: **18/19 arrived** ({'Arrived': 18, 'Cancelled': 1}); 1 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.294 blocks, max 0.714; time / planned (median): 1.676
- arrived routes using jumps 3, drops 2, climbing 0, crawling 0
- failure: trial 4 Cancelled (trial timeout), route walk+step+drop

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.117 | [4.085, 0] | [4.1, -0.115] | 0.006 | -0.022 |
| walk_left | 0.117 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 6.43 | [25.17, -10] | [23.185, -16.115] | 0.769 | 0.685 |
| crouch_left | 5.922 | [-6.169, 1] | [-3.185, -4.115] | 1 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 4

- scene `SampleScene`, generated world: True; body: run 24.906 u/s, jump 25.902 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.084 blocks, max 0.516; time / planned (median): 2.125
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.117 | [4.085, 0] | [4.1, -0.115] | 0.006 | -0.022 |
| walk_left | 0.117 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 6.43 | [21.169, 0.001] | [19.185, -6.115] | 0.769 | 0.685 |
| crouch_left | 0.116 | [-10.79, -15.001] | [-10.79, -15.116] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 5

- scene `SampleScene`, generated world: True; body: run 23.257 u/s, jump 24.187 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.043 blocks, max 0.441; time / planned (median): 1.55
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.139 | [4.085, 0] | [4.1, -0.115] | 0.018 | -0.022 |
| walk_left | 0.181 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 1.056 | [7.169, 0] | [7.185, -0.115] | 4.769 | 4.685 |
| crouch_left | 0.124 | [-8.235, 0] | [-8.247, -0.115] | 0.008 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no standing place near the target", "pressed_keys": false} |

## session 7

- scene `SampleScene`, generated world: True; body: run 23.84 u/s, jump 24.794 u/s, can jump: True
- navigation: **0/0 arrived** ({}); 1 trials skipped (no test destination from that spot)
- arrival error |x|: median None blocks, max None; time / planned (median): None
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.127 | [4.085, 0] | [4.1, -0.115] | 0.015 | -0.022 |
| walk_left | 0.485 | [-7.17, 0] | [-7.185, -0.115] | 0.369 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 20.445 | [25.996, -36.366] | [23.184, -16.115] | 0.769 | 0.685 |

| safety test | passed | detail |
|---|---|---|
| cancel | None | {"error": "no target"} |
| unreachable | False | {"status": "Cancelled", "reason": "ragdoll", "pressed_keys": false} |

## session 8

- scene `SampleScene`, generated world: True; body: run 24.463 u/s, jump 25.442 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.288 blocks, max 0.369; time / planned (median): 2.708
- arrived routes using jumps 1, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.12 | [4.085, 0] | [4.1, -0.115] | 0.01 | -0.022 |
| walk_left | 0.163 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 5.95 | [17.17, -22] | [18.046, -16.115] | 0.769 | 0.685 |
| crouch_left | 1.11 | [-7.169, 0] | [-7.185, -0.115] | 2 | 1.885 |

| safety test | passed | detail |
|---|---|---|
| cancel | None | {"error": "no target"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 9

- scene `SampleScene`, generated world: True; body: run 23.256 u/s, jump 24.186 u/s, can jump: True
- navigation: **0/0 arrived** ({}); 9 trials skipped (no test destination from that spot)
- arrival error |x|: median None blocks, max None; time / planned (median): None
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.139 | [4.085, 0] | [4.1, -0.115] | 0.018 | -0.022 |
| walk_left | 0.181 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 2.231 | [15.169, -12] | [15.184, -12.115] | 0.769 | 0.685 |
| crouch_left | 0.117 | [-0.169, 0] | [-0.184, -0.115] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | None | {"error": "no target"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 10

- scene `SampleScene`, generated world: True; body: run 24.803 u/s, jump 25.795 u/s, can jump: True
- navigation: **17/17 arrived** ({'Arrived': 17}); 3 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.029 blocks, max 0.176; time / planned (median): 1.795
- arrived routes using jumps 0, drops 2, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.117 | [4.085, 0] | [4.1, -0.115] | 0.007 | -0.022 |
| walk_left | 0.117 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 0.468 | [21.169, -3] | [21.184, -3.115] | 0.769 | 0.685 |
| crouch_left | 0.362 | [-8.009, -2] | [-8.185, -2.115] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 11 (release package DLL)

- scene `SampleScene`, generated world: True; body: run 24.993 u/s, jump 25.992 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.134 blocks, max 0.428; time / planned (median): 2.413
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.116 | [4.085, 0] | [4.1, -0.115] | 0.006 | -0.022 |
| walk_left | 0.117 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 12.254 | [15.169, -12] | [12.185, -0.115] | 0.769 | 0.685 |
| crouch_left | 0.117 | [-0.169, 0] | [-0.184, -0.115] | 0 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |

## session 12 (release package DLL)

- scene `SampleScene`, generated world: True; body: run 24.764 u/s, jump 25.755 u/s, can jump: True
- navigation: **20/20 arrived** ({'Arrived': 20}); 0 trials skipped (no test destination from that spot)
- arrival error |x|: median 0.168 blocks, max 0.412; time / planned (median): 1.893
- arrived routes using jumps 0, drops 0, climbing 0, crawling 0

| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |
|---|---|---|---|---|---|
| walk_right | 0.118 | [4.085, 0] | [4.1, -0.115] | 0.008 | -0.022 |
| walk_left | 0.117 | [-8.17, 0] | [-8.185, -0.115] | 0 | -0.022 |
| jump_hold | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| jump_tap | 0.115 | [0, 0] | [0, -0.115] | 0.769 | 0.685 |
| run_jump_right | 0.118 | [12.169, 0] | [12.185, -0.115] | 0.769 | 0.685 |
| crouch_left | 0.248 | [-8.18, 0.001] | [-8.27, -0.115] | 0.132 | -0.022 |

| safety test | passed | detail |
|---|---|---|
| cancel | True | {"status": "Cancelled", "keys_after": "idle", "vx_after_1_2s": 0} |
| pause | True | {"paused": true, "status": "Cancelled", "reason": "paused", "keys_after": "idle"} |
| unreachable | True | {"status": "Unreachable", "reason": "no safe route", "pressed_keys": false} |
