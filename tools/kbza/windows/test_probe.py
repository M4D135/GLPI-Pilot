"""Portable regression fixtures for the probe; passing these never qualifies Windows."""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

SOURCE = Path(__file__).with_name("probe_runtime.py").resolve()
SPEC = importlib.util.spec_from_file_location("kbza_runtime_probe_fixture", SOURCE)
probe = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(probe)


class ProbeChecks(unittest.TestCase):
    def test_hash_pin_is_mandatory(self):
        with self.assertRaises(ValueError):
            probe.verify_manifest(Path("absent.json"), "0" * 64, Path("/"))

    def test_manifest_hash_mismatch_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Guard-") as name:
            manifest = Path(name) / "qualification.json"
            manifest.write_text('{"schema":1,"files":[]}', encoding="utf-8")
            with self.assertRaises(ValueError):
                probe.verify_manifest(manifest, "1" * 64, Path(name))

    @unittest.skipUnless(sys.platform == "linux", "portable fixture uses the Linux permission model")
    def test_unsafe_ancestor_and_symlink_are_rejected(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Guard-") as name:
            root = Path(name)
            os.chmod(root, 0o700)
            probe.check_private_path(root)
            os.chmod(root, 0o777)
            with self.assertRaises(ValueError):
                probe.check_private_path(root)
            os.chmod(root, 0o700)
            linked = root / "linked"
            linked.symlink_to(root, target_is_directory=True)
            with self.assertRaises(OSError):
                probe.check_private_path(linked)

    @unittest.skipIf(sys.platform == "cygwin", "non-Cygwin rejection fixture")
    def test_other_platform_is_never_reported_as_qualified(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Guard-") as name:
            output = subprocess.run([sys.executable, "-I", "-B", str(SOURCE), "--manifest", name + "/missing.json",
                                     "--manifest-sha256", "1" * 64, "--runtime-root", "/", "--data-root", name],
                                    capture_output=True, text=True, timeout=5, check=False)
            report = json.loads(output.stdout)
            self.assertEqual(output.returncode, 2)
            self.assertEqual(report["capabilities"], {"runtimePrimitives": False, "budgetPrimitives": False, "boundedKbzaSearch": False})
            self.assertNotIn(name, output.stdout)
            self.assertEqual(output.stderr, "")

    @unittest.skipUnless(sys.platform == "linux", "proves probe mechanics on Linux, not Windows compatibility")
    def test_resource_measurements_are_separate_and_limits_are_restored(self):
        for mode in ("committed", "virtual"):
            with self.subTest(mode=mode):
                result = probe.run_child(mode)
                self.assertTrue(result.get("ok"), result)
                self.assertTrue(result["limitRoundTrip"])
                self.assertTrue(result["restoredOriginalLimits"])
                self.assertEqual(result["experiment"], mode)

    @unittest.skipUnless(sys.platform == "linux", "proves probe mechanics on Linux, not Windows compatibility")
    def test_fork_exec_timer_and_fd_channel(self):
        for mode in ("inherit", "timer"):
            with self.subTest(mode=mode):
                result = probe.run_child(mode)
                self.assertTrue(result.get("ok"), result)
        self.assertTrue(probe.ipc_probe().get("ok"))

    @unittest.skipUnless(sys.platform == "linux" and shutil.which("git"), "portable private-storage fixture needs Linux and Git")
    def test_private_storage_lock_fts5_git_and_cleanup(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Storage-") as name:
            root = Path(name)
            os.chmod(root, 0o700)
            result = probe.storage_probe(root, Path(shutil.which("git")))
            self.assertTrue(result.get("ok"), result)
            self.assertEqual(list(root.iterdir()), [])


if __name__ == "__main__":
    unittest.main()
