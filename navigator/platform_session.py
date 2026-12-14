"""One-step replanning for synthetic platform observations."""
from dataclasses import dataclass
from .platform import Point, Terrain, plan_platform_route

@dataclass
class PlatformSession:
    goal: Point | None = None

    def set_goal(self, goal: Point):
        self.goal = goal

    def cancel(self):
        self.goal = None

    def next_edge(self, terrain: Terrain, position: Point, *, manual_override=False):
        if manual_override:
            self.cancel()
        if self.goal is None:
            return None
        route = plan_platform_route(terrain, position, self.goal)
        if not route:
            self.cancel()
            return None
        return route[0]
