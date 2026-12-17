"""Goal-conditioned local-movement environment (SYNTHETIC physics).

Each episode samples a procedural level, a body (healthy or injured), a start
pose and a reachable goal. A* plans the global route; the policy chooses one
key combination every ``decision_ticks`` physics ticks and is rewarded for
real progress along the route (potential-based, so loops cannot farm reward),
arrival, and penalized for time, jumps, input churn, bumps, hazards, hard
landings, stalls and replans. Episodes end on arrival, fall/ragdoll, stall or
timeout.
"""
from __future__ import annotations

import math
import random

import gymnasium as gym
import numpy as np

from . import features
from .blocknav import CLIMB, CRAWL, STEP, WALK, NavSettings, Planner
from .follow import Obs, RouteFollower
from .levels import EVAL_SEEDS, TRAIN_SEEDS, generate
from .physics import ACTIONS, BodyParams, BodyState, settle, step


REWARD = dict(progress=1.0, arrive=3.0, time=0.004, jump=0.05, churn=0.003, bump=0.02,
              hazard=0.3, hard_landing=1.0, ragdoll=3.0, stall=1.0, replan=0.1)


def advance_index(route, idx, s) -> int:
    """Route index the learned policy observes. The deployed policy must use this
    same rule (plugin: LearnedPolicy.Advance), not the deterministic follower's."""
    while idx < len(route):
        e = route[idx]
        at_rest = (s.grounded or s.climbing) and abs(s.vy) < 0.5
        if at_rest and abs(s.x - e.end[0] * 0.5) < 0.45 and abs(s.y - e.end[1]) < 0.3:
            idx += 1
        else:
            break
    return idx


class LevelPool:
    """Levels with their planners (edge caches persist across episodes)."""

    def __init__(self, seeds, size, rng):
        self.seeds = list(seeds)[:size]
        self.cache = {}
        self.rng = rng

    def get(self, body: BodyParams, settings: NavSettings):
        seed = self.rng.choice(self.seeds)
        key = (seed, body.leg_mult, body.can_jump)
        if key not in self.cache:
            if len(self.cache) > 256:
                self.cache.pop(next(iter(self.cache)))
            self.cache[key] = Planner(generate(seed), body, settings)
        return seed, self.cache[key]


class NavEnv(gym.Env):
    metadata = {"render_modes": []}

    def __init__(self, split="train", pool_size=48, decision_ticks=1, seed=None,
                 injuries=True, max_goal_edges=40):
        super().__init__()
        self.rng = random.Random(seed)
        self.pool = LevelPool(TRAIN_SEEDS if split == "train" else EVAL_SEEDS, pool_size, self.rng)
        self.decision_ticks = decision_ticks
        self.injuries = injuries
        self.max_goal_edges = max_goal_edges
        self.settings = NavSettings()
        self.observation_space = gym.spaces.Box(-2.0, 2.0, (features.OBS_DIM,), np.float32)
        self.action_space = gym.spaces.Discrete(features.N_ACTIONS)

    # ------------------------------------------------------------------
    def _body(self):
        if not self.injuries or self.rng.random() < 0.6:
            return BodyParams()
        leg = self.rng.choice((0.85, 0.7, 0.55))
        return BodyParams(leg_mult=leg, run_speed=round(25.0 * leg, 3), can_jump=self.rng.random() > 0.1)

    def _sample(self):
        for _ in range(50):
            self.body = self._body()
            self.seed_id, self.planner = self.pool.get(self.body, self.settings)
            g = self.planner.grid
            nodes = [(hx, y, 0) for hx in range(4, 2 * g.width - 4, 2) for y in range(1, g.height)
                     if self.planner.valid((hx, y, 0))]
            if len(nodes) < 4:
                continue
            start = self.rng.choice(nodes)
            # Random walk on the graph for a reachable goal a few edges away.
            # Movement edges (jump/drop/climb) are favoured and walks keep their
            # direction, so goals are several blocks away and exercise every edge kind.
            n, hops, last_dir = start, self.rng.randint(4, self.max_goal_edges), 0
            for _ in range(hops):
                es = self.planner.edges(n)
                if not es:
                    break
                w = []
                for e in es:
                    dx = e.end[0] - e.start[0]
                    if e.kind not in (WALK, STEP, CRAWL):
                        w.append(3.0)
                    else:
                        w.append(2.0 if dx * last_dir > 0 else 0.5 if dx * last_dir < 0 else 1.0)
                e = self.rng.choices(es, weights=w)[0]
                if e.end[0] != e.start[0]:
                    last_dir = 1 if e.end[0] > e.start[0] else -1
                n = e.end
            if n == start or n[2] == CLIMB and self.rng.random() < 0.7:
                continue
            route = self.planner.plan(start, n)
            if route:
                return start, n, route
        raise RuntimeError("could not sample an episode")

    def reset(self, *, seed=None, options=None):
        if seed is not None:
            self.rng.seed(seed)
        self.start, self.goal, self.route = self._sample()
        self.grid = self.planner.grid
        self.s = settle(self.grid, self.body, self.planner.start_state(self.start))
        self.idx = 0
        self.prev_action = 0
        self.t = 0
        self.best_phi = self._phi()
        self.since_best = 0
        self.planned_ticks = sum(e.ticks for e in self.route)
        self.limit = int(self.planned_ticks * 2.5 + 150)
        self.stats = dict(jumps=0, inputs=0, bumps=0, hazard_ticks=0, hard_landings=0,
                          replans=0, max_impact=0.0)
        return self._obs(), {}

    def _goal_xy(self):
        return (self.goal[0] * 0.5, self.goal[1])

    def _obs(self):
        o = features.build(self.grid, self.body, self.s, self.route, self.idx, self._goal_xy(),
                           self.prev_action, self.s.cooldown)
        return np.asarray(o, dtype=np.float32)

    def _phi(self):
        """Negative estimated seconds to the goal along the current route."""
        if self.idx >= len(self.route):
            return -math.hypot(self.goal[0] * 0.5 - self.s.x, self.goal[1] - self.s.y) / 10.0
        e = self.route[self.idx]
        rest = sum(x.cost for x in self.route[self.idx + 1:])
        d = math.hypot(e.end[0] * 0.5 - self.s.x, e.end[1] - self.s.y)
        return -(rest + min(e.cost, d / max(self.body.run_speed, 5.0) + 0.05 * (d > 0.2)))

    def _advance_route(self):
        self.idx = advance_index(self.route, self.idx, self.s)

    def _at_goal(self):
        return ((self.s.grounded or self.s.climbing) and abs(self.s.vx) < 1.5 and
                abs(self.s.x - self.goal[0] * 0.5) < 0.5 and abs(self.s.y - self.goal[1]) < 0.3)

    def _maybe_replan(self):
        """Off-route at rest: replan like the in-game agent does."""
        s = self.s
        if not ((s.grounded or s.climbing) and abs(s.vx) < 0.5 and abs(s.vy) < 0.5):
            return 0.0
        if self.idx < len(self.route):
            e = self.route[self.idx]
            ok = any(abs(s.y - ny) < 0.35 and abs(s.x - nx * 0.5) < 3.0
                     for nx, ny, _ in (e.start, e.end))
            if ok:
                return 0.0
        n = self.planner.rest_node(s.x, s.y, climbing=s.climbing, crouched=s.crouch > 0.5)
        if n is None:
            return 0.0
        r = self.planner.plan(n, self.goal)
        if r is None:
            return None
        self.route, self.idx = r, 0
        self.stats["replans"] += 1
        self.best_phi = max(self.best_phi, self._phi())
        return -REWARD["replan"]

    def step(self, action):
        a = int(action)
        keys = ACTIONS[a]
        R = REWARD
        phi0 = self._phi()
        r = -R["time"] * self.decision_ticks
        if a != self.prev_action:
            r -= R["churn"]
            if keys.any():
                self.stats["inputs"] += 1
        terminated = truncated = False
        info = {}
        for _ in range(self.decision_ticks):
            step(self.grid, self.body, self.s, keys)
            self.t += 1
            if self.s.jumped:
                r -= R["jump"]
                self.stats["jumps"] += 1
            if self.s.bumped:
                r -= R["bump"]
                self.stats["bumps"] += 1
            if self.s.hazard > 0:
                r -= R["hazard"]
                self.stats["hazard_ticks"] += 1
            if self.s.landed_speed > 0:
                self.stats["max_impact"] = max(self.stats["max_impact"], self.s.landed_speed)
                if self.s.landed_speed > self.body.ragdoll_impact:
                    r -= R["ragdoll"]
                    terminated = True
                    info["fail"] = "ragdoll"
                    break
                if self.s.landed_speed > self.body.safe_impact:
                    r -= R["hard_landing"]
                    self.stats["hard_landings"] += 1
        self.prev_action = a
        self._advance_route()
        rp = self._maybe_replan()
        if rp is None:
            terminated, info["fail"] = True, "unreachable"
        else:
            r += rp
        phi1 = self._phi()
        r += R["progress"] * (phi1 - phi0)
        if phi1 > self.best_phi + 1e-4:
            self.best_phi, self.since_best = phi1, 0
        else:
            self.since_best += self.decision_ticks
        if not terminated and self._at_goal():
            r += R["arrive"]
            terminated = True
            info["success"] = True
        if not terminated and self.since_best * self.body.dt > 4.0:
            r -= R["stall"]
            terminated = True
            info["fail"] = "stall"
        if not terminated and self.t >= self.limit:
            truncated = True
            info["fail"] = "timeout"
        if terminated or truncated:
            info.update(self.episode_info(info.get("success", False)))
        return self._obs(), float(r), terminated, truncated, info

    def episode_info(self, success):
        return dict(stats=dict(self.stats), success=bool(success), seconds=self.t * self.body.dt,
                    planned_seconds=self.planned_ticks * self.body.dt, level=self.seed_id,
                    leg_mult=self.body.leg_mult)


class FollowerPolicy:
    """Deterministic baseline exposed with the same interface as an RL policy."""

    def __init__(self, env: NavEnv):
        self.env = env
        self.f = None
        self.route_id = None

    def act(self, obs=None) -> int:
        e = self.env
        if self.f is None or self.route_id != id(e.route):
            self.f = RouteFollower(e.body)
            self.f.set_route(e.route)
            self.f.i = e.idx
            self.route_id = id(e.route)
        k = self.f.act(Obs.of(e.s))
        from .physics import action_index
        return action_index(k)
