import unittest
from navigator.platform import Terrain, Limits, Motion, plan_platform_route
from navigator.platform_session import PlatformSession

def world(solid, *, climbable=(), hazards=None, limits=Limits()):
    solid = set(solid)
    air = {(x,y) for x in range(-1,8) for y in range(-4,6)} - solid
    return Terrain(air=air, solid=solid, climbable=climbable, hazards=hazards, limits=limits)

class PlatformTests(unittest.TestCase):
    def test_walk(self):
        t = world({(x,-1) for x in range(4)})
        r = plan_platform_route(t,(0,0),(3,0))
        self.assertEqual([e.motion for e in r],[Motion.WALK]*3)

    def test_jump_gap(self):
        t = world({(0,-1),(2,-1)})
        r = plan_platform_route(t,(0,0),(2,0))
        self.assertEqual([e.motion for e in r],[Motion.JUMP])
        self.assertIn((1,1),r[0].trace)

    def test_range_limit(self):
        t = world({(0,-1),(5,-1)})
        self.assertIsNone(plan_platform_route(t,(0,0),(5,0)))

    def test_blocked_jump(self):
        t = world({(0,-1),(2,-1),(1,1),(1,2)})
        self.assertIsNone(plan_platform_route(t,(0,0),(2,0)))

    def test_climb(self):
        t = world({(0,-1)}, climbable={(0,0),(0,1),(0,2)})
        r = plan_platform_route(t,(0,0),(0,2))
        self.assertEqual([e.motion for e in r],[Motion.CLIMB]*2)

    def test_directed_drop(self):
        t = world({(0,-1),(1,-3)}, limits=Limits(jump_range=0,max_drop=2))
        r = plan_platform_route(t,(0,0),(1,-2))
        self.assertEqual([e.motion for e in r],[Motion.DROP])
        self.assertIsNone(plan_platform_route(t,(1,-2),(0,0)))

    def test_unsafe_drop(self):
        t = world({(0,-1),(1,-4)})
        self.assertIsNone(plan_platform_route(t,(0,0),(1,-3)))

    def test_hazard_detour(self):
        t = world({(x,-1) for x in range(3)}, hazards={(1,0):100})
        r = plan_platform_route(t,(0,0),(2,0))
        self.assertEqual([e.motion for e in r],[Motion.JUMP])
        self.assertTrue(all((1,0) not in e.trace for e in r))

    def test_unknown_is_blocked(self):
        t = Terrain(air={(0,0),(2,0)},solid={(0,-1),(2,-1)})
        self.assertIsNone(plan_platform_route(t,(0,0),(2,0)))

    def test_cancel_and_arrive(self):
        t = world({(0,-1),(1,-1)})
        s = PlatformSession((1,0))
        self.assertEqual(s.next_edge(t,(0,0)).end,(1,0))
        self.assertIsNone(s.next_edge(t,(0,0),manual_override=True))
        self.assertIsNone(s.goal)
        s.set_goal((1,0))
        self.assertIsNone(s.next_edge(t,(1,0)))
        self.assertIsNone(s.goal)

    def test_invalid_limits(self):
        with self.assertRaises(ValueError):
            Limits(max_drop=-1)
        with self.assertRaises(ValueError):
            Limits(hazard_limit=float("nan"))

if __name__ == "__main__":
    unittest.main()
