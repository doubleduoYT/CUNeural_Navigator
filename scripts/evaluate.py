"""Compare local controllers on held-out SYNTHETIC levels (EVAL_SEEDS, never trained on).

Controllers:
  deterministic        RouteFollower (no learning)
  ppo:<path.zip>       an SB3 PPO checkpoint (checked with navigator.compat first)
  cuneural:<path.zip>  a CUNeural checkpoint: only its compatibility is reported;
                       it is never run because its spaces do not match (see compat.py)

Writes <out>/eval.json and <out>/eval.md. Results are from the synthetic block-world
simulator only; real-game results come from the plugin's trial runner and are reported
separately.

    PYTHONPATH=. python scripts/evaluate.py --episodes 200 --out runs/eval \
        deterministic ppo:runs/ppo_bc/final.zip ppo:runs/ppo_scratch/final.zip
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import statistics
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from navigator import compat  # noqa: E402
from navigator.env import FollowerPolicy, NavEnv  # noqa: E402


def run(name, make_policy, episodes, seed):
    env = NavEnv(split="eval", seed=seed, pool_size=64)
    pol = make_policy(env)
    rows = []
    t0 = time.time()
    for ep in range(episodes):
        obs, _ = env.reset(seed=seed + ep)
        done = False
        while not done:
            a = pol(obs)
            obs, r, term, trunc, info = env.step(a)
            done = term or trunc
        rows.append(dict(seed=seed + ep, level=info["level"], leg_mult=info["leg_mult"],
                         can_jump=env.body.can_jump, start=env.start, goal=env.goal, success=info["success"], fail=info.get("fail"), seconds=info["seconds"],
                         planned=info["planned_seconds"], **info["stats"]))
    wall = time.time() - t0
    ok = [r for r in rows if r["success"]]
    fails = {}
    for r in rows:
        if r["fail"]:
            fails[r["fail"]] = fails.get(r["fail"], 0) + 1

    def mean(k, rs):
        return round(statistics.fmean(r[k] for r in rs), 4) if rs else None

    return dict(controller=name, episodes=episodes, success_rate=round(len(ok) / episodes, 4),
                trials=rows, levels=len({r["level"] for r in rows}),
                seconds_sd=round(statistics.pstdev(r["seconds"] for r in ok), 4) if ok else None,
                successful_inputs=mean("inputs", ok),
                failures=fails, time_ratio=round(statistics.fmean(r["seconds"] / max(r["planned"], 0.02) for r in ok), 4) if ok else None,
                seconds=mean("seconds", ok), jumps=mean("jumps", rows), inputs=mean("inputs", rows),
                hard_landings=mean("hard_landings", rows), hazard_ticks=mean("hazard_ticks", rows),
                bumps=mean("bumps", rows), wall_seconds=round(wall, 1))


def verify_pairs(results):
    def cases(result):
        return [(r["seed"], r["level"], r["leg_mult"], r["can_jump"], r["start"], r["goal"], r["planned"])
                for r in result["trials"]]

    for result in results[1:]:
        if cases(result) != cases(results[0]):
            raise ValueError("controller evaluation cases differ")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("controllers", nargs="+")
    ap.add_argument("--episodes", type=int, default=200)
    ap.add_argument("--seed", type=int, default=777)
    ap.add_argument("--out", default="runs/eval")
    args = ap.parse_args()
    if args.episodes < 1:
        ap.error("episodes must be positive")
    os.makedirs(args.out, exist_ok=True)
    results, refused = [], []
    for c in args.controllers:
        kind, _, path = c.partition(":")
        if kind == "deterministic":
            results.append(run("deterministic", lambda env: FollowerPolicy(env).act, args.episodes, args.seed))
        elif kind in ("ppo", "cuneural"):
            rep = compat.check(path)
            if not rep.compatible:
                refused.append(dict(controller=c, reasons=rep.reasons, observation=rep.obs, action=rep.action, policy=rep.policy))
                print(rep)
                continue
            if kind == "cuneural":
                refused.append(dict(controller=c, reasons=["unexpectedly compatible; not run as CUNeural"]))
                continue
            from stable_baselines3 import PPO
            model = PPO.load(path, device="cpu")
            results.append(run(f"ppo:{os.path.basename(os.path.dirname(path))}/{os.path.basename(path)}",
                               lambda env, m=model: (lambda o: int(m.predict(o, deterministic=True)[0])),
                               args.episodes, args.seed))
        else:
            raise SystemExit(f"unknown controller {c}")
        if kind == "ppo":
            with open(path, "rb") as f:
                results[-1]["sha256"] = hashlib.sha256(f.read()).hexdigest()
        print(json.dumps({k: v for k, v in results[-1].items() if k != "trials"}))
    verify_pairs(results)
    out = dict(data_source="synthetic block-world simulator, held-out EVAL_SEEDS", episodes=args.episodes,
               seed=args.seed, results=results, refused=refused)
    with open(os.path.join(args.out, "eval.json"), "w") as f:
        json.dump(out, f, indent=2)
    lines = ["# Local controller comparison (synthetic, held-out levels)", "",
             f"{args.episodes} episodes each, same seeds for every controller.", "",
             "| controller | success | levels | arrival s | SD s | inputs (success) | time / planned | jumps | input changes | hard landings | hazard ticks | failures |",
             "|" + "---|" * 12]
    for r in results:
        lines.append(f"| {r['controller']} | {r['success_rate']:.1%} | {r['levels']} | {r['seconds']} | {r['seconds_sd']} | {r['successful_inputs']} | {r['time_ratio']} | {r['jumps']} | {r['inputs']} | "
                     f"{r['hard_landings']} | {r['hazard_ticks']} | {r['failures'] or '-'} |")
    if refused:
        lines += ["", "## Refused checkpoints", ""]
        for r in refused:
            lines.append(f"- `{r['controller']}`: " + "; ".join(r["reasons"]))
    with open(os.path.join(args.out, "eval.md"), "w") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))


if __name__ == "__main__":
    main()
