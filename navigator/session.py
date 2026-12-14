"""Target lifecycle with explicit cancellation; no real input injection."""
from dataclasses import dataclass
from .planner import plan_route

@dataclass
class NavigationSession:
    goal: tuple[int, int] | None = None

    def set_goal(self, goal: tuple[int, int]) -> None:
        self.goal = goal

    def cancel(self) -> None:
        self.goal = None

    def next_cell(self, position, passable, *, manual_override=False):
        """Return next candidate cell, or None (stop)."""
        if manual_override:
            self.cancel()
        if self.goal is None:
            return None
        if position == self.goal:
            self.cancel()
            return None
        route = plan_route(position, self.goal, passable)
        if route is None:
            self.cancel()
            return None
        return route[1]
