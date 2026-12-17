# Runtime contract v1

Assist maintains these mock CSV vectors. Copy both unchanged into Navigator
contracts/runtime-v1 when updating. Both suites consume the same data offline.
Additive snapshot fields may be unknown. Breaking semantics require a new version.

Frames are sequential, in unscaled seconds. Both clients request MoveX every row,
Assist first (+1, listed priority), Navigator second (-1, Navigation=4). Lowest
priority number wins, first wins ties. Manual locks the channel for 0.5 seconds.
Online or latched stop inhibits every channel. Stop is the observed latch state,
cleared only by the operator. Physics cases are independent one-step velocities
in world units/second. Force in newtons, mass in kg, gravity vertical, dt scaled.

Live hosts load one CUNeural.Runtime assembly, register clients with distinct IDs
on ArbitrationRuntime.Shared, read one GameSnapshot, probe PlayerActivity, then
call one Step via ModuleManager.Tick and apply once. Never embed separate copies
in two plugins. On inhibition release automatic inputs. Navigator Python is an
offline reference only. No second live writer or cross-process stop transport.
