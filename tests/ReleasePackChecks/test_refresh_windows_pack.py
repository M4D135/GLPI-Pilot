"""The 6.x pack rebuilt from a small invented base, and the actual generated Assembler.cmd."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import importlib.util
import zipfile


REPO = Path(__file__).resolve().parents[2]
with patch.dict(os.environ, {"GLPI_VERSION": "6.1.0"}):
    spec = importlib.util.spec_from_file_location(
        "refresh_windows_pack", REPO / "build-tools/refresh_windows_pack.py"
    )
    pack = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(pack)


COMMIT = "c" * 40
FOLDER = "wad/components/kbza-2.36.16/"


def archive(path, files):
    with zipfile.ZipFile(path, "x", zipfile.ZIP_DEFLATED) as output:
        for name, data in files.items():
            output.writestr(name, data)


class RebuildTest(unittest.TestCase):
    """What a person receives: the full pack, and the overlay extracted over a folder already in place."""

    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="pack-essai-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        weights = b"GGUF invented starter model"
        model = patch.object(pack, "MODEL_SHA", pack.sha(weights))
        model.start()
        self.addCleanup(model.stop)
        manifest = b'{"schema":"invented former manifest"}'
        self.base = {
            pack.EXE: b"MZ former program", pack.KNOWLEDGE: manifest, pack.README: b"former readme",
            "wad/web/index.html": b"<main>same page</main>", "wad/web/js/former.js": b"export const former=1;",
            "wad/web/js/app.js": b"export const version=5;", "wad/docs/KBZA-Runtime-Cygwin.md": b"former engine",
            "wad/licenses/COMPOSANTS.txt": b"former list", "wad/licenses/base-only.txt": b"license kept from the base",
            "wad/knowledge/embeddings/model.gguf": b"GGUF kept from the base", "wad/components/opencode-2.4.2/opencode.exe": b"MZ kept",
            "wad/components/kbza/component.json": b"{}", "wad/components/kbza/cygwin/bin/python3.exe": b"MZ former runtime",
            pack.VERSION_FILE: json.dumps({"version": pack.BASE, "target": "win-x64", "release_channel": "public_evaluation",
                                           "publication_scope": "public", "windows_qualified": False, "webview2_runtime": "154",
                                           "knowledge_manifest_sha256": pack.sha(manifest)}).encode()}
        inventory = pack.checksums({name: pack.sha(data) for name, data in self.base.items()})
        archive(self.root / "base.zip", {**self.base, pack.INVENTORY: inventory, f"models/{pack.MODEL}": weights,
                                         "models/SHA256SUMS.txt": f"{pack.MODEL_SHA}  {pack.MODEL}\n".encode(),
                                         "models/selected-model.txt": b"qwen3.8-4b-distill"})
        self.component = {"component.json": b'{"schema":"glpi-kbza-component/2"}', "python/python.exe": b"MZ official Python"}
        archive(self.root / "kbza.zip", self.component)
        self.delivery = {"folder": FOLDER, "sha256": pack.sha((self.root / "kbza.zip").read_bytes()),
                         "files": [{"path": name, "bytes": len(data), "sha256": pack.sha(data)} for name, data in self.component.items()]}
        self.own = {pack.EXE: b"MZ new program", pack.KNOWLEDGE: b'{"schema":"invented new manifest"}', pack.README: b"new readme",
                    pack.RELEASE: b"new notes", "wad/web/index.html": b"<main>same page</main>", "wad/web/js/app.js": b"export const version=6;",
                    "wad/web/js/new.js": b"export const added=1;", "wad/licenses/COMPOSANTS.txt": b"new list"}

    def rebuild(self):
        build = {"version": pack.VERSION, "source_commit": COMMIT, "executable_sha256": pack.sha(self.own[pack.EXE]),
                 "date": "2026-12-23", "build_host": "Linux", "sdk": "10.0.402"}
        archive(self.root / "payload.zip", {**self.own, pack.VERSION_FILE: json.dumps(build), pack.DELIVERY: json.dumps(self.delivery)})
        full, small = self.root / "full.zip", self.root / "overlay.zip"
        changes, expected = pack.rebuild(self.root / "base.zip", full, small, self.root / "payload.zip", self.root / "kbza.zip", COMMIT)
        pack.verify(small, {name: expected[name] for name in changes})
        pack.verify(full, expected)
        with zipfile.ZipFile(full) as one, zipfile.ZipFile(small) as two:
            return {name: one.read(name) for name in one.namelist()}, {name: two.read(name) for name in two.namelist()}

    def test_the_full_pack_loses_the_former_engine_and_keeps_what_did_not_change(self):
        full, overlay = self.rebuild()
        gone = {"wad/components/kbza/component.json", "wad/components/kbza/cygwin/bin/python3.exe", "wad/docs/KBZA-Runtime-Cygwin.md", "wad/web/js/former.js"}
        self.assertFalse(gone & full.keys())
        self.assertEqual({name for name in self.base if name not in full}, gone)
        for name in ("wad/licenses/base-only.txt", "wad/knowledge/embeddings/model.gguf", "wad/components/opencode-2.4.2/opencode.exe"):
            self.assertEqual(full[name], self.base[name])
            self.assertNotIn(name, overlay)
        for name, data in {**self.own, **{FOLDER + name: data for name, data in self.component.items()}}.items():
            self.assertEqual(full[name], data)
        self.assertEqual(overlay.keys(), ({*self.own} - {"wad/web/index.html"}) | {FOLDER + name for name in self.component} | {pack.VERSION_FILE, pack.INVENTORY})
        listed = dict(reversed(line.split("  ", 1)) for line in full[pack.INVENTORY].decode().splitlines())
        self.assertEqual(listed.keys(), {name for name in full if not name.startswith("models/")} - {pack.INVENTORY})
        meta = json.loads(full[pack.VERSION_FILE])
        self.assertEqual((meta["version"], meta["source_commit"], meta["webview2_runtime"]), ("6.1.0", COMMIT, "154"))
        self.assertEqual(meta["knowledge_manifest_sha256"], pack.sha(self.own[pack.KNOWLEDGE]))
        self.assertIs(meta["windows_qualified"], False)

    def test_another_component_than_the_recorded_one_is_refused(self):
        (self.root / "kbza.zip").unlink()
        archive(self.root / "kbza.zip", {**self.component, "python/python.exe": b"MZ something else"})
        with self.assertRaisesRegex(ValueError, "Bad KBZA archive"):
            self.rebuild()
        self.assertFalse((self.root / "full.zip").exists())

    def test_the_recorded_files_and_the_archive_must_agree(self):
        self.delivery["files"][0]["sha256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "Bad KBZA file"):
            self.rebuild()

    def test_the_build_job_cannot_add_anything_else_to_the_pack(self):
        for name in ("wad/relais/bin/llama.dll", "wad/components/other.dll", "models/other.gguf", "autorun.inf"):
            with self.subTest(name=name):
                (self.root / "payload.zip").unlink(missing_ok=True)
                self.own[name] = b"unexpected"
                with self.assertRaisesRegex(ValueError, "Unexpected build input"):
                    self.rebuild()
                del self.own[name]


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
