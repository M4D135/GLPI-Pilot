"""Small Windows acceptance case for the actual generated Assembler.cmd."""

import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import importlib.util
import zipfile


with patch.dict(os.environ, {"GLPI_VERSION": "5.9.21"}):
    spec = importlib.util.spec_from_file_location(
        "refresh_windows_pack", Path(__file__).resolve().parents[2] / "build-tools/refresh_windows_pack.py"
    )
    pack = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(pack)


class WindowsAssemblerTest(unittest.TestCase):
    def test_command_is_ascii_with_windows_line_endings(self):
        script = pack.assembler(90, "a" * 64)
        self.assertIn(b"System32\\WindowsPowerShell\\v1.0\\powershell.exe", script)
        self.assertEqual(script.count(b"\n"), script.count(b"\r\n"))
        self.assertNotIn(b"Get-FileHash", script)
        self.assertIn(b"[System.IO.File]::OpenRead", script)

    @unittest.skipUnless(sys.platform == "win32", "requires real cmd.exe and Windows PowerShell")
    def test_assembly_and_failure_leave_only_verified_zip(self):
        for scenario in ("valid", "corrupt", "missing", "already-there"):
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory(prefix="pack & essai ") as d:
                folder = Path(d)
                sample = folder / "test.zip"
                with zipfile.ZipFile(sample, "w") as z:
                    z.writestr("proof.txt", "Essai fictif")
                data = sample.read_bytes()
                parts = (data[:17], data[17:40], data[40:])
                target = folder / pack.ZIP_NAME
                for index, content in enumerate(parts, 1):
                    if scenario == "missing" and index == 3:
                        continue
                    if scenario == "corrupt" and index == 2:
                        content = bytes([content[0] ^ 1]) + content[1:]
                    (folder / f"{pack.ZIP_NAME}.{index:03d}").write_bytes(content)
                if scenario == "already-there":
                    target.write_bytes(b"Ne pas modifier")
                (folder / "Assembler.cmd").write_bytes(pack.assembler(len(data), hashlib.sha256(data).hexdigest()))
                # Reproduce PowerShell 7 invoking cmd.exe with a module path that can't find
                # Microsoft.PowerShell.Utility. Assembler.cmd pauses only for interactive use.
                env = os.environ | {"PSModulePath": str(folder / "NoModules")}
                call = subprocess.run(
                    [os.environ["COMSPEC"], "/d", "/c", "Assembler.cmd"], cwd=folder, env=env,
                    input=b"\n", stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=30
                )
                self.assertEqual(call.returncode, 0 if scenario == "valid" else 1, call.stdout)
                if scenario == "valid":
                    self.assertEqual(target.read_bytes(), data)
                elif scenario == "already-there":
                    self.assertEqual(target.read_bytes(), b"Ne pas modifier")
                else:
                    self.assertFalse(target.exists(), call.stdout)
                self.assertEqual(list(folder.glob("*.part")), [])


if __name__ == "__main__":
    unittest.main()
