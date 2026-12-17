"""Write tests/fixtures/parity.json: Python reference results the C# core must reproduce.

  python scripts/make_parity_fixtures.py
"""
from __future__ import annotations

import json
import os
import random
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from navigator import features
from navigator.blocknav import NavSettings, Planner, STAND
from navigator.follow import ARRIVED, NavAgent, Obs
from navigator.levels import generate
from navigator.physics import ACTIONS, BodyParams, BodyState, settle, step

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "tests", "fixtures", "parity.json")


def body_dict(b):
    return b.to_dict()


def main():
    rng = random.Random(7)
    cases = []
    bodies = [BodyParams(), BodyParams(leg_mult=0.7, run_speed=17.5), BodyParams(can_jump=False)]
    for seed in (1000003, 1000017, 1000029):
        g = generate(seed)
        for bi, body in enumerate(bodies):
            pl = Planner(g, body, NavSettings())
            nodes = [(hx, y, STAND) for hx in range(4, 2 * g.width - 4, 3) for y in range(1, g.height)
                     if pl.valid((hx, y, STAND))]
            queries = []
            for qi in range(3):
                s, t = rng.choice(nodes), rng.choice(nodes)
                if qi == 0:
                    t = s
                    for _ in range(10):
                        es = pl.edges(t)
                        if es:
                            t = rng.choice(es).end
                r = pl.plan(s, t)
                queries.append({"start": list(s), "goal": list(t),
                                "route": None if r is None else [e.to_dict() for e in r],
                                "expansions": pl.expansions})
            # Physics trace with a fixed random action sequence.
            st = settle(g, body, pl.start_state(nodes[0]))
            acts = [rng.randrange(len(ACTIONS)) for _ in range(120)]
            trace = []
            for a in acts:
                step(g, body, st, ACTIONS[a])
                trace.append([st.x, st.y, st.vx, st.vy, int(st.grounded), int(st.climbing), st.crouch])
            # Full agent run (deterministic follower) toward a random goal.
            s0 = nodes[len(nodes) // 3]
            goal = s0
            for _ in range(8):
                es = pl.edges(goal)
                if es:
                    goal = rng.choice(es).end
            ag = NavAgent(g, body, NavSettings())
            st = settle(g, body, pl.start_state(s0))
            ag.set_goal_xy(goal[0] * 0.5, goal[1] + 1.0)
            keys_log = []
            feats = None
            for t in range(1500):
                k = ag.tick(Obs.of(st))
                keys_log.append(ACTIONS.index(k))
                if ag.status not in ("planning", "moving"):
                    break
                if t == 20:
                    feats = features.build(g, body, st, ag.follower.route, ag.follower.i,
                                           ag.goal_xy, keys_log[-1], st.cooldown)
                step(g, body, st, k)
            gn = pl.goal_node(goal[0] * 0.5 + 0.3, goal[1] + 2.2)
            cases.append({
                "level": seed, "grid": g.to_dict(), "body": body_dict(body), "queries": queries,
                "trace": {"start": list(nodes[0]), "actions": acts, "states": trace},
                "agent": {"start": list(s0), "goal_xy": [goal[0] * 0.5, goal[1] + 1.0], "keys": keys_log,
                          "status": ag.status, "final": [st.x, st.y], "replans": ag.replans,
                          "features_t20": feats},
                "goal_node": {"xy": [goal[0] * 0.5 + 0.3, goal[1] + 2.2], "node": None if gn is None else list(gn)},
            })
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w") as f:
        json.dump({"spec": features.OBS_SPEC, "cases": cases}, f)
    n_routes = sum(q["route"] is not None for c in cases for q in c["queries"])
    print(f"wrote {OUT}: {len(cases)} cases, {n_routes} reachable routes, "
          f"agents arrived {sum(c['agent']['status'] == ARRIVED for c in cases)}/{len(cases)}")


if __name__ == "__main__":
    main()
