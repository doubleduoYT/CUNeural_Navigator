import json
from pathlib import Path
import tempfile
import unittest
import zipfile

from navigator.checkpoints import resume_path


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        (self.root / "checkpoints").mkdir()

    def save(self, name, steps):
        path = self.root / name
        with zipfile.ZipFile(path, "w") as z:
            z.writestr("data", json.dumps({"num_timesteps": steps}))
        return path

    def test_missing_resume_never_starts_scratch(self):
        self.assertIsNone(resume_path(self.root, False))
        with self.assertRaises(FileNotFoundError):
            resume_path(self.root, True)

    def test_existing_output_protected(self):
        self.save("bc_init.zip", 0)
        with self.assertRaises(FileExistsError):
            resume_path(self.root, False)

    def test_use_steps_not_mtime_and_prefer_final_on_tie(self):
        final = self.save("final.zip", 2048)
        self.save("checkpoints/ppo_1024_steps.zip", 1024)
        self.assertEqual(resume_path(self.root, True), final)
        self.save("checkpoints/ppo_2048_steps.zip", 2048)
        self.assertEqual(resume_path(self.root, True), final)
        latest = self.save("checkpoints/ppo_4096_steps.zip", 4096)
        self.assertEqual(resume_path(self.root, True), latest)
