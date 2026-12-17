"""Render a TELEMETRY REPLAY of real-game navigation trials.

The real-game trials run the game headless (no rendering under the test
harness), so there is no screen recording. This draws, for each trial, the
terrain the navigator sampled from the game (solid / climbable / hazard cells),
the body box from the recorded per-step positions, the destination and the
pressed keys. Every frame is stamped "TELEMETRY REPLAY" so it cannot be mistaken
for gameplay footage. No game art is used.

    python scripts/replay_video.py TRIAL_DIR --out docs/playtest/replay.mp4 [--trials 0,1,2]
"""
from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import tempfile

from PIL import Image, ImageDraw

NAMES = ["idle", "left", "right", "jump", "left+jump", "right+jump", "up", "down", "crouch-left", "crouch-right"]
CELL = 12
W, H = 960, 540


def load_grid(path):
    with open(path) as f:
        head = f.readline()
        rows = [l.rstrip("\n") for l in f if l.strip()]
    ox = int(re.search(r"ox=(-?\d+)", head).group(1))
    oy = int(re.search(r"oy=(-?\d+)", head).group(1))
    return ox, oy, rows


def load_trace(path):
    out = []
    with open(path) as f:
        next(f)
        for line in f:
            t, x, y, vx, vy, g, c, a = line.strip().split(",")
            out.append((float(t), float(x), float(y), float(vx), float(vy), g == "1", c == "1", int(a)))
    return out


def frames_for(trial, grid, trace, body_w, body_h, step=2):
    ox, oy, rows = grid
    h = len(rows)
    gx, gy = trial["goal"]
    status = trial["status"]
    for i in range(0, len(trace), step):
        t, x, y, vx, vy, gnd, clb, a = trace[i]
        img = Image.new("RGB", (W, H), (18, 20, 26))
        d = ImageDraw.Draw(img)
        cx, cy = x, y + body_h / 2  # camera follows the body

        def sx(wx):
            return int(W / 2 + (wx - cx) * CELL)

        def sy(wy):
            return int(H / 2 - (wy - cy) * CELL)

        for r, line in enumerate(rows):
            by = oy + (h - 1 - r)
            for c, ch in enumerate(line):
                if ch == ".":
                    continue
                bx = ox + c
                col = {"#": (92, 96, 108), "H": (150, 110, 60), "^": (200, 60, 60)}.get(ch)
                if col:
                    d.rectangle([sx(bx), sy(by + 1), sx(bx + 1) - 1, sy(by) - 1], fill=col)
        # past path
        pts = [(sx(p[1]), sy(p[2] + 0.1)) for p in trace[: i + 1: 2]]
        if len(pts) > 1:
            d.line(pts, fill=(90, 200, 255), width=2)
        # destination
        d.ellipse([sx(gx) - 7, sy(gy + 1) - 7, sx(gx) + 7, sy(gy + 1) + 7], outline=(255, 210, 60), width=3)
        # body
        d.rectangle([sx(x - body_w / 2), sy(y + body_h), sx(x + body_w / 2), sy(y)], outline=(120, 255, 140), width=2)
        d.rectangle([0, 0, W, 54], fill=(0, 0, 0))
        d.text((10, 6), "TELEMETRY REPLAY of a real-game trial (game ran headless; not a screen recording)", fill=(255, 210, 60))
        d.text((10, 24), f"trial {trial['trial']}  route: {trial.get('route_kinds', '')}  t={t - trace[0][0]:5.2f}s  "
                         f"keys: {NAMES[a]:12s} vx={vx:6.1f} vy={vy:6.1f} {'grounded' if gnd else 'air'}", fill=(230, 230, 230))
        d.text((10, 38), f"result: {status}  error x={trial['err_x']:+.2f} y={trial['err_y']:+.2f} blocks", fill=(180, 180, 180))
        yield img


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("trial_dir")
    ap.add_argument("--out", default="replay.mp4")
    ap.add_argument("--trials", default="")
    ap.add_argument("--fps", type=int, default=25)
    args = ap.parse_args()
    res = [json.loads(l) for l in open(os.path.join(args.trial_dir, "results.jsonl")) if l.strip()]
    sess = next(r for r in res if r["kind"] == "session")
    navs = [r for r in res if r["kind"] == "nav" and "trace" in r]
    if args.trials:
        keep = {int(t) for t in args.trials.split(",")}
        navs = [r for r in navs if r["trial"] in keep]
    bw, bh = sess["body"]["width"], sess["body"]["height"]
    tmp = tempfile.mkdtemp()
    n = 0
    for tr in navs:
        grid = load_grid(os.path.join(args.trial_dir, f"grid_nav_{tr['trial']}.txt"))
        trace = load_trace(os.path.join(args.trial_dir, tr["trace"]))
        if not trace:
            continue
        frames = list(frames_for(tr, grid, trace, bw, bh))
        frames += [frames[-1]] * args.fps  # hold the result for a second
        for f in frames:
            f.save(os.path.join(tmp, f"f{n:06d}.png"))
            n += 1
    subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-framerate", str(args.fps), "-i", os.path.join(tmp, "f%06d.png"),
                    "-pix_fmt", "yuv420p", "-vf", "scale=960:540", args.out], check=True)
    print(f"wrote {args.out}: {n} frames from {len(navs)} trials")


if __name__ == "__main__":
    main()
