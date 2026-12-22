"""Packaging checks on the actual pinned sources. Fake runtime bytes never qualify Windows."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import tempfile
import unittest
from unittest.mock import patch

import fixture
import no_memories
import stage

EMBEDDED = stage.python_embarque


class Staging(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "component"
        shutil.copytree(fixture.component(), self.root)
        kept = {}
        for name in ("python.exe", "LICENSE.txt", "python314.dll"):
            data = ("SYNTHETIC, not executable: " + name).encode()
            (self.root / "python").mkdir(exist_ok=True)
            (self.root / "python" / name).write_bytes(data)
            kept[name] = hashlib.sha256(data).hexdigest()
        changed = patch.object(EMBEDDED, "KEPT", kept)
        changed.start()
        self.addCleanup(changed.stop)
        self.hash = EMBEDDED.manifest_sha256()
        (self.root / "qualification-manifest.json").write_bytes(EMBEDDED.inventory())
        (self.root / "runtime.json").write_bytes(EMBEDDED.launcher())

    def report(self, **changes):
        metadata = json.loads((self.root / "component.json").read_text(encoding="utf-8"))
        path = Path(self.temp.name) / "report.json"
        path.write_text(json.dumps({"schema": stage.QUALIFICATION, "platform": "windows", "manifestSha256": self.hash,
            "kbzaCommit": metadata["upstreamCommit"], "programs": metadata["programs"],
            "journalChecks": dict.fromkeys(stage.CHECKS, True), **changes}))
        return path

    def test_staging_rechecks_everything_and_needs_a_complete_windows_report(self):
        result = stage.verify(self.root, self.hash)
        self.assertFalse(result["windowsQualified"])
        with self.assertRaisesRegex(ValueError, "has not passed integration"):
            stage.verify(self.root, self.hash, require_windows_qualified=True)
        self.assertTrue(stage.verify(self.root, self.hash, self.report())["windowsQualified"])
        for change in ({"platform": "linux"}, {"journalChecks": {}}, {"programs": {}}, {"kbzaCommit": "0" * 40},
                       {"journalChecks": {**dict.fromkeys(stage.CHECKS, True), "legacyJournals": False}}):
            with self.subTest(change=change):
                self.assertFalse(stage.verify(self.root, self.hash, self.report(**change))["windowsQualified"])
        destination = Path(self.temp.name) / "staged"
        stage.stage(self.root, destination, runtime_manifest_sha256=self.hash)
        self.assertEqual(stage.verify(destination, self.hash)["files"], result["files"])

    def test_unlisted_changed_or_missing_files_are_refused(self):
        with self.assertRaisesRegex(ValueError, "independently approved"):
            stage.verify(self.root, "0" * 64)
        for name, data, message in (("memoire-personnelle.sqlite3", b"SYNTHETIC", "unlisted files"),
                                    ("python/python.exe", b"altered", "Runtime file differs"),
                                    ("runtime.json", b"{}", "launcher inventory"),
                                    ("glpi_learning.py", b"", "do not match this build"),
                                    ("NOTICE-KBZA.txt", b"", "do not match this build"),
                                    ("upstream/client/rerank.py", b"", "Pinned KBZA source differs")):
            with self.subTest(name=name):
                path = self.root / name
                before = path.read_bytes() if path.exists() else None
                path.write_bytes(data)
                with self.assertRaisesRegex(ValueError, message):
                    stage.verify(self.root, self.hash)
                path.unlink() if before is None else path.write_bytes(before)
        self.assertTrue(stage.verify(self.root, self.hash))

    def test_a_component_without_its_no_memory_receipt_is_refused(self):
        path = self.root / "component.json"
        metadata = json.loads(path.read_text(encoding="utf-8"))
        for receipt in (None, {}, {**metadata["noMemories"], "privateTerms": 0}, {**metadata["noMemories"], "contentSha256": "0" * 64}):
            path.write_text(json.dumps({**metadata, "noMemories": receipt}), encoding="utf-8")
            with self.subTest(receipt=receipt), self.assertRaisesRegex(ValueError, "no valid proof"):
                stage.verify(self.root, self.hash)

    def test_the_application_carries_the_same_pins_as_the_builder(self):
        host = (Path(__file__).resolve().parents[2] / "src/GlpiPilot/Core/RelaisKbzaWindows.cs").read_text(encoding="utf-8")
        with patch.object(EMBEDDED, "KEPT", self.official):
            self.assertEqual(re.search(r'ApprovedRuntimeManifestSha256 = "([0-9a-f]{64})"', host)[1], EMBEDDED.manifest_sha256())

    official = dict(EMBEDDED.KEPT)


class NoMemories(unittest.TestCase):
    """Each hidden item is found; the message names the file and the kind, never the value."""
    TERMS = "prenom\tZoé-Test\nnom\tLecœur\nmachine\tbaleine\n"

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "component"
        self.root.mkdir()
        self.terms = Path(self.temp.name) / "terms.txt"
        self.terms.write_text(self.TERMS, encoding="utf-8")

    def test_every_kind_of_trace_is_found_without_being_printed(self):
        hidden = (("note.py", b"SQLite format 3\0rest", "database"), ("a.py", b"GGUF....", "model-weights"),
            ("b.py", b"PK\x03\x04", "archive"), ("journal.jsonl", b"{}", "forbidden-name"),
            ("c.py", "quelqu.un@societe-inventee.fr".encode(), "email"), ("d.py", b"serveur 10.20.30.40", "ip-address"),
            ("e.py", b"/Users/quelquun/Projets", "personal-path"), ("f.py", b"C:\\Users\\quelquun\\", "personal-path"),
            ("g.py", b"imprimante.local:631", "local-host"), ("h.py", b"ghp_" + b"a1" * 12, "secret"),
            ("i.py", b"event:claude:0123456789abcdef0123456789", "memory-identifier"),
            ("j.py", b"https://intranet.societe-inventee.fr/x", "web-address"),
            ("k.py", "# ZOÉ-TEST a dit".encode(), "private-term:prenom"), ("l.py", b"zoe-test", "private-term:prenom"),
            ("m.py", "M. Lecoeur".encode(), "private-term:nom"), ("n.pyc", b"\xff\x00baleine-01\x00\xfe", "private-term:machine"),
            ("o.txt", "Baleine".encode("utf-16"), "private-term:machine"),
            ("p.exe", b"\xff\xfd" + "baleine".encode("utf-16-le") + b"\xff\xfd", "private-term:machine"))
        for name, data, kind in hidden:
            with self.subTest(name=name):
                path = self.root / name
                path.write_bytes(data)
                with self.assertRaises(ValueError) as refused:
                    no_memories.receipt(self.root, self.terms)
                self.assertIn(kind + " " + name, str(refused.exception))
                self.assertNotIn("baleine", str(refused.exception).casefold())
                path.unlink()

    def test_ordinary_code_passes_and_any_later_change_breaks_the_receipt(self):
        path = self.root / "code.py"
        path.write_text("HOST = '127.0.0.1'\nMASK = '255.255.255.0'\nURL = 'http://example.test/'\n", encoding="utf-8")
        receipt = no_memories.receipt(self.root, self.terms)
        no_memories.check(self.root, receipt)
        # A name encoded in base64 escapes a content search; the closed list does not.
        path.write_text("X = 'YmFsZWluZQ=='\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "no valid proof"):
            no_memories.check(self.root, receipt)

    def test_the_private_list_is_required(self):
        for content in ("", "x\tab\n"):
            self.terms.write_text(content, encoding="utf-8")
            with self.subTest(content=content), self.assertRaises(ValueError):
                no_memories.receipt(self.root, self.terms)


if __name__ == "__main__":
    unittest.main()
