"""Export a trained PPO policy for the in-game plugin and verify the exports.

Outputs (in --out):
  policy.onnx        obs[1,OBS_DIM] float32 -> logits[1,N_ACTIONS]
  policy.json        the same weights for the plugin's dependency-free C# MLP
  policy_check.json  inputs + reference logits (PyTorch) for parity tests
  export_report.json max |diff| PyTorch vs onnxruntime vs JSON-MLP (numpy), argmax agreement

The checkpoint is checked with navigator.compat before anything is loaded.

    PYTHONPATH=. python scripts/export_policy.py runs/ppo_bc/final.zip --out runs/export
"""
from __future__ import annotations

import argparse
import json
import os
import sys

import numpy as np
import torch

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from navigator import compat, features  # noqa: E402
from navigator.env import NavEnv  # noqa: E402


class Logits(torch.nn.Module):
    def __init__(self, policy):
        super().__init__()
        self.extractor = policy.mlp_extractor.policy_net
        self.head = policy.action_net

    def forward(self, obs):
        return self.head(self.extractor(obs))


def layers_from(module: Logits):
    out = []
    mods = list(module.extractor) + [module.head]
    for i, m in enumerate(mods):
        if isinstance(m, torch.nn.Linear):
            act = "linear"
            if i + 1 < len(mods) and isinstance(mods[i + 1], torch.nn.Tanh):
                act = "tanh"
            elif i + 1 < len(mods) and not isinstance(mods[i + 1], torch.nn.Linear):
                raise ValueError(f"unsupported activation {type(mods[i + 1]).__name__}")
            out.append(dict(W=m.weight.detach().numpy().astype(np.float32).tolist(),
                            b=m.bias.detach().numpy().astype(np.float32).tolist(), act=act))
    return out


def mlp_numpy(layers, x):
    h = x.astype(np.float32)
    for L in layers:
        h = h @ np.asarray(L["W"], np.float32).T + np.asarray(L["b"], np.float32)
        if L["act"] == "tanh":
            h = np.tanh(h)
    return h


def sample_obs(n, seed=5):
    env = NavEnv(split="eval", seed=seed, pool_size=16)
    xs = []
    rng = np.random.default_rng(seed)
    obs, _ = env.reset(seed=seed)
    while len(xs) < n:
        xs.append(obs)
        obs, _, term, trunc, _ = env.step(int(rng.integers(features.N_ACTIONS)))
        if term or trunc:
            obs, _ = env.reset()
    return np.stack(xs).astype(np.float32)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("checkpoint")
    ap.add_argument("--out", default="runs/export")
    ap.add_argument("--samples", type=int, default=256)
    args = ap.parse_args()
    compat.require_compatible(args.checkpoint)
    from stable_baselines3 import PPO
    model = PPO.load(args.checkpoint, device="cpu")
    net = Logits(model.policy).eval()
    os.makedirs(args.out, exist_ok=True)

    X = sample_obs(args.samples)
    with torch.no_grad():
        ref = net(torch.from_numpy(X)).numpy()
        sb3 = np.array([int(model.predict(x, deterministic=True)[0]) for x in X])

    onnx_path = os.path.join(args.out, "policy.onnx")
    torch.onnx.export(net, torch.zeros(1, features.OBS_DIM), onnx_path, input_names=["obs"], output_names=["logits"],
                      dynamic_axes={"obs": {0: "batch"}, "logits": {0: "batch"}}, opset_version=17, dynamo=False)
    import onnxruntime as ort
    sess = ort.InferenceSession(onnx_path, providers=["CPUExecutionProvider"])
    onnx_out = sess.run(["logits"], {"obs": X})[0]

    layers = layers_from(net)
    meta = dict(obs_spec=features.OBS_SPEC, obs_dim=features.OBS_DIM, n_actions=features.N_ACTIONS,
                source=os.path.basename(args.checkpoint))
    with open(os.path.join(args.out, "policy.json"), "w") as f:
        json.dump(dict(meta, layers=layers), f)
    js = mlp_numpy(layers, X)
    n_check = min(64, len(X))
    with open(os.path.join(args.out, "policy_check.json"), "w") as f:
        json.dump(dict(inputs=X[:n_check].tolist(), logits=ref[:n_check].tolist()), f)

    report = dict(
        checkpoint=args.checkpoint, samples=len(X),
        onnx_max_abs_diff=float(np.abs(onnx_out - ref).max()),
        json_max_abs_diff=float(np.abs(js - ref).max()),
        argmax_agree_onnx=float((onnx_out.argmax(1) == ref.argmax(1)).mean()),
        argmax_agree_json=float((js.argmax(1) == ref.argmax(1)).mean()),
        argmax_agree_sb3_predict=float((sb3 == ref.argmax(1)).mean()),
    )
    report["pass"] = (report["onnx_max_abs_diff"] < 1e-4 and report["json_max_abs_diff"] < 1e-4
                      and report["argmax_agree_onnx"] == 1.0 and report["argmax_agree_json"] == 1.0
                      and report["argmax_agree_sb3_predict"] == 1.0)
    with open(os.path.join(args.out, "export_report.json"), "w") as f:
        json.dump(report, f, indent=2)
    print(json.dumps(report, indent=2))
    raise SystemExit(0 if report["pass"] else 1)


if __name__ == "__main__":
    main()
