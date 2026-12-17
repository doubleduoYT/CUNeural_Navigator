"""Synthetic-simulator tests for the block-world navigator (no game required)."""
import json
import os
import shutil
import subprocess
import tempfile
import unittest
import zipfile

from navigator import compat, features
from navigator.blocknav import CROUCH, DROP, JUMP, STAND, NavSettings, Planner
from navigator.follow import ARRIVED, CANCELLED, MOVING, UNREACHABLE, NavAgent, Obs
from navigator.physics import ACTIONS, NO_KEYS, BodyParams, BodyState, Grid, Keys, settle, step

HERE = os.path.dirname(__file__)
ROOT = os.path.dirname(HERE)


def box(width=32, height=12, floor=1):
    rows = ["#" + "." * (width - 2) + "#"] * (height - floor) + ["#" * width] * floor
    return rows


def run(agent, grid, body, s, ticks=1500, manual_at=None):
    for t in range(ticks):
        k = agent.tick(Obs.of(s), manual_input=(manual_at is not None and t >= manual_at))
        step(grid, body, s, k)
        if agent.status not in ("planning", "moving") and abs(s.vx) < 0.05 and (s.grounded or s.climbing):
            break
    return s


class PhysicsTests(unittest.TestCase):
    def test_run_speed_and_jump_height(self):
        g = Grid.from_ascii(box(60, 14))
        b = BodyParams()
        s = settle(g, b, BodyState(x=5.0, y=1.0))
        for _ in range(60):
            step(g, b, s, ACTIONS[2])
        self.assertAlmostEqual(s.vx, b.run_speed, delta=0.5)
        s = settle(g, b, BodyState(x=30.0, y=1.0))
        apex = 0.0
        for _ in range(60):
            step(g, b, s, ACTIONS[3])
            apex = max(apex, s.y - 1.0)
        # held jump: v^2 / (2g) with the game's jump velocity
        self.assertAlmostEqual(apex, b.jump_velocity ** 2 / (2 * b.gravity), delta=0.4)

    def test_walls_stop_the_body(self):
        g = Grid.from_ascii(box(12, 10))
        b = BodyParams()
        s = settle(g, b, BodyState(x=6.0, y=1.0))
        for _ in range(100):
            step(g, b, s, ACTIONS[2])
        self.assertLessEqual(s.x + b.width / 2, 11.0 + 1e-6)

    def test_cannot_jump_when_disabled(self):
        g = Grid.from_ascii(box(20, 12))
        b = BodyParams(can_jump=False)
        s = settle(g, b, BodyState(x=8.0, y=1.0))
        for _ in range(30):
            step(g, b, s, ACTIONS[3])
        self.assertAlmostEqual(s.y, 1.0, delta=1e-6)


class PlannerTests(unittest.TestCase):
    def test_jump_onto_ledge(self):
        rows = box(32, 12, 1)
        for r in (9, 10):  # two-block ledge on the right half
            rows[r] = "#" + "." * 15 + "#" * 16
        g = Grid.from_ascii(rows)
        p = Planner(g, BodyParams(), NavSettings())
        route = p.plan(p.rest_node(6.0, 1.0), p.goal_node(24.0, 4.0))
        self.assertIsNotNone(route)
        self.assertIn(JUMP, [e.kind for e in route])

    def test_no_jump_when_injured_or_disallowed(self):
        rows = box(32, 12, 1)
        for r in (9, 10):
            rows[r] = "#" + "." * 15 + "#" * 16
        g = Grid.from_ascii(rows)
        for body, settings in ((BodyParams(can_jump=False), NavSettings()),
                               (BodyParams(), NavSettings(allow_jump=False))):
            p = Planner(g, body, settings)
            self.assertIsNone(p.plan(p.rest_node(6.0, 1.0), p.goal_node(24.0, 4.0)))

    def test_dangerous_drop_is_refused(self):
        # A 40-block shaft: falling it would exceed the safe landing speed.
        rows = ["#" + "." * 30 + "#"] * 8 + ["#" * 12 + "." * 8 + "#" * 12] * 40 + ["#" * 32]
        g = Grid.from_ascii(rows)
        p = Planner(g, BodyParams(), NavSettings())
        start = p.rest_node(6.0, 41.0)
        self.assertIsNotNone(start)
        self.assertIsNone(p.plan(start, p.goal_node(16.0, 1.0)))

    def test_hazard_avoided(self):
        rows = box(32, 16, 1)  # tall enough for a full jump (a head bump rejects the edge)
        rows[-2] = "#" + "." * 13 + "^^^^" + "." * 13 + "#"
        g = Grid.from_ascii(rows)
        p = Planner(g, BodyParams(), NavSettings())
        route = p.plan(p.rest_node(6.0, 1.0), p.goal_node(26.0, 2.0))
        self.assertIsNotNone(route)
        self.assertTrue(all(e.hazard <= 0 for e in route))
        self.assertIn(JUMP, [e.kind for e in route])  # jumps over instead of walking through

    def test_crawl_through_low_gap(self):
        rows = box(32, 12, 1)
        for r in range(0, 8):
            rows[r] = "#" + "." * 12 + "#" * 6 + "." * 12 + "#"
        g = Grid.from_ascii(rows)
        p = Planner(g, BodyParams(), NavSettings())
        route = p.plan(p.rest_node(5.0, 1.0), p.goal_node(26.0, 2.0))
        self.assertIsNotNone(route)
        self.assertIn(CROUCH, [e.end[2] for e in route])
        p2 = Planner(g, BodyParams(), NavSettings(allow_crouch=False))
        self.assertIsNone(p2.plan(p2.rest_node(5.0, 1.0), p2.goal_node(26.0, 2.0)))

    def test_goal_node_is_horizontally_nearest(self):
        g = Grid.from_ascii(box(32, 12))
        p = Planner(g, BodyParams(), NavSettings())
        for x in (8.0, 8.5, 9.0, 20.0):
            n = p.goal_node(x, 3.0)
            self.assertAlmostEqual(n[0] * 0.5, x)
            self.assertEqual(n[2], STAND)


class AgentTests(unittest.TestCase):
    def test_walk_stops_at_goal_both_directions(self):
        g = Grid.from_ascii(box(40, 10))
        b = BodyParams()
        for sx, gx in ((5.0, 30.0), (33.0, 8.0)):
            s = settle(g, b, BodyState(x=sx, y=1.0))
            a = NavAgent(g, b, NavSettings())
            a.set_goal_xy(gx, 3.0)
            run(a, g, b, s)
            self.assertEqual(a.status, ARRIVED)
            self.assertLess(abs(s.x - gx), 0.5, f"{sx}->{gx} ended at {s.x}")

    def test_manual_input_cancels_and_releases(self):
        g = Grid.from_ascii(box(40, 10))
        b = BodyParams()
        s = settle(g, b, BodyState(x=5.0, y=1.0))
        a = NavAgent(g, b, NavSettings())
        a.set_goal_xy(30.0, 3.0)
        for t in range(20):
            step(g, b, s, a.tick(Obs.of(s)))
        self.assertEqual(a.status, MOVING)
        self.assertEqual(a.tick(Obs.of(s), manual_input=True), NO_KEYS)
        self.assertEqual(a.status, CANCELLED)
        self.assertEqual(a.tick(Obs.of(s)), NO_KEYS)

    def test_unreachable_presses_nothing(self):
        rows = box(32, 12, 1)
        for r in range(0, 11):
            rows[r] = "#" + "." * 14 + "#" + "." * 15 + "#"
        g = Grid.from_ascii(rows)
        b = BodyParams()
        s = settle(g, b, BodyState(x=5.0, y=1.0))
        a = NavAgent(g, b, NavSettings())
        a.set_goal_xy(25.0, 3.0)
        self.assertEqual(a.tick(Obs.of(s)), NO_KEYS)
        self.assertEqual(a.status, UNREACHABLE)


    def test_gives_up_without_a_valid_pose(self):
        g = Grid.from_ascii(box(40, 10))
        b = BodyParams()
        a = NavAgent(g, b, NavSettings())
        a.set_goal_xy(30.0, 3.0)
        floating = Obs(x=10.0, y=5.5, vx=0.0, vy=0.0, grounded=False, climbing=False, crouch=0.0)
        for _ in range(int(4.5 / b.dt)):
            self.assertEqual(a.tick(floating), NO_KEYS)
        self.assertEqual(a.status, "stuck")

    def test_escapes_liquid_but_not_into_hazard(self):
        g = Grid.from_ascii(box(40, 10))
        for x in range(1, 12):
            g.set(x, 1, hazard=0.5)  # a pool around the start (liquid level)
            g.set(x, 2, hazard=0.5)
        b = BodyParams()
        s = settle(g, b, BodyState(x=5.0, y=1.0))
        a = NavAgent(g, b, NavSettings())
        a.set_goal_xy(30.0, 3.0)
        run(a, g, b, s)
        self.assertEqual(a.status, ARRIVED)
        # a goal inside the pool is never accepted as a destination
        a2 = NavAgent(g, b, NavSettings())
        a2.set_goal_xy(5.0, 3.0)
        self.assertNotEqual(a2.goal and a2.goal[0] * 0.5, 5.0)


class EnvTests(unittest.TestCase):
    def test_reward_cannot_be_farmed_by_idling_or_jumping(self):
        from navigator.env import FollowerPolicy, NavEnv
        env = NavEnv(split="eval", seed=11, pool_size=4)
        totals = {}
        for name in ("idle", "jump", "follower"):
            obs, _ = env.reset(seed=5)
            pol = FollowerPolicy(env)
            total, done = 0.0, False
            while not done:
                a = {"idle": 0, "jump": 3, "follower": None}[name]
                a = pol.act(obs) if a is None else a
                obs, r, term, trunc, info = env.step(a)
                total += r
                done = term or trunc
            totals[name] = total
        self.assertGreater(totals["follower"], totals["idle"])
        self.assertGreater(totals["follower"], totals["jump"])
        self.assertLess(totals["idle"], 0.0)

    def test_observation_matches_spec(self):
        from navigator.env import NavEnv
        env = NavEnv(split="eval", seed=1, pool_size=2)
        obs, _ = env.reset(seed=1)
        self.assertEqual(obs.shape, (features.OBS_DIM,))
        self.assertTrue((abs(obs) <= 2.0).all())


class CompatTests(unittest.TestCase):
    def _fake_sb3(self, path, obs, act, policy):
        data = {"observation_space": obs, "action_space": act,
                "policy_class": {":type:": "<class 'abc.ABCMeta'>", ":serialized:": policy}}
        with zipfile.ZipFile(path, "w") as z:
            z.writestr("data", json.dumps(data))

    def test_refuses_pixel_and_multidiscrete_checkpoints(self):
        import base64
        d = tempfile.mkdtemp()
        try:
            cnn = os.path.join(d, "cuneural_like.zip")
            self._fake_sb3(cnn,
                           {":type:": "<class 'gymnasium.spaces.box.Box'>", "_shape": [4, 84, 84], "dtype": "uint8"},
                           {":type:": "<class 'gymnasium.spaces.multi_discrete.MultiDiscrete'>", "nvec": "[3, 2, 2]"},
                           base64.b64encode(b"sb3_contrib.ppo_recurrent.policies\nRecurrentActorCriticCnnLstmPolicy").decode())
            r = compat.check(cnn)
            self.assertFalse(r.compatible)
            text = " ".join(r.reasons)
            self.assertIn("LSTM", text)
            self.assertIn("uint8", text)
            self.assertIn("Discrete n=", text)
            ok = os.path.join(d, "nav.zip")
            self._fake_sb3(ok,
                           {":type:": "<class 'gymnasium.spaces.box.Box'>", "_shape": [features.OBS_DIM], "dtype": "float32"},
                           {":type:": "<class 'gymnasium.spaces.discrete.Discrete'>", "n": features.N_ACTIONS},
                           base64.b64encode(b"stable_baselines3.common.policies\nActorCriticPolicy").decode())
            self.assertTrue(compat.check(ok).compatible)
            with self.assertRaises(ValueError):
                compat.require_compatible(cnn)
        finally:
            shutil.rmtree(d)


@unittest.skipUnless(shutil.which("mcs") and shutil.which("mono"), "mono not installed")
class CSharpParityTests(unittest.TestCase):
    def test_csharp_core_matches_python(self):
        d = tempfile.mkdtemp()
        try:
            exe = os.path.join(d, "NavCoreTests.exe")
            src = [os.path.join(ROOT, "plugin", "NavCore", f) for f in sorted(os.listdir(os.path.join(ROOT, "plugin", "NavCore")))
                   if f.endswith(".cs")]
            src += [os.path.join(ROOT, "plugin", "NavCore.Tests", "ParityTests.cs")]
            subprocess.run(["mcs", "-langversion:7.2", "-r:System.Core", "-out:" + exe] + src, check=True,
                           capture_output=True)
            out = subprocess.run(["mono", exe, os.path.join(HERE, "fixtures", "parity.json")],
                                 capture_output=True, text=True)
            self.assertEqual(out.returncode, 0, out.stdout + out.stderr)
            self.assertIn("PASS", out.stdout)
        finally:
            shutil.rmtree(d)


if __name__ == "__main__":
    unittest.main()
