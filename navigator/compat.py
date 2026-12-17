"""Checkpoint compatibility checks.

A checkpoint is only loaded into the navigator's local policy when its observation
and action spaces match exactly (``nav-obs-v1``: Box float32 of OBS_DIM, Discrete of
N_ACTIONS). CUNeural's checkpoints are pixel policies (Box uint8 of stacked frames,
CNN or CNN+LSTM) with their own action sets (Discrete game actions or the
``cu-actions-v2`` MultiDiscrete), so they are refused with a reason rather than loaded
with silently mismatched tensors.

Usage::

    python -m navigator.compat path/to/model.zip [more.zip ...]
"""
from __future__ import annotations

import base64
import json
import re
import sys
import zipfile
from dataclasses import dataclass, field

from . import features


@dataclass
class Report:
    path: str
    compatible: bool
    obs: str = "?"
    action: str = "?"
    policy: str = "?"
    obs_spec: str | None = None
    reasons: list[str] = field(default_factory=list)

    def __str__(self) -> str:
        head = "COMPATIBLE" if self.compatible else "REFUSED"
        lines = [f"{head}: {self.path}", f"  observation: {self.obs}", f"  action: {self.action}",
                 f"  policy: {self.policy}", f"  obs_spec: {self.obs_spec}"]
        lines += [f"  - {r}" for r in self.reasons]
        return "\n".join(lines)


def _space_summary(d: dict | None) -> tuple[str, str, tuple | None, str | None, int | None, list | None]:
    """(type, text, shape, dtype, n, nvec) from SB3's JSON description of a space."""
    if not isinstance(d, dict):
        return "missing", "missing", None, None, None, None
    t = str(d.get(":type:", ""))
    name = t.rsplit(".", 1)[-1].strip("'>") if t else "unknown"
    shape = d.get("_shape", d.get("shape"))
    shape = tuple(shape) if isinstance(shape, (list, tuple)) else None
    dtype = d.get("dtype")
    n = d.get("n")
    nvec = d.get("nvec")
    if isinstance(nvec, str):
        try:
            nvec = json.loads(nvec)
        except ValueError:
            nvec = None
    text = name
    if shape is not None:
        text += f" shape={list(shape)}"
    if dtype:
        text += f" dtype={dtype}"
    if n is not None:
        text += f" n={n}"
    if nvec is not None:
        text += f" nvec={nvec}"
    return name, text, shape, dtype, (int(n) if n is not None else None), nvec


def _policy_name(pc) -> str:
    """Class name of the stored policy, read from the pickled reference's text
    without unpickling it (unpickling an untrusted checkpoint would run code)."""
    if isinstance(pc, dict) and pc.get(":serialized:"):
        try:
            raw = base64.b64decode(pc[":serialized:"])
            names = re.findall(rb"[A-Za-z_]*Policy[A-Za-z_]*", raw)
            if names:
                return names[-1].decode("ascii")
        except (ValueError, TypeError):
            pass
    return str(pc)


def check_sb3_zip(path: str, meta: dict | None = None) -> Report:
    r = Report(path, False)
    try:
        with zipfile.ZipFile(path) as z:
            data = json.loads(z.read("data").decode("utf-8"))
    except (OSError, KeyError, zipfile.BadZipFile, ValueError) as e:
        r.reasons.append(f"not a readable Stable-Baselines3 checkpoint ({type(e).__name__}: {e})")
        return r
    oname, r.obs, oshape, odtype, _, _ = _space_summary(data.get("observation_space"))
    aname, r.action, _, _, an, anvec = _space_summary(data.get("action_space"))
    r.policy = _policy_name(data.get("policy_class"))
    if meta:
        r.obs_spec = meta.get("obs_spec")
    if "Lstm" in r.policy or "Recurrent" in r.policy:
        r.reasons.append("recurrent (LSTM) policy: the navigator's local policy is a feed-forward MLP")
    if "Cnn" in r.policy:
        r.reasons.append("CNN policy: expects image observations")
    if oname != "Box":
        r.reasons.append(f"observation space is {oname}, expected Box")
    if oshape != (features.OBS_DIM,):
        r.reasons.append(f"observation shape {list(oshape) if oshape else None} != [{features.OBS_DIM}] ({features.OBS_SPEC})")
    if odtype and odtype != "float32":
        r.reasons.append(f"observation dtype {odtype} != float32 (pixel observations are uint8)")
    if aname != "Discrete" or an != features.N_ACTIONS:
        r.reasons.append(f"action space {r.action} != Discrete n={features.N_ACTIONS} (navigator key set)")
    if r.obs_spec is not None and r.obs_spec != features.OBS_SPEC:
        r.reasons.append(f"obs_spec {r.obs_spec!r} != {features.OBS_SPEC!r}")
    r.compatible = not r.reasons
    return r


def check(path: str, meta: dict | None = None) -> Report:
    if path.endswith(".zip"):
        return check_sb3_zip(path, meta)
    if path.endswith(".json"):
        try:
            with open(path, encoding="utf-8") as f:
                d = json.load(f)
        except (OSError, ValueError) as e:
            return Report(path, False, reasons=[f"unreadable: {e}"])
        r = Report(path, False, obs_spec=d.get("obs_spec"))
        layers = d.get("layers") or []
        if d.get("obs_spec") != features.OBS_SPEC:
            r.reasons.append(f"obs_spec {d.get('obs_spec')!r} != {features.OBS_SPEC!r}")
        if not layers or len(layers[0]["W"][0]) != features.OBS_DIM:
            r.reasons.append("first layer input width does not match the observation size")
        if layers and len(layers[-1]["W"]) != features.N_ACTIONS:
            r.reasons.append("last layer output width does not match the action count")
        r.obs, r.action, r.policy = f"[{features.OBS_DIM}]?", f"{len(layers[-1]['W']) if layers else '?'} logits", "mlp-json"
        r.compatible = not r.reasons
        return r
    return Report(path, False, reasons=["unknown checkpoint format (expected SB3 .zip or navigator policy .json)"])


def require_compatible(path: str, meta: dict | None = None) -> Report:
    r = check(path, meta)
    if not r.compatible:
        raise ValueError(str(r))
    return r


def main(argv=None) -> int:
    paths = (argv if argv is not None else sys.argv[1:])
    if not paths:
        print(__doc__)
        return 2
    bad = 0
    for p in paths:
        r = check(p)
        print(r)
        bad += not r.compatible
    return 1 if bad else 0


if __name__ == "__main__":
    raise SystemExit(main())
