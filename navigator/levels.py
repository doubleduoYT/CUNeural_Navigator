"""Procedural synthetic terrain for training and evaluation (NOT game maps).

Levels are built from the features the navigator must handle in C:U caves
and bases: flat runs, one-block steps, gaps, raised platforms, walls,
low ceilings that need crouching, ropes/ladders up to high ledges, hazard
pits and drops of different heights. A held-out seed range is used for
evaluation so reported numbers are on unseen terrain.
"""
from __future__ import annotations

import random

from .physics import Grid

TRAIN_SEEDS = range(0, 100000)
EVAL_SEEDS = range(1_000_000, 1_100000)


def generate(seed: int, width: int = 64, height: int = 28) -> Grid:
    rng = random.Random(seed)
    g = Grid(width, height)
    # Frame
    for x in range(width):
        g.set(x, 0, solid=True)
    for y in range(height):
        g.set(0, y, solid=True)
        g.set(width - 1, y, solid=True)
    ground = rng.randint(3, 6)
    x = 1
    heights = {}
    while x < width - 1:
        feature = rng.choices(
            ["flat", "step", "gap", "wall", "platform", "tunnel", "rope", "hazard", "drop", "rise"],
            weights=[4, 3, 2, 2, 2, 1.5, 1.5, 1, 1.5, 1.5])[0]
        seg = rng.randint(3, 7)
        if feature == "step":
            ground = max(2, min(height - 12, ground + rng.choice((-1, 1))))
        elif feature == "rise":
            ground = max(2, min(height - 12, ground + rng.randint(2, 4)))
        elif feature == "drop":
            ground = max(2, ground - rng.randint(2, 7))
        for i in range(seg):
            cx = x + i
            if cx >= width - 1:
                break
            top = ground
            if feature == "gap" and 1 <= i <= min(seg - 2, rng.randint(2, 4)):
                top = 1
            if feature == "hazard" and 1 <= i <= seg - 2:
                top = max(1, ground - 1)
                g.set(cx, top, hazard=8.0)
            for y in range(1, top):
                g.set(cx, y, solid=True)
            heights[cx] = top
            if feature == "wall" and i == seg // 2:
                for y in range(top, min(height - 8, top + rng.randint(2, 4))):
                    g.set(cx, y, solid=True)
            if feature == "tunnel":
                ceil = top + 3
                for y in range(ceil, min(height - 1, ceil + 2)):
                    g.set(cx, y, solid=True)
        if feature == "platform":
            px = x + rng.randint(0, 2)
            py = ground + rng.randint(3, 5)
            for cx in range(px, min(width - 1, px + rng.randint(3, 5))):
                if py < height - 7:
                    g.set(cx, py - 1, solid=True)
        if feature == "rope" and x + 3 < width - 2:
            rx = x + 1
            ledge = min(height - 8, ground + rng.randint(7, 11))
            for y in range(ground, ledge + 2):
                g.set(rx, y, climbable=True)
            for cx in range(rx + 1, min(width - 1, rx + 5)):
                g.set(cx, ledge - 1, solid=True)
        x += seg
    # Ceiling
    for x in range(width):
        g.set(x, height - 1, solid=True)
    return g
