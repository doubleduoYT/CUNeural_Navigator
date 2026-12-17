"""Closed-loop route following, stuck detection and the navigation session.

``RouteFollower`` turns the planner's edges into one key combination per
physics tick. It is the deterministic baseline controller and the safety
fallback for the learned policy. ``NavAgent`` owns the target, replans on
deviation, detects loops/stalls, and stops on arrival, cancellation or
failure. The same logic runs in the game plugin (plugin/NavCore/Agent.cs).
"""
from __future__ import annotations

import math
from collections import deque
from dataclasses import dataclass, replace

from .blocknav import (CLIMB, CLIMB_MOVE, CRAWL, CROUCH, DISMOUNT, DROP, GRAB, JUMP, STEP,
                       WALK, Edge, NavSettings, Planner)
from .physics import ACTIONS, NO_KEYS, BodyParams, Grid, Keys, action_index

IDLE, PLANNING, MOVING, ARRIVED, UNREACHABLE, STUCK, CANCELLED, ERROR = (
    "idle", "planning", "moving", "arrived", "unreachable", "stuck", "cancelled", "error")


@dataclass
class Obs:
    """What the controller may read each tick (all available in the game)."""
    x: float
    y: float
    vx: float
    vy: float
    grounded: bool
    climbing: bool
    crouch: float = 0.0

    @classmethod
    def of(cls, s) -> "Obs":
        return cls(s.x, s.y, s.vx, s.vy, s.grounded, s.climbing, s.crouch)


def stop_distance(v: float, body: BodyParams) -> float:
    # Ground slowdown multiplies speed by (1 - slowdown*leg) every tick.
    r = 1.0 - body.slowdown * body.leg_mult
    if r <= 0 or r >= 1:
        return 0.0
    return abs(v) * body.dt * r / (1.0 - r)


class RouteFollower:
    ALIGN_TOL = 0.3
    ARRIVE_TOL = 0.45

    def __init__(self, body: BodyParams):
        self.body = body
        self.route: list[Edge] = []
        self.i = 0
        self.phase = "align"
        self.t = 0
        self.prog_i = 0
        self.prog_t = 0
        self.inputs = 0
        self.last = NO_KEYS

    def set_route(self, route):
        self.route = list(route or [])
        self.i, self.phase, self.t, self.prog_i, self.prog_t = 0, "align", 0, 0, 0

    @property
    def edge(self):
        return self.route[self.i] if self.i < len(self.route) else None

    @property
    def done(self):
        return self.i >= len(self.route)

    def _advance(self):
        self.i += 1
        self.phase, self.t, self.prog_i, self.prog_t = "align", 0, 0, 0

    def _continues(self, d: int) -> bool:
        """Next edge also walks in direction d (keep momentum)."""
        if self.i + 1 >= len(self.route):
            return False
        n = self.route[self.i + 1]
        return n.kind in (WALK, STEP, CRAWL) and (n.end[0] - n.start[0]) * d > 0

    def _run_end(self, d: int) -> float:
        """x where the current straight run of walk/step/crawl edges in direction d ends."""
        j = self.i
        while j + 1 < len(self.route):
            n = self.route[j + 1]
            if not (n.kind in (WALK, STEP, CRAWL) and (n.end[0] - n.start[0]) * d > 0):
                break
            j += 1
        return self.route[j].end[0] * 0.5

    def _walk_keys(self, o: Obs, tx: float, crouch: bool, keep_going=False) -> Keys:
        dx = tx - o.x
        if abs(dx) < 0.08 or (abs(dx) < 0.25 and abs(o.vx) > 0.5 and o.vx * dx < 0):
            return Keys(down=crouch)
        d = 1 if dx > 0 else -1
        # Coast early enough to stop at the end of the whole straight run (half-block
        # edges are far shorter than the stopping distance at running speed).
        bx = self._run_end(d) if keep_going else tx
        if o.vx * d > 0 and stop_distance(o.vx, self.body) >= abs(bx - o.x) - 0.05:
            return Keys(down=crouch)
        return Keys(left=d < 0, right=d > 0, down=crouch)

    def act(self, o: Obs) -> Keys:
        k = self._act(o)
        if k != self.last and k.any():
            self.inputs += 1
        self.last = k
        return k

    def deviated(self, o: Obs) -> bool:
        """True when the body is at rest somewhere the route does not expect."""
        e = self.edge
        if e is None or self.phase == "exec":
            return False
        if self.phase == "lost":
            return True
        if not (o.grounded or o.climbing) or abs(o.vx) > 1.0:
            return False
        sx, sy = e.start[0] * 0.5, e.start[1]
        tx, ty = e.end[0] * 0.5, e.end[1]
        on_start = abs(o.y - sy) < 0.35 and abs(o.x - sx) < 1.6
        on_end = abs(o.y - ty) < 0.35 and abs(o.x - tx) < 1.6
        if e.kind in (WALK, STEP, CRAWL):
            lo, hi = min(sx, tx) - 1.0, max(sx, tx) + 1.0
            return not (lo <= o.x <= hi and min(sy, ty) - 0.35 <= o.y <= max(sy, ty) + 0.35)
        return not (on_start or on_end)

    def _act(self, o: Obs) -> Keys:
        while True:
            e = self.edge
            if e is None:
                return NO_KEYS
            tx, ty = e.end[0] * 0.5, e.end[1]
            crouch = e.end[2] == CROUCH or e.kind == CRAWL
            if e.kind in (WALK, STEP, CRAWL):
                d = 1 if tx > e.start[0] * 0.5 else -1
                keep = self._continues(d)
                if abs(o.x - tx) < (self.ARRIVE_TOL if keep else 0.12) and abs(o.y - ty) < 0.3 and (o.grounded or keep):
                    self._advance()
                    continue
                return self._walk_keys(o, tx, crouch, keep_going=keep)
            if e.kind == GRAB:
                if o.climbing:
                    self._advance()
                    continue
                return Keys(up=True)
            if e.kind == CLIMB_MOVE:
                if not o.climbing:
                    return Keys(up=True)
                dy = ty - o.y
                if abs(dy) < 0.15 and abs(o.vy) < 2.0:
                    self._advance()
                    continue
                lead = abs(o.vy) * 0.08
                if abs(dy) <= lead:
                    return NO_KEYS
                return Keys(up=dy > 0, down=dy < 0)
            # Program edges: JUMP / DROP / DISMOUNT
            if self.phase == "align":
                sx = e.start[0] * 0.5
                if e.start[2] == CLIMB:
                    if not o.climbing:
                        return Keys(up=True)
                    if abs(o.y - e.start[1]) > 0.2 or abs(o.vy) > 1.5:
                        dy = e.start[1] - o.y
                        return Keys(up=dy > 0, down=dy < 0) if abs(dy) > 0.1 else NO_KEYS
                elif abs(o.x - sx) > self.ALIGN_TOL or abs(o.vx) > 2.0 or not o.grounded:
                    if not o.grounded:
                        return NO_KEYS
                    if abs(o.x - sx) <= self.ALIGN_TOL:
                        return Keys(down=e.start[2] == CROUCH)  # close enough: let it stop
                    return self._walk_keys(o, sx, e.start[2] == CROUCH)
                self.phase, self.prog_i, self.prog_t = "exec", 0, 0
            if self.phase == "exec":
                if self.prog_i < len(e.program):
                    a, n = e.program[self.prog_i]
                    keys = ACTIONS[a]
                    self.prog_t += 1
                    if self.prog_t >= n:
                        self.prog_i += 1
                        self.prog_t = 0
                    # Closed-loop correction while airborne once the program's
                    # last directional segment is over.
                    if (not o.grounded and not o.climbing and not (keys.left or keys.right)
                            and self.prog_i > self._last_dir(e)):
                        return self._air_steer(o, tx, ty, keys)
                    return keys
                self.phase = "settle"
            if self.phase == "settle":
                if (o.grounded or o.climbing) and abs(o.vy) < 0.5:
                    if abs(o.x - tx) < 0.2 or (e.end[2] == CLIMB and o.climbing):
                        self._advance()
                        continue
                    if o.grounded and abs(o.y - ty) < 0.35 and abs(o.x - tx) < 3.0:
                        return self._walk_keys(o, tx, crouch)
                    self.phase = "lost"  # landed elsewhere -> agent replans
                    return NO_KEYS
                return self._air_steer(o, tx, ty, NO_KEYS)
            return NO_KEYS

    @staticmethod
    def _last_dir(e) -> int:
        last = -1
        for j, (a, _) in enumerate(e.program):
            if ACTIONS[a].left or ACTIONS[a].right:
                last = j
        return last

    def _air_steer(self, o: Obs, tx, ty, base: Keys) -> Keys:
        if o.grounded or o.climbing:
            return base
        dx = tx - o.x
        # Predict horizontal drift without input (air slowdown).
        r = 1.0 - self.body.slowdown * self.body.leg_mult * 0.5
        drift = o.vx * self.body.dt * r / (1.0 - r) if 0 < r < 1 else 0.0
        err = dx - drift
        if abs(err) < 0.3:
            return Keys(jump=base.jump)
        return Keys(left=err < 0, right=err > 0, jump=base.jump)


class NavAgent:
    """Target lifecycle + planning + following + stuck/loop detection."""

    REPLAN_LIMIT = 6
    STALL_SECONDS = 4.0

    def __init__(self, grid: Grid, body: BodyParams, settings: NavSettings = NavSettings()):
        self.grid, self.body, self.settings = grid, body, settings
        self.planner = Planner(grid, body, settings)
        self.follower = RouteFollower(body)
        self.status = IDLE
        self.goal = None
        self.goal_xy = None
        self.route = None
        self.replans = 0
        self.ticks = 0
        self.best_remaining = math.inf
        self.since_progress = 0
        self.plan_wait = 0
        self.visits = deque(maxlen=400)
        self.reason = ""

    # -- lifecycle -------------------------------------------------------
    def set_goal_xy(self, x: float, y: float) -> str:
        self.goal_xy = (x, y)
        self.goal = self.planner.goal_node(x, y)
        self.replans = 0
        self.ticks = 0
        self.best_remaining = math.inf
        self.since_progress = 0
        self.plan_wait = 0
        self.visits.clear()
        if self.goal is None:
            return self._finish(UNREACHABLE, "no standing place near the target")
        self.status = PLANNING
        return self.status

    def cancel(self, reason="cancelled"):
        return self._finish(CANCELLED, reason)

    def _finish(self, status, reason=""):
        self.status, self.reason = status, reason
        self.follower.set_route([])
        return status

    def set_grid(self, grid: Grid):
        self.grid = grid
        self.planner = Planner(grid, self.body, self.settings)

    def set_body(self, body: BodyParams):
        if body != self.body:
            self.body = body
            self.follower.body = body
            self.planner = Planner(self.grid, body, self.settings)

    def remaining(self) -> float:
        r = self.follower.route
        return sum(e.cost for e in r[self.follower.i:]) if r else 0.0

    LIQUID_HAZARD = 0.5  # hazard level the game adapter gives liquid cells

    def _replan(self, o: Obs) -> bool:
        if not (o.grounded or o.climbing):
            return False  # plan only from a supported pose
        planner = self.planner
        start = planner.rest_node(o.x, o.y, climbing=o.climbing, crouched=o.crouch > 0.5)
        if start is None:
            # Already standing in liquid: plan a way out that may cross liquid but
            # never a damaging hazard. The goal itself stays a fully safe pose.
            esc = Planner(self.grid, self.body, replace(
                self.settings, max_hazard=max(self.settings.max_hazard, self.LIQUID_HAZARD)))
            start = esc.rest_node(o.x, o.y, climbing=o.climbing, crouched=o.crouch > 0.5)
            planner = esc
        if start is None:
            return False  # not at rest yet; try next tick
        route = planner.plan(start, self.goal)
        self.replans += 1
        if route is None:
            self._finish(UNREACHABLE, "no safe route")
            return True
        self.route = route
        self.follower.set_route(route)
        self.status = MOVING if route else ARRIVED
        if not route:
            self._finish(ARRIVED)
        return True

    # -- per tick --------------------------------------------------------
    def tick(self, o: Obs, manual_input: bool = False) -> Keys:
        if manual_input and self.status in (PLANNING, MOVING):
            self.cancel("manual input")
            return NO_KEYS
        if self.status not in (PLANNING, MOVING):
            return NO_KEYS
        self.ticks += 1
        if self.status == PLANNING:
            if not self._replan(o):
                # No valid start pose (airborne, or resting somewhere the model has
                # no pose for): wait, but never forever.
                self.plan_wait += 1
                if self.plan_wait * self.body.dt > self.STALL_SECONDS:
                    self._finish(STUCK, "no valid standing pose here")
                return NO_KEYS
            self.plan_wait = 0
            if self.status != MOVING:
                return NO_KEYS
        f = self.follower
        if f.done:
            if (o.grounded or o.climbing) and abs(o.vx) < 1.0:
                self._finish(ARRIVED)
                return NO_KEYS
        elif f.deviated(o):
            if self.replans >= self.REPLAN_LIMIT:
                self._finish(STUCK, "repeated deviation")
                return NO_KEYS
            self.status = PLANNING
            return self.tick(o)
        # Progress / loop detection.
        rem = self.remaining()
        if rem < self.best_remaining - 1e-6:
            self.best_remaining = rem
            self.since_progress = 0
        else:
            self.since_progress += 1
        cell = (round(o.x), round(o.y))
        self.visits.append(cell)
        if self.since_progress * self.body.dt > self.STALL_SECONDS:
            if self.replans >= self.REPLAN_LIMIT:
                self._finish(STUCK, "no progress")
                return NO_KEYS
            self.since_progress = 0
            self.status = PLANNING
            return NO_KEYS
        return f.act(o)
