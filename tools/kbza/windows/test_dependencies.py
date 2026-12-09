import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

SOURCE = Path(__file__).with_name("check_dependencies.py")
SPEC = importlib.util.spec_from_file_location("kbza_dependency_checks", SOURCE)
check = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(check)


class DependencyChecks(unittest.TestCase):
    def test_non_cygwin_does_not_claim_windows_qualification(self):
        if sys.platform.startswith("cygwin"):
            self.skipTest("This test checks refusal outside the target runtime.")
        result = subprocess.run([sys.executable, "-I", "-B", str(SOURCE), "--runtime-root", "/", "--manifest", "/absent",
                                 "--manifest-sha256", "1" * 64, "--system32", "/absent/System32"],
                                capture_output=True, text=True, timeout=5)
        value = json.loads(result.stdout)
        self.assertEqual(result.returncode, 3)
        self.assertFalse(value["dependenciesClosed"])
        self.assertFalse(value["boundedKbzaSearch"])
        self.assertEqual(value["error"], "real_cygwin_runtime_required")

    def test_inventory_cannot_supply_its_own_expected_hash(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "manifest.json"
            path.write_text('{"schema":1,"files":[]}')
            with self.assertRaisesRegex(ValueError, "unreviewed"):
                check.inventory(path, "1" * 64, Path(folder))

    def test_unresolved_package_dependency_is_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            lock = json.loads((SOURCE.parents[3] / "build-tools/kbza-cygwin.lock.json").read_text())
            lock["packages"]["git"]["dependencies"].append("outside_the_runtime")
            path = root / "usr/share/glpi-runtime/packages.json"
            path.parent.mkdir(parents=True)
            path.write_text(json.dumps(lock))
            with self.assertRaisesRegex(ValueError, "closure_incomplete"):
                check.packages(root, {"usr/share/glpi-runtime/packages.json": hashlib.sha256(path.read_bytes()).hexdigest()})

    def test_imports_do_not_resolve_from_external_path(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder) / "runtime"
            (root / "bin").mkdir(parents=True)
            (root / "bin/objdump.exe").write_bytes(b"fixture")
            external = Path(folder) / "external"
            external.mkdir()
            (external / "outside.dll").write_bytes(b"not in runtime")
            system32 = Path(folder) / "System32"
            system32.mkdir()
            output = "file format pei-x86-64\nDLL Name: outside.dll\n"
            with patch.object(check, "run", return_value=output), patch.dict(os.environ, {"PATH": str(external)}):
                with self.assertRaisesRegex(ValueError, "imported_dll_missing"):
                    check.imports(root, {"bin/objdump.exe": "1" * 64}, system32, {}, time.monotonic() + 5)

    def test_unknown_dll_beside_a_binary_cannot_shadow_reviewed_bin(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder) / "runtime"
            (root / "bin").mkdir(parents=True)
            (root / "plugins").mkdir()
            for name in ("bin/objdump.exe", "bin/cygfixture.dll", "plugins/module.dll", "plugins/cygfixture.dll"):
                (root / name).write_bytes(b"fixture")
            files = {"bin/objdump.exe": "1" * 64, "bin/cygfixture.dll": "2" * 64, "plugins/module.dll": "3" * 64}
            output = "file format pei-x86-64\nDLL Name: cygfixture.dll\n"
            with patch.object(check, "run", return_value=output), self.assertRaisesRegex(ValueError, "unlisted_local_dll_shadow"):
                check.imports(root, files, Path(folder) / "System32", {}, time.monotonic() + 5)

    @unittest.skipUnless(os.name == "posix", "Tests the generic POSIX child supervisor, not Cygwin qualification.")
    def test_output_bound_stops_and_reaps_the_child(self):
        with tempfile.TemporaryDirectory() as folder:
            pid_file = Path(folder) / "child.pid"
            code = f"import os,sys,time;open({str(pid_file)!r},'w').write(str(os.getpid()));sys.stdout.buffer.write(b'x'*70000);sys.stdout.flush();time.sleep(30)"
            before = time.monotonic()
            with patch.object(check, "MAX_OUTPUT", 1024), self.assertRaisesRegex(ValueError, "output_too_large"):
                check.run([sys.executable, "-I", "-B", "-c", code], dict(os.environ), 5)
            self.assertLess(time.monotonic() - before, 5)
            with self.assertRaises(ProcessLookupError):
                os.kill(int(pid_file.read_text()), 0)


if __name__ == "__main__":
    unittest.main()
