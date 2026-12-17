"""Observation vector for the local movement policy (spec ``nav-obs-v1``).

Shared by the synthetic environment, evaluation and the game plugin
(plugin/NavCore/Features.cs mirrors this exactly; tests/test_parity.py checks).
All values come from signals the game exposes to a mod without writes:
body position/velocity/grounded/climbing/crouch, leg multiplier and jump
ability, the block grid around the body and the planner's next waypoints.
"""
from __future__ import annotations

import math

from .blocknav import CLIMB, KIND_NAMES
from .physics import ACTIONS, BodyParams

OBS_SPEC = "nav-obs-v1"
WIN_LEFT, WIN_RIGHT, WIN_DOWN, WIN_UP = 4, 4, 3, 7
WIN_W = WIN_LEFT + WIN_RIGHT + 1
WIN_H = WIN_DOWN + WIN_UP + 1
N_KINDS = len(KIND_NAMES)
N_ACTIONS = len(ACTIONS)
OBS_DIM = 2 + 3 + 2 + 2 + 2 + 2 + N_KINDS + 3 + WIN_W * WIN_H + N_ACTIONS


def _clip(v, lo=-2.0, hi=2.0):
    return lo if v < lo else hi if v > hi else v


def build(grid, body: BodyParams, s, route, idx: int, goal_xy, prev_action: int,
          cooldown: float = 0.0) -> list[float]:
    """s: object with x, y, vx, vy, grounded, climbing, crouch."""
    o = [_clip(s.vx / 25.0), _clip(s.vy / 30.0),
         1.0 if s.grounded else 0.0, 1.0 if s.climbing else 0.0, float(s.crouch)]
    e0 = route[idx] if route is not None and idx < len(route) else None
    e1 = route[idx + 1] if route is not None and idx + 1 < len(route) else None
    for e in (e0, e1):
        if e is None:
            o += [0.0, 0.0]
        else:
            o += [_clip((e.end[0] * 0.5 - s.x) / 8.0), _clip((e.end[1] - s.y) / 8.0)]
    if e0 is None:
        o += [0.0, 0.0]
    else:
        o += [_clip((e0.start[0] * 0.5 - s.x) / 4.0), _clip((e0.start[1] - s.y) / 4.0)]
    gx, gy = goal_xy
    o += [_clip((gx - s.x) / 32.0), _clip((gy - s.y) / 32.0)]
    kind = [0.0] * N_KINDS
    if e0 is not None:
        kind[e0.kind] = 1.0
    o += kind
    o += [float(body.leg_mult), 1.0 if body.can_jump else 0.0, 1.0 if cooldown > 0 else 0.0]
    cx, cy = math.floor(s.x), math.floor(s.y + 1e-6)
    for dy in range(-WIN_DOWN, WIN_UP + 1):
        for dx in range(-WIN_LEFT, WIN_RIGHT + 1):
            x, y = cx + dx, cy + dy
            if grid.is_solid(x, y):
                v = 1.0
            elif grid.hazard_at(x, y) > 0:
                v = -1.0
            elif grid.is_climbable(x, y):
                v = 0.5
            else:
                v = 0.0
            o.append(v)
    pa = [0.0] * N_ACTIONS
    if 0 <= prev_action < N_ACTIONS:
        pa[prev_action] = 1.0
    o += pa
    assert len(o) == OBS_DIM, (len(o), OBS_DIM)
    return o
