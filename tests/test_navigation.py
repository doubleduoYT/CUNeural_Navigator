import unittest
from navigator import plan_route, NavigationSession

class NavigationTests(unittest.TestCase):
    def test_detour(self):
        cells = {(x,y) for x in range(3) for y in range(2)} - {(1,0)}
        route = plan_route((0,0), (2,0), cells)
        self.assertEqual(route, [(0,0),(0,1),(1,1),(2,1),(2,0)])

    def test_unreachable(self):
        self.assertIsNone(plan_route((0,0), (2,0), {(0,0),(2,0)}))

    def test_same_cell(self):
        self.assertEqual(plan_route((0,0), (0,0), {(0,0)}), [(0,0)])

    def test_override(self):
        s = NavigationSession((1,0))
        self.assertIsNone(s.next_cell((0,0), {(0,0),(1,0)}, manual_override=True))
        self.assertIsNone(s.goal)

    def test_arrival(self):
        s = NavigationSession((1,0))
        cells = {(0,0),(1,0)}
        self.assertEqual(s.next_cell((0,0), cells), (1,0))
        self.assertIsNone(s.next_cell((1,0), cells))
        self.assertIsNone(s.goal)

    def test_unreachable_stops(self):
        s = NavigationSession((2,0))
        self.assertIsNone(s.next_cell((0,0), {(0,0),(2,0)}))
        self.assertIsNone(s.goal)

if __name__ == "__main__":
    unittest.main()
