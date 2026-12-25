"""The KBZA archive a release uses: always the same bytes, and a record that belongs to this commit."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

REPO = Path(__file__).resolve().parents[2]
TOOLS = REPO / "tools/kbza"
sys.path.insert(0, str(TOOLS))
import deliver  # noqa: E402
import prepare  # noqa: E402

with mock.patch.dict(os.environ, {"GLPI_VERSION": "6.3.1"}):
    SPEC = importlib.util.spec_from_file_location("refresh_windows_pack_delivery", REPO / "build-tools/refresh_windows_pack.py")
    refresh = importlib.util.module_from_spec(SPEC)
    SPEC.loader.exec_module(refresh)


class DeliveryChecks(unittest.TestCase):
    """The private component is absent here: an invented one goes through the same steps."""

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.component, self.archive, self.record = self.root / "component", self.root / "kbza.zip", self.root / "delivery.json"
        self.files = {"component.json": b"{}\n", "glpi_bridge.py": b"# invented\n", "python/python.exe": b"MZ invented", "upstream/noyau.py": b"value = 1\n" * 200}
        for name, data in self.files.items():
            (self.component / name).parent.mkdir(parents=True, exist_ok=True)
            (self.component / name).write_bytes(data)
        self.qualification = self.root / "report.json"
        self.qualification.write_text('{"invented": true}')

        def verify(component, pin, qualification, require_windows_qualified):
            self.assertEqual(pin, deliver.python_embarque.manifest_sha256())
            self.assertEqual(require_windows_qualified, qualification is not None)
            return {"schema": "glpi-kbza-stage/2", "files": list(self.files), "windowsQualified": qualification is not None,
                    "boundedKbzaSearch": False, "distribution": "glpi_pilot_packs_only"}
        verified = mock.patch.object(deliver.stage, "verify", verify)
        verified.start()
        self.addCleanup(verified.stop)

    def test_the_same_component_always_gives_the_same_archive_and_no_record_before_its_qualification(self):
        first = deliver.deliver(self.component, self.archive, record=self.record)
        for name in self.files:
            os.utime(self.component / name, (1, 1))
        second = deliver.deliver(self.component, self.root / "again.zip", record=self.record)
        self.assertEqual(self.archive.read_bytes(), (self.root / "again.zip").read_bytes())
        self.assertEqual((first["sha256"], first["bytes"]), (second["sha256"], second["bytes"]))
        self.assertEqual(first["sha256"], hashlib.sha256(self.archive.read_bytes()).hexdigest())
        self.assertFalse(self.record.exists())

    def test_the_record_gives_the_release_job_the_archive_and_the_manifest_of_the_pack(self):
        deliver.deliver(self.component, self.archive)
        value = deliver.deliver(self.component, self.archive, self.qualification, self.record)
        self.assertEqual(json.loads(self.record.read_text(encoding="utf-8")), value)
        folder = deliver.knowledge_pack.KBZA_PREFIX
        self.assertEqual(refresh.component_files(self.archive, value), {folder + name: data for name, data in self.files.items()})
        manifest = json.loads(refresh.knowledge_manifest(value))
        self.assertTrue(manifest["complete"] and manifest["kbzaWindowsQualified"] and manifest["publicationAllowed"])
        self.assertEqual({row["path"] for row in manifest["files"]}, {folder + name for name in self.files} | deliver.knowledge_pack.base_inventory().keys())
        self.assertEqual(manifest["components"]["kbza"]["qualificationSha256"], hashlib.sha256(self.qualification.read_bytes()).hexdigest())

    def test_an_unqualified_component_or_another_folder_never_reaches_a_pack(self):
        value = deliver.deliver(self.component, self.archive, self.qualification, self.record)
        for change in ({"view": {**value["view"], "windowsQualified": False}}, {"folder": "wad/components/kbza-0.0.1/"}):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "not the qualified component"):
                refresh.knowledge_manifest({**value, **change})

    def test_an_archive_that_no_longer_holds_this_component_is_refused(self):
        deliver.deliver(self.component, self.archive)
        (self.component / "glpi_bridge.py").write_bytes(b"# changed after the archive\n")
        with self.assertRaisesRegex(ValueError, "another file: glpi_bridge.py"):
            deliver.deliver(self.component, self.archive, self.qualification, self.record)
        self.files["added.py"] = b"pass\n"
        (self.component / "added.py").write_bytes(b"pass\n")
        with self.assertRaisesRegex(ValueError, "does not hold this component"):
            deliver.deliver(self.component, self.archive, self.qualification, self.record)
        self.assertFalse(self.record.exists())

    def test_the_archive_stays_out_of_the_component(self):
        with self.assertRaisesRegex(ValueError, "outside the component"):
            deliver.deliver(self.component, self.component / "kbza.zip")

    @unittest.skipUnless(deliver.RECORD.is_file(), "the component of this commit has no Windows qualification yet")
    def test_the_recorded_component_is_the_one_of_this_commit(self):
        value = json.loads(deliver.RECORD.read_text(encoding="utf-8"))
        rows = {row["path"]: row["sha256"] for row in value["files"]}
        expected = {name: hashlib.sha256((TOOLS / name).read_bytes()).hexdigest() for name in (*prepare.PROGRAMS, "NOTICE-KBZA.txt")}
        expected["upstream/upstream.json"] = hashlib.sha256((TOOLS / "upstream.json").read_bytes()).hexdigest()
        expected.update({"upstream/" + row["path"]: row["sha256"] for row in json.loads((TOOLS / "upstream.json").read_text(encoding="utf-8"))["files"]})
        expected.update({"python/" + name: digest for name, digest in deliver.python_embarque.KEPT.items()})
        self.assertEqual({name: rows.get(name) for name in expected}, expected, "KBZA changed since its qualification: qualify it again, then run deliver.py")
        self.assertEqual(rows.keys() - expected.keys(), {"component.json", "runtime.json", "qualification-manifest.json"})
        self.assertEqual(value["folder"], deliver.knowledge_pack.KBZA_PREFIX)
        self.assertEqual(value["view"]["runtimeManifestSha256"], deliver.python_embarque.manifest_sha256())
        self.assertIs(value["view"]["windowsQualified"], True)


if __name__ == "__main__":
    unittest.main()
