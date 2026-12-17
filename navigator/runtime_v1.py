"""Offline reference for CUNeural.Runtime v1. Never sends game inputs."""
from dataclasses import dataclass
from enum import IntEnum
from math import isfinite


class Priority(IntEnum):
    SURVIVAL = 1
    INTERACTION = 2
    PHYSICAL = 3
    NAVIGATION = 4
    EFFICIENCY = 5


@dataclass(frozen=True)
class Request:
    owner: str
    channel: str
    priority: Priority
    value: float


class Replay:
    def __init__(self, lockout=0.5):
        self.lockout = lockout
        self.locked_until = {}
        self.stopped = False

    def resolve(self, now, requests, manual=(), *, valid=True, alive=True,
                focused=True, online=False, paused=False, menu=False):
        touched = set(manual)
        for channel in touched:
            self.locked_until[channel] = now + self.lockout
        if self.stopped or online or paused or menu or not (valid and alive and focused):
            return {}
        winners = {}
        for request in requests:
            key = request.channel
            if key in touched or now < self.locked_until.get(key, 0):
                continue
            if not isfinite(request.value) or not request.owner:
                continue
            if key not in winners or request.priority < winners[key].priority:
                winners[key] = request
        return winners


def step_velocity(vx, vy, gravity, drag, mass, force, cap, steer, dt):
    """One horizontal steering and gravity step, matching PredictSteered."""
    if not dt > 0:
        raise ValueError("positive timestep required")
    sign = (steer > 0) - (steer < 0)
    if mass > 0 and isfinite(force) and (not isfinite(cap) or sign * vx < cap):
        vx += sign * dt * force / mass
    decay = 1 + max(0, drag) * dt
    return vx / decay, (vy + gravity * dt) / decay
