"""Inspect SB3 run outputs without loading model pickles or starting training."""
import json
from pathlib import Path
import zipfile


def steps(path):
    with zipfile.ZipFile(path) as archive:
        count = json.loads(archive.read("data"))["num_timesteps"]
    if type(count) is not int or count < 0:
        raise ValueError(f"Invalid timestep count in {path}")
    return count


def resume_path(directory, resume):
    root = Path(directory)
    candidates = list((root / "checkpoints").glob("ppo_*_steps.zip"))
    final = root / "final.zip"
    if final.exists():
        candidates.append(final)
    if not resume:
        if candidates or (root / "train_meta.json").exists() or (root / "bc_init.zip").exists():
            raise FileExistsError("Existing training output. Use --resume or a new --out directory.")
        return None
    if not candidates:
        raise FileNotFoundError("No PPO checkpoint found for --resume. Refusing to start a new run.")
    # Downloaded artifacts may have identical or reordered mtimes. Prefer the
    # final model on ties because it includes the last optimization update.
    return max(candidates, key=lambda p: (steps(p), p == final))
