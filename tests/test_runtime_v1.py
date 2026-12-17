import csv
import unittest
from pathlib import Path

from navigator.runtime_v1 import Priority, Replay, Request, step_velocity


def rows(name):
    root = Path(__file__).resolve().parents[1] / "contracts" / "runtime-v1"
    with (root / (name + ".csv")).open() as f:
        yield from csv.DictReader(f)


class ContractTests(unittest.TestCase):
    def test_frames(self):
        replay = Replay()
        for row in rows("frames"):
            replay.stopped = row["stop"] == "1"
            requests = [Request("assist", "MoveX", Priority(int(row["priority"])), 1),
                        Request("nav", "MoveX", Priority.NAVIGATION, -1)]
            manual = ["MoveX"] if row["manual"] == "1" else []
            result = replay.resolve(float(row["time"]), requests, manual,
                                    online=row["online"] == "1")
            self.assertEqual(row["winner"], result["MoveX"].owner if result else "none")

    def test_physics(self):
        for row in rows("physics"):
            *args, x, y = map(float, row.values())
            vx, vy = step_velocity(*args)
            self.assertAlmostEqual(x, vx)
            self.assertAlmostEqual(y, vy)
