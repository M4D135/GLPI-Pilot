"""Synthetic packaging checks. Fake runtime bytes never qualify Windows."""
import hashlib
import json
import os
from pathlib import Path
import tempfile
import unittest

import prepare
import stage


class Staging(unittest.TestCase):
    def setUp(self):
        source = os.environ.get("GLPI_KBZA_SOURCE")
        if not source:
            raise RuntimeError("GLPI_KBZA_SOURCE required for actual pinned-source packaging checks")
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "component"
        prepare.build(source, self.root)
        rows = []
        for role, name in [("python", "bin/python.exe"), ("cygwin", "bin/cygwin1.dll"), ("git", "bin/git.exe"),
                           ("cygpath", "bin/cygpath.exe"), ("license", "licenses/notice.txt"), ("source-offer", "licenses/sources.txt")]:
            path = self.root / "cygwin" / name
            path.parent.mkdir(parents=True, exist_ok=True)
            raw = ("SYNTHETIC QUALIFICATION FIXTURE: not executable, not redistributable runtime: " + role).encode()
            path.write_bytes(raw)
            rows.append({"path": name, "role": role, "sha256": hashlib.sha256(raw).hexdigest()})
        (self.root / "qualification-manifest.json").write_text(json.dumps({"schema": 1, "files": rows}))
        self.hash = stage.sha(self.root / "qualification-manifest.json")
        (self.root / "runtime.json").write_text(json.dumps({"schema": "glpi-kbza-runtime/1", "pathStyle": "cygwin",
            "python": "cygwin/bin/python.exe", "cygpath": "cygwin/bin/cygpath.exe"}))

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
