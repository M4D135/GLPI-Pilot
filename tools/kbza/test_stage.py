"""Synthetic packaging checks. Fake runtime bytes never qualify Windows."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import tempfile
import unittest

import prepare
import stage


def synthetic_runtime(root):
    rows = []
    for role, name in [("python", "bin/python.exe"), ("cygwin", "bin/cygwin1.dll"), ("git", "bin/git.exe"),
                       ("cygpath", "bin/cygpath.exe"), ("id", "bin/id.exe"),
                       ("license", "licenses/notice.txt"), ("source-offer", "licenses/sources.txt")]:
        path = root / "cygwin" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        raw = ("SYNTHETIC QUALIFICATION FIXTURE: not executable, not redistributable runtime: " + role).encode()
        path.write_bytes(raw)
        rows.append({"path": name, "role": role, "sha256": hashlib.sha256(raw).hexdigest()})
    (root / "qualification-manifest.json").write_text(json.dumps({"schema": 1, "files": rows}))
    identity = stage.sha(root / "qualification-manifest.json")
    (root / "runtime.json").write_text(json.dumps({"schema": "glpi-kbza-runtime/1", "pathStyle": "cygwin",
        "python": "cygwin/bin/python.exe", "cygpath": "cygwin/bin/cygpath.exe", "inventorySha256": identity}))
    return identity


class RuntimeContract(unittest.TestCase):
    """Exercise the launch descriptor without claiming executable Windows qualification."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.hash = synthetic_runtime(self.root)

    def test_complete_runtime_returns_only_its_verified_files(self):
        files = stage.runtime_files(self.root, self.hash)
        self.assertEqual(len(files), 7)
        self.assertIn("cygwin/bin/id.exe", files)
        self.assertEqual(set(files), {path.relative_to(self.root).as_posix()
                                     for path in (self.root / "cygwin").rglob("*") if path.is_file()})

    def test_launcher_requires_the_same_inventory_identity_as_the_verified_manifest(self):
        path = self.root / "runtime.json"
        original = json.loads(path.read_text())
        for value in (None, "", "0" * 64, 12, []):
            with self.subTest(value=value):
                settings = dict(original)
                if value is None:
                    settings.pop("inventorySha256")
                else:
                    settings["inventorySha256"] = value
                path.write_text(json.dumps(settings))
                with self.assertRaisesRegex(ValueError, "launcher inventory"):
                    stage.runtime_files(self.root, self.hash)

    def test_identity_executable_is_mandatory_even_with_an_internally_consistent_manifest(self):
        manifest_path = self.root / "qualification-manifest.json"
        manifest = json.loads(manifest_path.read_text())
        next(row for row in manifest["files"] if row["role"] == "id").pop("role")
        manifest_path.write_text(json.dumps(manifest))
        identity = stage.sha(manifest_path)
        settings_path = self.root / "runtime.json"
        settings = json.loads(settings_path.read_text())
        settings["inventorySha256"] = identity
        settings_path.write_text(json.dumps(settings))
        with self.assertRaisesRegex(ValueError, "pinned exactly once"):
            stage.runtime_files(self.root, identity)

    def test_wrong_launcher_target_and_changed_runtime_bytes_still_fail(self):
        settings_path = self.root / "runtime.json"
        settings = json.loads(settings_path.read_text())
        settings["python"] = "cygwin/bin/git.exe"
        settings_path.write_text(json.dumps(settings))
        with self.assertRaisesRegex(ValueError, "launcher does not use"):
            stage.runtime_files(self.root, self.hash)
        self.hash = synthetic_runtime(self.root)
        (self.root / "cygwin/bin/id.exe").write_text("altered fixture")
        with self.assertRaisesRegex(ValueError, "Runtime file differs"):
            stage.runtime_files(self.root, self.hash)

    def test_current_builder_and_windows_host_agree_on_roles_and_the_approved_pin(self):
        repo = Path(__file__).resolve().parents[2]
        spec = importlib.util.spec_from_file_location("glpi_runtime_builder_contract", repo / "build-tools/kbza_cygwin.py")
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        lock = json.loads((repo / "build-tools/kbza-cygwin.lock.json").read_text())
        host = (repo / "src/GlpiPilot/Core/RelaisKbzaWindows.cs").read_text()
        approved = re.search(r'ApprovedRuntimeManifestSha256 = "([0-9a-f]{64})"', host)
        self.assertIsNotNone(approved)
        self.assertEqual(lock["runtimeManifestSha256"], approved[1])
        for role in re.findall(r'Role\("([a-z]+)"\)', host):
            self.assertEqual(list(builder.ROLES.values()).count(role), 1, role)


class Staging(unittest.TestCase):
    def setUp(self):
        source = os.environ.get("GLPI_KBZA_SOURCE")
        if not source:
            raise RuntimeError("GLPI_KBZA_SOURCE required for actual pinned-source packaging checks")
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "component"
        prepare.build(source, self.root)
        self.hash = synthetic_runtime(self.root)

    def test_explicit_private_staging_rechecks_sources_and_never_qualifies_fake_windows(self):
        result = stage.verify(self.root, self.hash)
        self.assertEqual(result["sourceFiles"], 135)
        self.assertFalse(result["windowsQualified"])
        self.assertEqual(result["publicationLicense"], "not_granted_by_upstream")
        with self.assertRaisesRegex(ValueError, "has not passed integration"):
            stage.verify(self.root, self.hash, require_windows_qualified=True)
        destination = Path(self.temp.name) / "staged"
        stage.stage(self.root, destination, runtime_manifest_sha256=self.hash)
        self.assertEqual(stage.verify(destination, self.hash)["files"], result["files"])

    def test_user_database_or_unlisted_file_is_never_copied(self):
        (self.root / "memoire-personnelle.sqlite3").write_text("SYNTHETIC DATA DO NOT COPY")
        with self.assertRaisesRegex(ValueError, "unlisted files"):
            stage.verify(self.root, self.hash)

    def test_changed_sources_manifest_or_runtime_is_refused(self):
        with self.assertRaisesRegex(ValueError, "independently approved"):
            stage.verify(self.root, "0" * 64)
        path = self.root / "cygwin/bin/python.exe"
        path.write_text("tampered fixture")
        with self.assertRaisesRegex(ValueError, "Runtime file differs"):
            stage.verify(self.root, self.hash)


if __name__ == "__main__":
    unittest.main()
