"""Synthetic C:U-style body physics on a block grid (SYNTHETIC, not the game).

The update rules follow the documented player-movement behaviour that the
navigator must reproduce with ordinary key input: a horizontal force capped at
a maximum speed, ground/air slowdown when no direction is held, an impulse
jump with a short grace period after leaving the ground, stronger gravity
while rising after the jump key is released (variable jump height), automatic
one-block step-up, crouching that halves the body height, and climbing on
rope/ladder paths. Constants come from ``BodyParams`` and should be read from
the running game (``docs/calibration.md``); the defaults are the values read
from C:U 1.0.1 Basic Training with a healthy character.

Coordinates are block units with +y up. A block (i, j) covers
[i, i+1) x [j, j+1). ``x`` is the body centre, ``y`` the feet (bottom edge).
One tick is one physics step (``dt``); input is sampled every tick.

The same algorithm is implemented in C# (plugin/NavCore/Physics.cs) and the
two are checked against shared fixtures.
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field, replace

EPS = 1e-6


@dataclass(frozen=True)
class BodyParams:
    gravity: float = 55.0          # |Physics2D.gravity.y|
    jump_speed: float = 26.0       # Body.jumpSpeed (base; impact damage threshold)
    leg_mult: float = 0.955        # Body.legSpeedMult (injury lowers it)
    max_speed: float = 25.0        # Body.maxSpeed (base)
    run_speed: float = 23.9        # Body.actualMaxSpeed (live, already includes injuries/forceWalk)
    move_force: float = 4000.0     # Body.moveForce
    mass: float = 49.28            # Rigidbody2D.mass
    slowdown: float = 0.2          # Body.slowdownAmount
    width: float = 1.6             # collider size x
    height: float = 5.0            # collider size y (standing)
    dt: float = 0.02               # Time.fixedDeltaTime
    can_jump: bool = True          # false while the game forces walking (forceWalk) or blocks movement
    coyote: float = 0.11           # jump grace after leaving ground
    jump_cooldown: float = 0.25
    climb_speed: float = 12.0

    @property
    def jump_velocity(self) -> float:
        """Body.actualJumpSpeed (without item multipliers)."""
        return self.leg_mult * self.jump_speed

    @property
    def accel(self) -> float:
        return self.move_force * self.leg_mult / self.mass

    @property
    def crouch_height(self) -> float:
        return self.height * 0.5

    @property
    def safe_impact(self) -> float:
        """Landing speed above which limbs take impact damage (Limb.ImpactDamage)."""
        return self.jump_speed

    @property
    def ragdoll_impact(self) -> float:
        """Landing speed that knocks the body down (Body.OnCollisionEnter2D)."""
        return max(2.0 * self.jump_velocity, 1.5 * self.jump_speed)

    def jump_apex(self) -> float:
        v = self.jump_velocity
        return v * v / (2.0 * self.gravity) if self.can_jump else 0.0

    def safe_drop(self) -> float:
        v = self.safe_impact
        return v * v / (2.0 * self.gravity)

    def to_dict(self) -> dict:
        return {k: getattr(self, k) for k in self.__dataclass_fields__}

    @classmethod
    def from_dict(cls, d: dict) -> "BodyParams":
        known = {k: v for k, v in d.items() if k in cls.__dataclass_fields__}
        return cls(**known)


@dataclass(frozen=True)
class Keys:
    left: bool = False
    right: bool = False
    up: bool = False
    down: bool = False
    jump: bool = False

    @property
    def mx(self) -> int:
        return (1 if self.right else 0) - (1 if self.left else 0)

    @property
    def my(self) -> int:
        return (1 if self.up else 0) - (1 if self.down else 0)

    def any(self) -> bool:
        return self.left or self.right or self.up or self.down or self.jump


NO_KEYS = Keys()

# Discrete action set shared by the controller, the RL policy and the plugin.
ACTIONS: tuple[Keys, ...] = (
    Keys(),                              # 0 idle
    Keys(left=True),                     # 1
    Keys(right=True),                    # 2
    Keys(jump=True),                     # 3
    Keys(left=True, jump=True),          # 4
    Keys(right=True, jump=True),         # 5
    Keys(up=True),                       # 6 climb up
    Keys(down=True),                     # 7 crouch / climb down
    Keys(left=True, down=True),          # 8 crouch-walk
    Keys(right=True, down=True),         # 9
)
ACTION_NAMES = ("idle", "left", "right", "jump", "left_jump", "right_jump",
                "up", "down", "crouch_left", "crouch_right")


def action_index(keys: Keys) -> int:
    for i, a in enumerate(ACTIONS):
        if a == keys:
            return i
    raise ValueError(f"keys {keys} are not in the action set")


class Grid:
    """Block occupancy. Out-of-range cells are solid (unknown is never free)."""

    def __init__(self, width: int, height: int, solid=None, climbable=None,
                 hazard=None, origin=(0, 0)):
        self.width, self.height = int(width), int(height)
        self.ox, self.oy = origin
        n = self.width * self.height
        self.solid = bytearray(n) if solid is None else bytearray(solid)
        self.climb = bytearray(n) if climbable is None else bytearray(climbable)
        self.hazard = [0.0] * n if hazard is None else list(hazard)
        if len(self.solid) != n or len(self.climb) != n or len(self.hazard) != n:
            raise ValueError("grid layer size mismatch")

    def _i(self, x: int, y: int) -> int:
        x -= self.ox
        y -= self.oy
        if 0 <= x < self.width and 0 <= y < self.height:
            return y * self.width + x
        return -1

    def in_bounds(self, x: int, y: int) -> bool:
        return self._i(x, y) >= 0

    def is_solid(self, x: int, y: int) -> bool:
        i = self._i(x, y)
        return i < 0 or self.solid[i] != 0

    def is_climbable(self, x: int, y: int) -> bool:
        i = self._i(x, y)
        return i >= 0 and self.climb[i] != 0

    def hazard_at(self, x: int, y: int) -> float:
        i = self._i(x, y)
        return 0.0 if i < 0 else self.hazard[i]

    def set(self, x, y, solid=None, climbable=None, hazard=None):
        i = self._i(x, y)
        if i < 0:
            raise IndexError((x, y))
        if solid is not None:
            self.solid[i] = 1 if solid else 0
        if climbable is not None:
            self.climb[i] = 1 if climbable else 0
        if hazard is not None:
            self.hazard[i] = float(hazard)

    def box_hits(self, x0: float, y0: float, x1: float, y1: float) -> bool:
        """True if the open box (x0,y0)-(x1,y1) overlaps a solid cell."""
        for cy in range(math.floor(y0 + EPS), math.floor(y1 - EPS) + 1):
            for cx in range(math.floor(x0 + EPS), math.floor(x1 - EPS) + 1):
                if self.is_solid(cx, cy):
                    return True
        return False

    def box_hazard(self, x0, y0, x1, y1) -> float:
        h = 0.0
        for cy in range(math.floor(y0 + EPS), math.floor(y1 - EPS) + 1):
            for cx in range(math.floor(x0 + EPS), math.floor(x1 - EPS) + 1):
                h = max(h, self.hazard_at(cx, cy))
        return h

    def climb_column(self, x: float, y0: float, y1: float):
        """Return the x centre of a climbable column within 1 block of x
        overlapping [y0, y1], or None."""
        best = None
        for cx in (math.floor(x), math.floor(x) - 1, math.floor(x) + 1):
            for cy in range(math.floor(y0 + EPS), math.floor(y1 - EPS) + 1):
                if self.is_climbable(cx, cy):
                    d = abs(cx + 0.5 - x)
                    if d < 1.0 and (best is None or d < abs(best - x)):
                        best = cx + 0.5
        return best

    def to_dict(self) -> dict:
        return {"width": self.width, "height": self.height, "origin": [self.ox, self.oy],
                "solid": "".join("1" if v else "0" for v in self.solid),
                "climb": "".join("1" if v else "0" for v in self.climb),
                "hazard": [round(v, 4) for v in self.hazard]}

    @classmethod
    def from_dict(cls, d: dict) -> "Grid":
        return cls(d["width"], d["height"], [c == "1" for c in d["solid"]],
                   [c == "1" for c in d["climb"]], d["hazard"], tuple(d["origin"]))

    @classmethod
    def from_ascii(cls, rows: list[str], origin=(0, 0)) -> "Grid":
        """'#' solid, 'H' climbable, '^' hazard, anything else air. Top row first."""
        h, w = len(rows), max(len(r) for r in rows)
        g = cls(w, h, origin=origin)
        for r, line in enumerate(rows):
            y = h - 1 - r
            for x, ch in enumerate(line.ljust(w)):
                if ch == "#":
                    g.set(x + origin[0], y + origin[1], solid=True)
                elif ch == "H":
                    g.set(x + origin[0], y + origin[1], climbable=True)
                elif ch == "^":
                    g.set(x + origin[0], y + origin[1], hazard=10.0)
        return g


@dataclass
class BodyState:
    x: float
    y: float
    vx: float = 0.0
    vy: float = 0.0
    grounded: bool = False
    since_grounded: float = 0.0
    cooldown: float = 0.0
    ended_jump: bool = False
    wants_jump: bool = False
    prev_jump: bool = False
    crouch: float = 0.0
    climbing: bool = False
    climb_x: float = 0.0
    climb_v: float = 0.0
    time: float = 0.0
    # events of the last tick
    landed_speed: float = 0.0
    jumped: bool = False
    bumped: bool = False
    hazard: float = 0.0
    events: list = field(default_factory=list)

    def copy(self) -> "BodyState":
        return replace(self, events=[])


def body_height(p: BodyParams, s: BodyState) -> float:
    return p.height + (p.crouch_height - p.height) * s.crouch


def _support(grid: Grid, p: BodyParams, x: float, y: float) -> bool:
    hw = p.width * 0.5
    return grid.box_hits(x - hw, y - 0.05, x + hw, y)


def settle(grid: Grid, p: BodyParams, s: BodyState) -> BodyState:
    s.grounded = _support(grid, p, s.x, s.y)
    return s


def step(grid: Grid, p: BodyParams, s: BodyState, keys: Keys) -> BodyState:
    """Advance one physics tick. Returns the same (mutated) state."""
    dt = p.dt
    s.jumped = s.bumped = False
    s.landed_speed = 0.0
    hw = p.width * 0.5
    mx, my = keys.mx, keys.my

    # --- Update(): input -> intent (PlayerCamera.HandleInput) -----------------
    if keys.jump and not s.prev_jump:
        s.wants_jump = True
    if not keys.jump and s.prev_jump:
        s.wants_jump = False
        s.ended_jump = True
    s.prev_jump = keys.jump
    crouching = keys.down
    h_now = body_height(p, s)
    # Ceiling over the upper half of the standing body forces a crouch.
    if not s.climbing and grid.box_hits(s.x - 0.5, s.y + p.height * 0.5, s.x + 0.5, s.y + p.height):
        crouching = True
    if s.wants_jump:
        _try_jump(grid, p, s, mx)
        if s.jumped:
            s.ended_jump = False
    if my > 0 and not s.climbing and s.cooldown <= 0:
        cx = grid.climb_column(s.x, s.y, s.y + h_now)
        if cx is not None:
            s.climbing, s.climb_x, s.climb_v = True, cx, s.vy
            s.cooldown = 0.5
    target = 1.0 if (crouching and not s.climbing) else 0.0
    new_crouch = s.crouch + (target - s.crouch) * min(1.0, dt * 6.0)
    # Standing up needs headroom.
    if new_crouch < s.crouch:
        nh = p.height + (p.crouch_height - p.height) * new_crouch
        if grid.box_hits(s.x - hw, s.y + h_now, s.x + hw, s.y + nh):
            new_crouch = s.crouch
    s.crouch = new_crouch
    h = body_height(p, s)
    vmax = min(p.run_speed, p.max_speed + (p.max_speed * 0.5 - p.max_speed) * s.crouch)

    # --- FixedUpdate() -------------------------------------------------------
    if s.climbing:
        cv_target = my * p.climb_speed * p.leg_mult
        s.climb_v += (cv_target - s.climb_v) * min(1.0, dt * 7.0)
        s.vx, s.vy = 0.0, s.climb_v
        nx, ny = s.climb_x, s.y + s.climb_v * dt
        if grid.climb_column(nx, ny, ny + h) is None:
            # Left the rope (top or bottom): clamp at the end and keep hanging
            # at the top; release at the bottom.
            if s.climb_v > 0:
                ny = s.y
                s.climb_v = 0.0
            else:
                s.climbing = False
        if not grid.box_hits(nx - hw, ny, nx + hw, ny + h):
            s.x, s.y = nx, ny
        else:
            s.climb_v = 0.0
        if s.climbing and _support(grid, p, s.x, s.y) and my < 0:
            s.climbing = False
        s.grounded = False if s.climbing else _support(grid, p, s.x, s.y)
    else:
        if s.grounded and s.vy < 1.0:
            s.ended_jump = False
        gs = 2.5 if (s.vy > 0 and s.ended_jump and my != 1 and s.vy <= p.jump_speed) else 1.0
        if s.vx < vmax and mx > 0:
            s.vx += p.accel * dt
        if s.vx > -vmax and mx < 0:
            s.vx -= p.accel * dt
        if s.grounded:
            s.vx = max(-vmax, min(vmax, s.vx))
        if mx == 0 or (mx > 0 > s.vx) or (mx < 0 < s.vx):
            s.vx *= 1.0 - p.slowdown * p.leg_mult * (1.0 if s.grounded else 0.5)
        _step_up(grid, p, s, mx, h)
        s.vy -= p.gravity * gs * dt
        _move(grid, p, s, h)
    s.cooldown -= dt
    s.since_grounded = 0.0 if s.grounded else s.since_grounded + dt
    s.hazard = grid.box_hazard(s.x - hw, s.y, s.x + hw, s.y + h)
    s.time += dt
    return s


def _try_jump(grid, p, s, mx):
    if not p.can_jump or s.cooldown > 0:
        return
    if s.grounded or s.climbing or s.since_grounded <= p.coyote:
        s.cooldown = p.jump_cooldown
        if s.climbing:
            s.climbing = False
            s.vx = mx * p.run_speed * 0.5
        s.vy = p.jump_velocity
        s.grounded = False
        s.jumped = True
        s.wants_jump = False


def _step_up(grid, p, s, mx, h):
    if mx == 0 or not s.grounded:
        return
    hw = p.width * 0.5
    probe = s.x + mx * (hw + 0.1)
    if not grid.box_hits(min(s.x, probe), s.y, max(s.x, probe), s.y + 1.0):
        return
    top = math.floor(s.y + EPS) + 1.0
    if top - s.y > 1.0 + EPS:
        return
    # Clear above the step for the whole body, one block ahead.
    nx = s.x + mx * 0.25
    if not grid.box_hits(nx - hw, top, nx + hw, top + h):
        s.y = top
        s.x = nx


def _move(grid, p, s, h):
    hw = p.width * 0.5
    # Horizontal
    dx = s.vx * p.dt
    if dx != 0.0:
        nx = s.x + dx
        if grid.box_hits(nx - hw, s.y, nx + hw, s.y + h):
            if dx > 0:
                nx = math.floor(nx + hw - EPS) - hw
            else:
                nx = math.floor(nx - hw + EPS) + 1 + hw
            if grid.box_hits(nx - hw, s.y, nx + hw, s.y + h):
                nx = s.x
            s.vx = 0.0
            s.bumped = True
        s.x = nx
    # Vertical
    dy = s.vy * p.dt
    was_grounded = s.grounded
    if dy != 0.0:
        ny = s.y + dy
        if grid.box_hits(s.x - hw, ny, s.x + hw, ny + h):
            if dy < 0:
                ny = math.floor(ny + EPS) + 1.0
                if not was_grounded:
                    s.landed_speed = -s.vy
            else:
                ny = math.ceil(ny + h - EPS) - 1.0 - h
                s.bumped = True
            if grid.box_hits(s.x - hw, ny, s.x + hw, ny + h):
                ny = s.y
            s.vy = 0.0
        s.y = ny
    s.grounded = _support(grid, p, s.x, s.y)
    if s.grounded and s.vy < 0:
        s.vy = 0.0
