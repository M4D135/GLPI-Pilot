"""Portable regression fixtures for the probe; passing these never qualifies Windows."""
import importlib.util
import errno
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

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
            connections = []
            connect = sqlite3.connect
            remove = shutil.rmtree
            class TrackedConnection(sqlite3.Connection):
                closed = False
                def close(self):
                    super().close()
                    self.closed = True
            def open_database(*args, **kwargs):
                self.assertTrue(all(connection.closed for connection in connections), "The original connection must close before reopening.")
                connection = connect(*args, factory=TrackedConnection, **kwargs)
                connections.append(connection)
                return connection
            def remove_folder(*args, **kwargs):
                self.assertEqual(len(connections), 2)
                self.assertTrue(all(connection.closed for connection in connections), "Both SQLite handles must close before cleanup.")
                return remove(*args, **kwargs)
            with mock.patch.object(sqlite3, "connect", side_effect=open_database), mock.patch.object(shutil, "rmtree", side_effect=remove_folder):
                result = probe.storage_probe(root, Path(shutil.which("git")))
            self.assertTrue(result.get("ok"), result)
            self.assertTrue(result["cleanup"]["ok"])
            self.assertEqual(list(root.iterdir()), [])

    def test_storage_error_reports_primitive_and_errno_without_private_details(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Diagnostic-") as name:
            private_name = str(Path(name) / "private-account-name")
            # These injected guards fail before any fcntl operation. The empty
            # stand-in permits this diagnostic fixture on native Windows, but
            # raises AttributeError if the probe reaches a real primitive.
            with mock.patch.dict(sys.modules, {"fcntl": SimpleNamespace()}), mock.patch.object(probe, "check_private_path", side_effect=OSError(errno.ELOOP, private_name, private_name)):
                result = probe.storage_probe(Path(name), Path("unused-git"))
            self.assertFalse(result["ok"])
            self.assertEqual(result["phase"], "data-root-guard")
            self.assertEqual(result["errno"], errno.ELOOP)
            self.assertEqual(result["errnoName"], errno.errorcode[errno.ELOOP])
            self.assertNotIn(name, json.dumps(result))
            self.assertNotIn("private-account-name", json.dumps(result))
            self.assertEqual(list(Path(name).iterdir()), [])

    def test_cleanup_failure_does_not_replace_the_original_primitive_failure(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Diagnostic-") as name:
            denied = PermissionError(errno.EACCES, "synthetic-private-account", name)
            busy = OSError(errno.EBUSY, "synthetic-private-account", name)
            with mock.patch.dict(sys.modules, {"fcntl": SimpleNamespace()}), mock.patch.object(probe, "check_private_path", side_effect=[None, denied]), mock.patch.object(shutil, "rmtree", side_effect=busy):
                result = probe.storage_probe(Path(name), Path("unused-git"))
            self.assertFalse(result["ok"])
            self.assertEqual(result["phase"], "scratch-directory-guard")
            self.assertEqual(result["errno"], errno.EACCES)
            self.assertEqual(result["cleanup"]["phase"], "private-directory-cleanup")
            self.assertEqual(result["cleanup"]["errno"], errno.EBUSY)
            self.assertNotIn(name, json.dumps(result))
            self.assertNotIn("synthetic-private-account", json.dumps(result))

    @unittest.skipUnless(sys.platform == "linux", "portable SQLite diagnostics do not qualify Cygwin")
    def test_sqlite_creation_diagnostic_observes_both_masks_and_unix_without_repair(self):
        with tempfile.TemporaryDirectory(prefix="GLPI-KBZA-Sqlite-") as name:
            old = os.umask(0o022)
            try:
                with mock.patch.object(os, "chmod", side_effect=AssertionError("Do not repair permissions after creation.")):
                    result = probe.sqlite_creation_probe(Path(name))
                self.assertEqual(os.umask(0o022), 0o022, "The diagnostic must restore its caller's mask.")
            finally:
                os.umask(old)
            self.assertTrue(result["diagnosticOnly"])
            self.assertEqual(result["inheritedUmask"], "0022")
            self.assertEqual({item["case"] for item in result["cases"]}, {"default-inherited", "default-077", "unix-inherited", "unix-077"})
            for item in result["cases"]:
                self.assertTrue(item["observed"], item)
                self.assertEqual(item["database"], {"regular": True, "mode": "0600", "ownerMatches": True, "links": 1})
                self.assertEqual(item["rollback"], {"regular": True, "mode": "0600", "ownerMatches": True, "links": 1})
            self.assertEqual(list(Path(name).iterdir()), [])
            self.assertNotIn(name, json.dumps(result))


if __name__ == "__main__":
    unittest.main()
