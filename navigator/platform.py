"""Conservative synthetic platform navigation. Coordinates use +y upward.

A point represents the feet cell of a one-cell agent. This is NOT C:U physics.
Unknown cells are impassable. Jump traces are deliberately simple discrete
templates; a calibrated game adapter must validate them before execution.
"""
from dataclasses import dataclass
from enum import Enum
from heapq import heappop, heappush
from itertools import count
from math import isfinite

Point = tuple[int, int]

class Motion(str, Enum):
    WALK = "walk"
    JUMP = "jump"
    CLIMB = "climb"
    DROP = "drop"

@dataclass(frozen=True)
class Edge:
    start: Point
    end: Point
    motion: Motion
    cost: float
    trace: tuple[Point, ...]

@dataclass(frozen=True)
class Limits:
    jump_range: int = 3
    jump_height: int = 2
    max_drop: int = 2
    hazard_limit: float = 5.0

    def __post_init__(self):
        if any(type(v) is not int or v < 0 for v in
               (self.jump_range, self.jump_height, self.max_drop)):
            raise ValueError("motion limits must be nonnegative integers")
        if not isfinite(self.hazard_limit) or self.hazard_limit < 0:
            raise ValueError("hazard limit must be finite and nonnegative")

class Terrain:
    def __init__(self, *, air, solid, climbable=(), hazards=None, limits=Limits()):
        self.air = frozenset(air)
        self.solid = frozenset(solid)
        self.climbable = frozenset(climbable)
        self.hazards = dict(hazards or {})
        self.limits = limits
        if self.air & self.solid or not self.climbable <= self.air:
            raise ValueError("inconsistent terrain")
        if any(p not in self.air or not isfinite(v) or v < 0
               for p,v in self.hazards.items()):
            raise ValueError("invalid hazard")

    def safe(self, p):
        return p in self.air and self.hazards.get(p, 0) <= self.limits.hazard_limit

    def supported(self, p):
        return (p[0], p[1]-1) in self.solid

    def stable(self, p):
        return self.safe(p) and (self.supported(p) or p in self.climbable)

    def _edge(self, p, trace, motion, base):
        if not trace or not all(map(self.safe, trace)):
            return None
        q = trace[-1]
        if not self.stable(q) or p == q:
            return None
        return Edge(p, q, motion, base + sum(self.hazards.get(c,0) for c in trace), tuple(trace))

    def edges(self, p):
        if not self.stable(p):
            return
        x,y = p
        L = self.limits
        for dx in (-1,1):
            q = (x+dx,y)
            e = self._edge(p,[q],Motion.WALK,1) if self.supported(p) and self.supported(q) else None
            if e: yield e
            # Step horizontally off a ledge, then descend to first support.
            if self.supported(p) and self.safe(q) and not self.supported(q):
                trace = [q]
                for d in range(1,L.max_drop+1):
                    c = (q[0],y-d)
                    if not self.safe(c): break
                    trace.append(c)
                    if self.stable(c):
                        e = self._edge(p,trace,Motion.DROP,1+d)
                        if e: yield e
                        break
            if not self.supported(p): continue
            # Conservative up/across/down templates. Require clearance and a landing.
            for dx_abs in range(1,L.jump_range+1):
                for h in range(1,L.jump_height+1):
                    apex = y+h
                    tx = x+dx*dx_abs
                    trace = [(x,i) for i in range(y+1,apex+1)]
                    trace += [(x+dx*i,apex) for i in range(1,dx_abs+1)]
                    if not all(map(self.safe,trace)): continue
                    # First stable landing on descent, with capped drop from apex.
                    for ty in range(apex,max(y-L.max_drop,apex-L.max_drop)-1,-1):
                        c = (tx,ty)
                        if not self.safe(c): break
                        if c != trace[-1]: trace.append(c)
                        if self.stable(c):
                            e = self._edge(p,trace,Motion.JUMP,2+len(trace))
                            if e: yield e
                            break
        for dy in (-1,1):
            q = (x,y+dy)
            if p in self.climbable or q in self.climbable:
                e = self._edge(p,[q],Motion.CLIMB,1.5)
                if e: yield e

def plan_platform_route(terrain: Terrain, start: Point, goal: Point):
    """Return ordered edges, [] for arrival, or None when no safe path exists.

    Dijkstra (A* with zero heuristic) remains optimal for variable-cost motion.
    """
    if not terrain.stable(start) or not terrain.stable(goal):
        return None
    order = count()
    queue = [(0.0,next(order),start)]
    costs = {start:0.0}
    parents = {}
    while queue:
        g,_,p = heappop(queue)
        if g != costs[p]: continue
        if p == goal:
            route = []
            while p != start:
                e = parents[p]
                route.append(e)
                p = e.start
            return route[::-1]
        for e in terrain.edges(p):
            ng = g+e.cost
            if ng < costs.get(e.end,float("inf")):
                costs[e.end] = ng
                parents[e.end] = e
                heappush(queue,(ng,next(order),e.end))
    return None
