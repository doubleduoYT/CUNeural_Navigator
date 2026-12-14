"""A* over an abstract 4-neighbor occupancy grid (synthetic only)."""
from heapq import heappop, heappush
from itertools import count

def plan_route(start, goal, passable):
    """Return start-to-goal cells, or None if no route exists.
    
    passable is a finite collection of (x, y) coordinates.
    This models neither gravity nor C:U movement physics.
    """
    cells = set(passable)
    if start not in cells or goal not in cells:
        return None
    def heuristic(p):
        return abs(p[0] - goal[0]) + abs(p[1] - goal[1])
    order = count()
    frontier = [(heuristic(start), next(order), 0, start)]
    costs = {start: 0}
    parents = {}
    while frontier:
        _, _, g, p = heappop(frontier)
        if g != costs[p]:
            continue
        if p == goal:
            route = [p]
            while route[-1] != start:
                route.append(parents[route[-1]])
            return route[::-1]
        for dx, dy in ((1,0), (-1,0), (0,1), (0,-1)):
            q = (p[0] + dx, p[1] + dy)
            if q in cells and g + 1 < costs.get(q, float("inf")):
                costs[q] = g + 1
                parents[q] = p
                heappush(frontier, (g + 1 + heuristic(q), next(order), g + 1, q))
    return None
