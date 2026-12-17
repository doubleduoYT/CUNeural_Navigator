"""Body-aware route planning on a block grid, validated by simulated input.

Nodes are rest poses of the body:

* ``STAND`` (hx, y): body centre at x = hx/2 (an integer block boundary, so
  the 1.6-wide body occupies the two columns either side), feet on row y.
* ``CROUCH`` (hx, y): same, with the half-height crouched body.
* ``CLIMB`` (hx, y): hanging on a rope/ladder column (hx odd: column centre).

Edges are short input programs ("macros") whose outcome is computed with the
synthetic physics in :mod:`navigator.physics`; an edge exists only if the
macro, started from rest at the node, ends at rest on another node without
touching a wall or ceiling on the way, without exceeding the safe landing
speed and without entering a hazard above the allowed level. So every edge
is something ordinary key presses can do in the simulator. Whether the same
holds in the real game is checked separately (docs/calibration.md).

The search is A* with an admissible heuristic (straight-line distance at the
fastest possible speed), so it returns the cheapest route in time+penalties.
The algorithm is mirrored in C# (plugin/NavCore/Planner.cs).
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field
from heapq import heappop, heappush
from itertools import count

from .physics import (ACTIONS, BodyParams, BodyState, Grid, Keys, action_index,
                      body_height, settle, step)

STAND, CROUCH, CLIMB = 0, 1, 2
MODE_NAMES = ("stand", "crouch", "climb")

WALK, STEP, CRAWL, JUMP, DROP, GRAB, CLIMB_MOVE, DISMOUNT = range(8)
KIND_NAMES = ("walk", "step", "crawl", "jump", "drop", "grab", "climb", "dismount")

Node = tuple  # (hx, y, mode)


@dataclass(frozen=True)
class NavSettings:
    """User-facing navigation preferences (also exposed in the in-game UI)."""
    allow_jump: bool = True
    allow_climb: bool = True
    allow_crouch: bool = True
    allow_drops: bool = True
    max_hazard: float = 0.0        # 0: never enter hazards
    impact_margin: float = 0.85    # fraction of the damage threshold allowed on landing
    jump_penalty: float = 0.35     # seconds-equivalent per jump (stamina, noise)
    hazard_weight: float = 2.0
    max_expansions: int = 20000

    def to_dict(self):
        return {k: getattr(self, k) for k in self.__dataclass_fields__}

    @classmethod
    def from_dict(cls, d):
        return cls(**{k: v for k, v in d.items() if k in cls.__dataclass_fields__})


@dataclass(frozen=True)
class Edge:
    start: Node
    end: Node
    kind: int
    cost: float
    ticks: int
    program: tuple = ()       # tuple of (action_index, ticks)
    impact: float = 0.0
    hazard: float = 0.0

    @property
    def kind_name(self):
        return KIND_NAMES[self.kind]

    def to_dict(self):
        return {"start": list(self.start), "end": list(self.end), "kind": self.kind_name,
                "cost": round(self.cost, 6), "ticks": self.ticks,
                "program": [list(p) for p in self.program]}


def _a(**kw) -> int:
    return action_index(Keys(**kw))


def macros(direction: int) -> list[tuple[int, tuple]]:
    """Candidate input programs in one direction: (kind, ((action, ticks), ...)).

    The last element of every program is 'idle until settled' (ticks = 0).
    """
    d_jump = _a(left=direction < 0, right=direction > 0, jump=True)
    d_move = _a(left=direction < 0, right=direction > 0)
    jump = _a(jump=True)
    out = []
    for k in (2, 4, 7, 11, 16, 24, 34):
        out.append((JUMP, ((d_jump, k), (jump, 30), (0, 0))))
    for j in (4, 9, 15):
        for k in (4, 8, 14, 40):
            out.append((JUMP, ((jump, j), (d_jump, k), (jump, 30), (0, 0))))
    # Short hops (jump released after 3 ticks): low rooms and 1-2 block obstacles.
    for k in (6, 12, 20):
        out.append((JUMP, ((d_jump, 3), (d_move, k), (0, 0))))
    for k in (3, 6, 10, 16):
        out.append((DROP, ((d_move, k), (0, 0))))
    return out


MACROS = {-1: macros(-1), 1: macros(1)}
SETTLE_LIMIT = 150


def _near(a, b) -> bool:
    return a[1] == b[1] and a[2] == b[2] and abs(a[0] - b[0]) <= Planner.LANDING_SLACK


class Planner:
    def __init__(self, grid: Grid, body: BodyParams, settings: NavSettings = NavSettings()):
        self.grid, self.body, self.settings = grid, body, settings
        self._edges: dict = {}
        self.expansions = 0

    # ---------------------------------------------------------------- poses
    def body_clear(self, hx: int, y: float, height: float) -> bool:
        x = hx * 0.5
        hw = self.body.width * 0.5
        return not self.grid.box_hits(x - hw, y, x + hw, y + height)

    SUPPORT_MARGIN = 0.4

    def supported(self, hx: int, y: int) -> bool:
        """Ground under the middle of the body, not just under its edge: the
        controller stops within ~0.5 block, so a pose that overhangs a ledge by
        more than SUPPORT_MARGIN could end with the body falling off it."""
        x = hx * 0.5
        hw = max(0.1, self.body.width * 0.5 - self.SUPPORT_MARGIN)
        return self.grid.box_hits(x - hw, y - 0.05, x + hw, y)

    def hazard(self, hx, y, height):
        x = hx * 0.5
        hw = self.body.width * 0.5
        return self.grid.box_hazard(x - hw, y, x + hw, y + height)

    def valid(self, n: Node) -> bool:
        hx, y, mode = n
        if mode == CLIMB:
            return (self.settings.allow_climb and
                    self.grid.climb_column(hx * 0.5, y, y + self.body.height) is not None
                    and self.body_clear(hx, y, self.body.height)
                    and self.hazard(hx, y, self.body.height) <= self.settings.max_hazard)
        h = self.body.height if mode == STAND else self.body.crouch_height
        if mode == CROUCH and not self.settings.allow_crouch:
            return False
        if not (self.body_clear(hx, y, h) and self.supported(hx, y)):
            return False
        if mode == CROUCH and self.body_clear(hx, y, self.body.height):
            return False  # crouch nodes only where standing is impossible
        return self.hazard(hx, y, h) <= self.settings.max_hazard

    def rest_node(self, x: float, y: float, climbing=False, crouched=False):
        """Nearest valid node to a body pose, or None."""
        yi = round(y)
        # 0.4: real surfaces (props, partial blocks) can sit off the block grid.
        if abs(y - yi) > 0.4:
            return None
        if climbing:
            hx = math.floor(x) * 2 + 1
            n = (hx, yi, CLIMB)
            return n if self.valid(n) else None
        base = round(x * 2)
        # up to one block either side: a body resting on a ledge lip snaps inwards
        cands = sorted({base + d for d in range(-2, 3)}, key=lambda h: (abs(h * 0.5 - x), h))
        for hx in cands:
            for mode in ((CROUCH, STAND) if crouched else (STAND, CROUCH)):
                n = (hx, yi, mode)
                if self.valid(n):
                    return n
        return None

    def goal_node(self, x: float, y: float, radius: int = 6):
        """Valid standing node nearest to a clicked world point (block units).

        Prefers nodes whose body covers the point, then the one horizontally
        closest to it, then the closest feet row."""
        best, bestd = None, None
        cx = round(x * 2)
        for dy in range(-radius - 5, radius + 1):
            for dx in range(-2 * radius, 2 * radius + 1):
                hh, yy = cx + dx, math.floor(y) + dy
                for mode in (STAND, CROUCH, CLIMB):
                    if mode == CLIMB and hh % 2 == 0:
                        continue
                    n = (hh, yy, mode)
                    if not self.valid(n):
                        continue
                    h = self.body.height if mode != CROUCH else self.body.crouch_height
                    nx = hh * 0.5
                    inside = yy - 0.01 <= y <= yy + h and abs(nx - x) <= 1.0
                    d = (0.0 if inside else math.hypot(nx - x, max(0.0, yy - y, y - (yy + h))))
                    key = (round(d, 6), round(abs(nx - x), 6), abs(dy), mode, hh)
                    if bestd is None or key < bestd:
                        best, bestd = n, key
        return best

    # ---------------------------------------------------------------- edges
    def edges(self, n: Node) -> list[Edge]:
        e = self._edges.get(n)
        if e is None:
            e = self._edges[n] = self._make_edges(n)
        return e

    def _edge(self, start, end, kind, ticks, program=(), impact=0.0, hazard=0.0):
        s = self.settings
        cost = ticks * self.body.dt
        if kind in (JUMP, DISMOUNT):
            cost += s.jump_penalty
        cost += hazard * s.hazard_weight
        cost += 0.02  # per-edge decision cost: prefer fewer, longer moves
        return Edge(start, end, kind, cost, ticks, tuple(program), impact, hazard)

    def _make_edges(self, n: Node) -> list[Edge]:
        if not self.valid(n):
            return []
        hx, y, mode = n
        out: dict = {}

        def add(e: Edge):
            old = out.get(e.end)
            if old is None or (e.cost, e.kind) < (old.cost, old.kind):
                out[e.end] = e

        speed = max(self.body.run_speed, 1e-3)
        walk_ticks = max(1, math.ceil(0.5 / speed / self.body.dt))
        if mode in (STAND, CROUCH):
            h = self.body.height if mode == STAND else self.body.crouch_height
            for d in (-1, 1):
                for m in (STAND, CROUCH):
                    t = (hx + d, y, m)
                    if self.valid(t):
                        kind = CRAWL if CROUCH in (mode, m) else WALK
                        k = walk_ticks * (2 if kind == CRAWL else 1)
                        act = _a(left=d < 0, right=d > 0, down=kind == CRAWL)
                        add(self._edge(n, t, kind, k, ((act, k),),
                                       hazard=self.hazard(hx + d, y, h)))
                # One-block step up (automatic) and step down.
                for dy, kind in ((1, STEP), (-1, STEP)):
                    t = (hx + 2 * d, y + dy, STAND)
                    if mode == STAND and self.valid(t) and self.body_clear(hx + d, max(y, y + dy), self.body.height):
                        k = walk_ticks * 3
                        act = _a(left=d < 0, right=d > 0)
                        add(self._edge(n, t, kind, k, ((act, k),)))
            if mode == STAND:
                if self.settings.allow_climb:
                    cx = self.grid.climb_column(hx * 0.5, y, y + self.body.height)
                    if cx is not None:
                        t = (round(cx * 2), y, CLIMB)
                        if self.valid(t):
                            add(self._edge(n, t, GRAB, 10, ((_a(up=True), 10),)))
                for d in (-1, 1):
                    for kind, prog in MACROS[d]:
                        if kind == JUMP and not (self.settings.allow_jump and self.body.can_jump):
                            continue
                        if kind == DROP and not self.settings.allow_drops:
                            continue
                        r = self.simulate(n, prog)
                        if r is not None:
                            add(r)
        else:  # CLIMB
            for dy in (-1, 1):
                t = (hx, y + dy, CLIMB)
                if self.valid(t):
                    k = max(1, math.ceil(1.0 / (self.body.climb_speed * self.body.leg_mult) / self.body.dt))
                    add(self._edge(n, t, CLIMB_MOVE, k, ((_a(up=dy > 0, down=dy < 0), k),)))
            # Step off onto ground at the same height (walk sideways).
            for d in (-1, 1):
                for hxs in (hx + d, hx + 3 * d):
                    t = (hxs, y, STAND)
                    if self.valid(t):
                        r = self.simulate(n, ((_a(left=d < 0, right=d > 0), 8), (0, 0)), kind=DISMOUNT)
                        if r is not None:
                            add(r)
                if self.settings.allow_jump and self.body.can_jump:
                    for k in (3, 8, 16):
                        prog = ((_a(left=d < 0, right=d > 0, jump=True), k), (_a(jump=True), 30), (0, 0))
                        r = self.simulate(n, prog, kind=DISMOUNT)
                        if r is not None:
                            add(r)
            r = self.simulate(n, ((_a(down=True), 60), (0, 0)), kind=DROP)
            if r is not None:
                add(r)
        return sorted(out.values(), key=lambda e: (e.end, e.kind))

    def start_state(self, n: Node) -> BodyState:
        hx, y, mode = n
        s = BodyState(x=hx * 0.5, y=float(y))
        if mode == CLIMB:
            s.climbing, s.climb_x = True, hx * 0.5
        if mode == CROUCH:
            s.crouch = 1.0
        return settle(self.grid, self.body, s)

    # Take-off perturbations every program edge must tolerate: (dx, dvx).
    PERTURB = ((0.0, 0.0), (-0.25, -2.0), (0.25, 2.0))
    LANDING_SLACK = 3  # half-blocks

    def simulate(self, n: Node, program, kind=None):
        """Run an input program from rest at ``n``; return the Edge or None.

        Displaced/moving take-offs must also land safely on the same row, in the
        same mode and within 1.5 blocks of the nominal landing (the follower walks
        the rest), so small execution differences and game/simulator mismatch do
        not turn the edge into a fall."""
        nominal = None
        for i, (dx, dvx) in enumerate(self.PERTURB):
            if n[2] == CLIMB and i > 0:
                break
            r = self._simulate_once(n, program, kind, dx, dvx)
            if r is None:
                return None
            if nominal is None:
                nominal = r
            elif not _near(r[0], nominal[0]):
                return None
            else:
                nominal = (nominal[0], nominal[1], max(nominal[2], r[2]), max(nominal[3], r[3]), nominal[4])
        end, ticks, impact, hazard, flat = nominal
        k = kind if kind is not None else (JUMP if any(ACTIONS[a].jump for a, _ in flat) else DROP)
        prog = tuple((a, kk) for a, kk in flat if kk > 0)
        used = sum(kk for _, kk in prog)
        if ticks > used:
            prog = prog + ((0, ticks - used),)
        else:
            out, left = [], ticks
            for a, kk in prog:
                out.append((a, min(kk, left)))
                left -= min(kk, left)
                if left <= 0:
                    break
            prog = tuple(out)
        return self._edge(n, end, k, ticks, prog, impact, hazard)

    def _simulate_once(self, n, program, kind, dx, dvx):
        p, g = self.body, self.grid
        s = self.start_state(n)
        if dx or dvx:
            hw = p.width * 0.5
            if g.box_hits(s.x + dx - hw, s.y, s.x + dx + hw, s.y + body_height(p, s)):
                return None
            s.x += dx
            s.vx = dvx
            settle(g, p, s)
            if not s.grounded and not s.climbing:
                return None
        ticks, impact, hazard, airborne = 0, 0.0, 0.0, False
        # Landing no lower than the take-off point is never harder than the jump
        # itself (the game damages limbs only above jump speed), so flat and upward
        # jumps are always allowed; the margin applies to falls below the take-off.
        limit = max(p.safe_impact * self.settings.impact_margin, p.jump_velocity * 1.02)
        flat = list(program)
        for a, k in flat:
            keys = ACTIONS[a]
            run = k if k > 0 else SETTLE_LIMIT
            for i in range(run):
                step(g, p, s, keys)
                ticks += 1
                if s.bumped:
                    return None
                if s.landed_speed > 0:
                    impact = max(impact, s.landed_speed)
                    if impact > limit:
                        return None
                hazard = max(hazard, s.hazard)
                if hazard > self.settings.max_hazard:
                    return None
                if not s.grounded and not s.climbing:
                    airborne = True
                if k == 0 and (s.grounded or s.climbing) and abs(s.vx) < 0.5 and abs(s.vy) < 0.5:
                    break
            else:
                if k == 0:
                    return None
        if not airborne and kind is None:
            return None  # macros are for leaving the ground; walking is handled discretely
        end = self.rest_node(s.x, s.y, climbing=s.climbing, crouched=s.crouch > 0.5)
        if end is None or end == n:
            return None
        if abs(end[0] * 0.5 - s.x) > 0.75:
            return None
        return end, ticks, impact, hazard, flat

    # ---------------------------------------------------------------- search
    def heuristic(self, n: Node, goal: Node) -> float:
        dx = abs(n[0] - goal[0]) * 0.5
        dy = n[1] - goal[1]
        vmax = max(self.body.run_speed, self.body.climb_speed, 1e-3)
        # Falling can be fast; climbing up is bounded by climb/jump speed.
        return dx / vmax if dy >= 0 else max(dx / vmax, -dy / max(self.body.climb_speed * 2.0, 1e-3))

    def plan(self, start: Node, goal: Node):
        """Cheapest edge list from start to goal, [] if already there, None if unreachable."""
        self.expansions = 0
        if start is None or goal is None or not self.valid(start) or not self.valid(goal):
            return None
        if start == goal:
            return []
        order = count()
        frontier = [(self.heuristic(start, goal), next(order), 0.0, start)]
        best = {start: 0.0}
        parent = {}
        closed = set()
        while frontier:
            _, _, g, n = heappop(frontier)
            if n in closed:
                continue
            closed.add(n)
            if n == goal:
                route = []
                while n != start:
                    e = parent[n]
                    route.append(e)
                    n = e.start
                return route[::-1]
            self.expansions += 1
            if self.expansions > self.settings.max_expansions:
                return None
            for e in self.edges(n):
                ng = g + e.cost
                if ng < best.get(e.end, math.inf) - 1e-12:
                    best[e.end] = ng
                    parent[e.end] = e
                    heappush(frontier, (ng + self.heuristic(e.end, goal), next(order), ng, e.end))
        return None

    def reachable_closest(self, start: Node, target_xy, limit=4000):
        """Fallback goal: reachable node closest to a point (Dijkstra flood)."""
        if start is None or not self.valid(start):
            return None
        tx, ty = target_xy
        seen, q, best, bestd = {start}, [start], start, None
        i = 0
        while i < len(q) and len(q) < limit:
            n = q[i]
            i += 1
            d = math.hypot(n[0] * 0.5 - tx, n[1] - ty)
            if bestd is None or d < bestd:
                best, bestd = n, d
            for e in self.edges(n):
                if e.end not in seen:
                    seen.add(e.end)
                    q.append(e.end)
        return best


def route_summary(route) -> dict:
    if route is None:
        return {"reachable": False}
    kinds = {}
    for e in route:
        kinds[e.kind_name] = kinds.get(e.kind_name, 0) + 1
    return {"reachable": True, "edges": len(route), "cost": round(sum(e.cost for e in route), 4),
            "ticks": sum(e.ticks for e in route), "kinds": kinds}
