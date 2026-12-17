"""Train the goal-conditioned local movement policy (SYNTHETIC environment).

  python scripts/train_ppo.py --out runs/ppo_scratch --timesteps 300000
  python scripts/train_ppo.py --out runs/ppo_bc --init bc --bc-steps 60000 --timesteps 300000
  python scripts/train_ppo.py --out runs/ppo_bc --resume       # continue from the last checkpoint

Writes TensorBoard logs (<out>/tb), rolling checkpoints (<out>/checkpoints),
<out>/final.zip and <out>/train_meta.json. The policy is an MLP on
``nav-obs-v1`` (navigator/features.py) with 10 discrete key actions.
"""
from __future__ import annotations

import argparse
import glob
import json
import os
import signal
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

import numpy as np
import torch
from stable_baselines3 import PPO
from stable_baselines3.common.callbacks import BaseCallback, CheckpointCallback
from stable_baselines3.common.vec_env import DummyVecEnv, SubprocVecEnv, VecMonitor

from navigator import features
from navigator.checkpoints import resume_path
from navigator.env import FollowerPolicy, NavEnv

NET_ARCH = [128, 128]


class Budget(BaseCallback):
    def __init__(self, minutes):
        super().__init__()
        self.deadline = time.time() + minutes * 60 if minutes and minutes > 0 else None

    def _on_step(self):
        return self.deadline is None or time.time() < self.deadline


def make_env(rank, seed, pool):
    def _f():
        return NavEnv(split="train", seed=seed * 1000 + rank, pool_size=pool)
    return _f


class InfoLogger(BaseCallback):
    def __init__(self):
        super().__init__()
        self.buf = []

    def _on_step(self):
        for info in self.locals.get("infos", []):
            if "success" in info and ("fail" in info or info.get("success")):
                self.buf.append(info)
        if len(self.buf) >= 50:
            succ = np.mean([i["success"] for i in self.buf])
            self.logger.record("nav/success_rate", float(succ))
            self.logger.record("nav/jumps", float(np.mean([i["stats"]["jumps"] for i in self.buf])))
            self.logger.record("nav/inputs", float(np.mean([i["stats"]["inputs"] for i in self.buf])))
            self.logger.record("nav/time_ratio", float(np.mean(
                [i["seconds"] / max(i["planned_seconds"], 1e-3) for i in self.buf if i["success"]] or [0])))
            self.buf = []
        return True


def collect_demos(n_steps, seed, pool):
    env = NavEnv(split="train", seed=seed + 777, pool_size=pool)
    pol = FollowerPolicy(env)
    X, Y = [], []
    o, _ = env.reset()
    while len(X) < n_steps:
        a = pol.act(o)
        X.append(o)
        Y.append(a)
        o, r, term, trunc, info = env.step(a)
        if term or trunc:
            o, _ = env.reset()
    return np.asarray(X, np.float32), np.asarray(Y, np.int64)


def behaviour_clone(model: PPO, X, Y, epochs=15, lr=1e-3):
    pol = model.policy
    opt = torch.optim.Adam(pol.parameters(), lr=lr)
    Xt, Yt = torch.as_tensor(X), torch.as_tensor(Y)
    n = len(X)
    for ep in range(epochs):
        perm = torch.randperm(n)
        tot, correct = 0.0, 0
        for i in range(0, n, 512):
            idx = perm[i:i + 512]
            dist = pol.get_distribution(Xt[idx])
            loss = -dist.log_prob(Yt[idx]).mean()
            opt.zero_grad()
            loss.backward()
            opt.step()
            tot += float(loss) * len(idx)
            correct += int((dist.distribution.probs.argmax(-1) == Yt[idx]).sum())
        print(f"bc epoch {ep}: nll {tot / n:.4f} acc {correct / n:.3f}", flush=True)
    return correct / n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--timesteps", type=int, default=200000)
    ap.add_argument("--envs", type=int, default=4)
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--pool", type=int, default=48)
    ap.add_argument("--init", choices=["scratch", "bc"], default="scratch")
    ap.add_argument("--bc-steps", type=int, default=50000)
    ap.add_argument("--resume", action="store_true")
    ap.add_argument("--lr", type=float, default=3e-4)
    ap.add_argument("--ent", type=float, default=0.01)
    ap.add_argument("--checkpoint-every", type=int, default=50000)
    ap.add_argument("--max-minutes", type=float, default=0, help="stop (and save) after this much training time")
    args = ap.parse_args()

    last = resume_path(args.out, args.resume)
    os.makedirs(args.out, exist_ok=True)
    ck_dir = os.path.join(args.out, "checkpoints")
    os.makedirs(ck_dir, exist_ok=True)
    existing = set(glob.glob(os.path.join(ck_dir, "*.zip")))
    fns = [make_env(i, args.seed, args.pool) for i in range(args.envs)]
    venv = VecMonitor(SubprocVecEnv(fns) if args.envs > 1 else DummyVecEnv(fns))
    meta_path = os.path.join(args.out, "train_meta.json")
    meta = json.load(open(meta_path)) if os.path.exists(meta_path) else {}

    if last is not None:
        print("resuming from", last)
        model = PPO.load(last, env=venv, tensorboard_log=os.path.join(args.out, "tb"))
    else:
        model = PPO("MlpPolicy", venv, learning_rate=args.lr, n_steps=1024, batch_size=512,
                    n_epochs=6, gamma=0.995, gae_lambda=0.95, clip_range=0.2, ent_coef=args.ent,
                    policy_kwargs=dict(net_arch=dict(pi=NET_ARCH, vf=NET_ARCH), activation_fn=torch.nn.Tanh),
                    tensorboard_log=os.path.join(args.out, "tb"), seed=args.seed, verbose=1)
        if args.init == "bc":
            t = time.time()
            X, Y = collect_demos(args.bc_steps, args.seed, args.pool)
            acc = behaviour_clone(model, X, Y)
            meta["bc"] = {"steps": int(len(X)), "accuracy": acc, "seconds": time.time() - t}
            model.save(os.path.join(args.out, "bc_init.zip"))
    meta.update({"obs_spec": features.OBS_SPEC, "obs_dim": features.OBS_DIM,
                 "n_actions": features.N_ACTIONS, "net_arch": NET_ARCH, "activation": "tanh",
                 "init": meta.get("init", args.init), "data_source": "synthetic"})
    meta.setdefault("invocations", []).append(dict(arguments=vars(args), resumed_from=str(last) if last else None))
    t0 = time.time()
    # A time budget (CI job limits) ends training cleanly with a saved model.
    signal.signal(signal.SIGTERM, lambda *_: (_ for _ in ()).throw(KeyboardInterrupt()))
    stopped = False
    try:
        model.learn(total_timesteps=args.timesteps, reset_num_timesteps=not args.resume,
                    callback=[InfoLogger(), CheckpointCallback(max(args.checkpoint_every // args.envs, 1), ck_dir, "ppo"),
                              Budget(args.max_minutes)],
                    tb_log_name="ppo")
    except KeyboardInterrupt:
        stopped = True
        print("interrupted: saving the current model")
    meta["stopped_early"] = stopped
    model.save(os.path.join(args.out, "final.zip"))
    meta["timesteps_total"] = int(model.num_timesteps)
    meta["train_seconds"] = meta.get("train_seconds", 0) + time.time() - t0
    json.dump(meta, open(meta_path, "w"), indent=2)
    # Prune only rolling files created during this invocation.
    for old in sorted(glob.glob(os.path.join(ck_dir, "*.zip")), key=os.path.getmtime)[:-3]:
        if old not in existing:
            os.remove(old)
    venv.close()


if __name__ == "__main__":
    main()
