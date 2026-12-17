import unittest

from navigator.levels import EVAL_SEEDS, TRAIN_SEEDS
from scripts.evaluate import FollowerPolicy, run, verify_pairs


class PairedEvaluation(unittest.TestCase):
    def test_different_goal_rejected(self):
        row = dict(seed=5, level=1, leg_mult=1, can_jump=True, start=0, goal=2, planned=1)
        with self.assertRaises(ValueError):
            verify_pairs([dict(trials=[row]), dict(trials=[dict(row, goal=3)])])

    def test_idle_failure_is_replayable(self):
        idle = run("idle", lambda env: lambda obs: 0, 1, 777)
        baseline = run("baseline", lambda env: FollowerPolicy(env).act, 1, 777)
        verify_pairs([idle, baseline])
        self.assertIsNone(idle["seconds_sd"])
        self.assertEqual(sum(idle["failures"].values()), 1)
        self.assertEqual(baseline["seconds_sd"], 0)
        level = idle["trials"][0]["level"]
        self.assertIn(level, EVAL_SEEDS)
        self.assertNotIn(level, TRAIN_SEEDS)
