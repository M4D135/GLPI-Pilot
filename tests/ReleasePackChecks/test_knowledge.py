"""Exact support-pack inventories, packaging gates and adversarial archives, offline."""
from contextlib import contextmanager, ExitStack
import hashlib
import importlib.util
import json
from pathlib import Path
import stat
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock
import warnings
import zipfile

REPO = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("glpi_knowledge_pack_checks", REPO / "build-tools/knowledge_pack.py")
pack = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(pack)


@contextmanager
def fixture():
    with tempfile.TemporaryDirectory(prefix="GLPI-Knowledge-Pack-") as temporary, ExitStack() as patches:
        root = Path(temporary)
        weights = root / "bge.gguf"
        weights.write_bytes(b"GGUF approved fixture embedding bytes")
        executable = b"MZ approved fixture OpenCode bytes"
        archive = root / "opencode.zip"
        with zipfile.ZipFile(archive, "x") as output:
            output.writestr("opencode.exe", executable)
        for name, value in {"BGE_BYTES": weights.stat().st_size, "BGE_SHA256": pack.file_hash(weights),
                            "OPENCODE_BYTES": len(executable), "OPENCODE_SHA256": hashlib.sha256(executable).hexdigest(),
                            "OPENCODE_ARCHIVE_BYTES": archive.stat().st_size, "OPENCODE_ARCHIVE_SHA256": pack.file_hash(archive)}.items():
            patches.enter_context(mock.patch.object(pack, name, value))
        yield SimpleNamespace(root=root, weights=weights, archive=archive, output=root / "ready", executable=executable,
                              build=lambda **options: pack.stage(root / "ready", bge=weights, opencode=archive, **options))


def archive_tree(root, output, extra=()):
    with zipfile.ZipFile(output, "x") as archive:
        for path in sorted(root.rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(root).as_posix())
        for name, value in extra:
            archive.writestr(name, value)


def amend(root, change):
    path = root / pack.MANIFEST
    manifest = json.loads(path.read_bytes())
    change(manifest)
    path.write_bytes(pack.canonical(manifest))


class KnowledgePins(unittest.TestCase):
    def test_release_pins_match_the_runtime_catalog_and_receipt_contract(self):
        catalog = (REPO / "src/GlpiPilot/Core/RelaisModelCatalog.cs").read_text()
        harness = (REPO / "src/GlpiPilot/Core/RelaisHarnessComponent.cs").read_text()
        self.assertIn(pack.BGE_SHA256, catalog)
        self.assertIn(pack.BGE_REVISION, catalog)
        self.assertIn(str(pack.BGE_BYTES), catalog)
        self.assertIn(pack.OPENCODE_SHA256, harness)
        self.assertIn(pack.OPENCODE_ARCHIVE_SHA256, harness)
        self.assertIn('Version = "' + pack.OPENCODE_VERSION + '"', harness)
        receipt = json.loads(pack.static_files()[pack.OPENCODE_PREFIX + "recu.json"])
        self.assertEqual(receipt, {"Version": "2.4.2", "Archive": pack.OPENCODE_ARCHIVE_SHA256, "Bytes": 278504840, "Sha256": pack.OPENCODE_SHA256})

    def test_upstream_license_texts_are_preserved_exactly(self):
        texts = pack.static_files()
        self.assertEqual(hashlib.sha256(texts["wad/knowledge/licenses/BGE-M3-MIT.txt"]).hexdigest(), "587a673933425dbc36ec61268d3b954051b2d3ef3c9b322ede357976055ffdd5")
        self.assertEqual(hashlib.sha256(texts[pack.OPENCODE_PREFIX + "LICENSE.txt"]).hexdigest(), "625f0f619133f89bbbb2abe37369613dfa1885eba1e50d02170deb62bb42cb6b")


class KnowledgePackChecks(unittest.TestCase):
    def test_offline_stage_is_exact_reusable_and_explicitly_incomplete_without_kbza(self):
        with fixture() as f:
            result = f.build(public_release=True)
            self.assertFalse(result["complete"])
            self.assertFalse(result["kbzaWindowsQualified"])
            self.assertFalse(result["containsChatWeights"])
            self.assertFalse(result["containsUserData"])
            self.assertTrue(result["publicationAllowed"])
            self.assertEqual({row["path"] for row in result["files"]}, set(pack.base_inventory()))
            self.assertEqual((f.output / pack.BGE_MEMBER).read_bytes(), f.weights.read_bytes())
            self.assertEqual((f.output / pack.OPENCODE_MEMBER).read_bytes(), f.executable)
            before = (f.output / pack.MANIFEST).read_bytes()
            self.assertEqual(f.build(), result)
            self.assertEqual((f.output / pack.MANIFEST).read_bytes(), before)

    def test_complete_and_windows_gates_refuse_before_network_or_output(self):
        for gate in ("require_complete", "require_windows_qualified"):
            with self.subTest(gate=gate), fixture() as f, mock.patch.object(pack.urllib.request, "urlopen") as network:
                with self.assertRaises(ValueError):
                    pack.stage(f.output, download=True, **{gate: True})
                network.assert_not_called()
                self.assertFalse(f.output.exists())

    def test_kbza_requires_an_independent_runtime_pin(self):
        with fixture() as f:
            component = f.root / "kbza"
            component.mkdir()
            with self.assertRaisesRegex(ValueError, "independently approved"):
                f.build(kbza=component)
            self.assertFalse(f.output.exists())

    def test_private_kbza_cannot_be_marked_for_public_redistribution(self):
        with fixture() as f:
            component = f.root / "kbza"
            component.mkdir()
            report = {"files": [], "windowsQualified": True, "boundedKbzaSearch": False, "publicationLicense": "not_granted_by_upstream"}
            with mock.patch.object(pack, "kbza_verifier", return_value=SimpleNamespace(verify=lambda *args: report)):
                with self.assertRaisesRegex(ValueError, "public redistribution"):
                    f.build(kbza=component, kbza_runtime_manifest_sha256="1" * 64, public_release=True)
            self.assertFalse(f.output.exists())

    def test_kbza_ships_in_public_packs_because_its_notice_allows_these_alone(self):
        notice = (REPO / "tools/kbza/NOTICE-KBZA.txt").read_text(encoding="utf-8")
        self.assertIn("packs", notice)
        for distribution, allowed in (("glpi_pilot_packs_only", True), ("private", False), (None, False)):
            with self.subTest(distribution=distribution):
                view = {"included": True, "windowsQualified": True, "boundedKbzaSearch": False, "distribution": distribution}
                manifest = pack.describe(pack.base_inventory(), view)
                self.assertIs(manifest["publicationAllowed"], allowed)

    def test_the_folder_of_kbza_carries_the_version_that_the_application_opens(self):
        program = (REPO / "src/GlpiPilot/Core/RelaisKbza.cs").read_text(encoding="utf-8")
        self.assertIn('Version = "' + pack.KBZA_VERSION + '"', program)
        self.assertIn('Folder = "kbza-" + Version', program)
        self.assertEqual(pack.KBZA_PREFIX, "wad/components/kbza-" + pack.KBZA_VERSION + "/")

    def test_full_archive_is_verified_without_extracting_weights(self):
        with fixture() as f:
            expected = f.build()
            archive = f.root / "pack.zip"
            archive_tree(f.output, archive)
            self.assertEqual(pack.verify(archive), expected)
            self.assertEqual(set(f.root.iterdir()), {f.weights, f.archive, f.output, archive})

    def test_application_mode_still_owns_every_component_path(self):
        with fixture() as f:
            f.build()
            (f.output / "GlpiPilot.exe").write_bytes(b"MZ application fixture")
            with self.assertRaisesRegex(ValueError, "unlisted"):
                pack.verify(f.output)
            pack.verify(f.output, application=True)
            (f.output / "wad/components/unknown").mkdir()
            (f.output / "wad/components/unknown/personal.txt").write_text("private")
            with self.assertRaisesRegex(ValueError, "unlisted"):
                pack.verify(f.output, application=True)

    def test_chat_weights_are_forbidden_even_outside_owned_subtrees_in_an_application(self):
        with fixture() as f:
            f.build()
            other = f.output / "wad/relais/models/qwen4.gguf"
            other.parent.mkdir(parents=True)
            other.write_bytes(b"GGUF not an embedding")
            with self.assertRaisesRegex(ValueError, "Chat weights"):
                pack.verify(f.output, application=True)

    def test_personal_database_is_not_copied_or_accepted(self):
        with fixture() as f:
            f.build()
            data = f.output / "wad/knowledge/memoire.sqlite"
            data.write_bytes(b"personal data")
            with self.assertRaisesRegex(ValueError, "unlisted"):
                pack.verify(f.output)

    def test_a_rewritten_manifest_cannot_approve_modified_bge_bytes(self):
        with fixture() as f:
            f.build()
            target = f.output / pack.BGE_MEMBER
            data = target.read_bytes()
            target.write_bytes(data[:-1] + b"!")
            amend(f.output, lambda value: next(row for row in value["files"] if row["path"] == pack.BGE_MEMBER).update(sha256=pack.file_hash(target)))
            with self.assertRaisesRegex(ValueError, "pinned contract"):
                pack.verify(f.output)

    def test_a_rewritten_manifest_cannot_approve_another_opencode_receipt(self):
        with fixture() as f:
            f.build()
            name = pack.OPENCODE_PREFIX + "recu.json"
            target = f.output / name
            receipt = json.loads(target.read_bytes())
            receipt["Version"] = "9.9.9"
            target.write_bytes(pack.canonical(receipt))
            amend(f.output, lambda value: next(row for row in value["files"] if row["path"] == name).update(bytes=target.stat().st_size, sha256=pack.file_hash(target)))
            with self.assertRaisesRegex(ValueError, "pinned contract"):
                pack.verify(f.output)

    def test_missing_license_cannot_be_hidden_by_removing_its_inventory_row(self):
        with fixture() as f:
            f.build()
            name = pack.OPENCODE_PREFIX + "LICENSE.txt"
            (f.output / name).unlink()
            amend(f.output, lambda value: value.update(files=[row for row in value["files"] if row["path"] != name]))
            with self.assertRaisesRegex(ValueError, "pinned contract"):
                pack.verify(f.output)

    def test_windows_qualification_and_completeness_cannot_be_forged_in_metadata(self):
        for field in ("complete", "kbzaWindowsQualified", "containsChatWeights", "containsUserData"):
            with self.subTest(field=field), fixture() as f:
                f.build()
                amend(f.output, lambda value: value.update({field: True}))
                with self.assertRaisesRegex(ValueError, "pinned contract"):
                    pack.verify(f.output)

    def test_linked_inputs_and_outputs_are_rejected(self):
        with fixture() as f:
            linked = f.root / "weights-link"
            linked.symlink_to(f.weights)
            with self.assertRaisesRegex(ValueError, "Linked"):
                pack.stage(f.output, bge=linked, opencode=f.archive)
            linked.unlink()
            linked.symlink_to(f.root, target_is_directory=True)
            with self.assertRaisesRegex(ValueError, "Linked"):
                pack.stage(linked / "new", bge=f.weights, opencode=f.archive)
            self.assertFalse(f.output.exists())

    def test_corrupt_executable_leaves_no_partial_staging_output(self):
        with fixture() as f:
            archive = f.root / "bad.zip"
            with zipfile.ZipFile(archive, "x") as output:
                output.writestr("opencode.exe", b"MZ" + b"x" * (len(f.executable) - 2))
            with mock.patch.object(pack, "OPENCODE_ARCHIVE_SHA256", pack.file_hash(archive)), mock.patch.object(pack, "OPENCODE_ARCHIVE_BYTES", archive.stat().st_size):
                with self.assertRaisesRegex(ValueError, "executable SHA256"):
                    pack.stage(f.output, bge=f.weights, opencode=archive)
            self.assertFalse(f.output.exists())
            self.assertFalse(any(path.name.startswith("knowledge-stage-") for path in f.root.iterdir()))

    def test_archive_duplicate_case_collision_and_symlink_are_refused(self):
        for variant in ("duplicate", "case", "symlink", "traversal"):
            with self.subTest(variant=variant), fixture() as f:
                f.build()
                archive = f.root / "bad.zip"
                if variant == "symlink":
                    entry = zipfile.ZipInfo("wad/knowledge/linked")
                    entry.create_system = 3
                    entry.external_attr = (stat.S_IFLNK | 0o777) << 16
                    extra = [(entry, "../../personal")]
                elif variant == "duplicate":
                    extra = [(pack.MANIFEST, b"duplicate")]
                elif variant == "case":
                    extra = [(pack.MANIFEST.upper(), b"case collision")]
                else:
                    extra = [("wad/knowledge/../../outside", b"traversal")]
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore", UserWarning)
                    archive_tree(f.output, archive, extra)
                with self.assertRaises(ValueError):
                    pack.verify(archive)

    def test_windows_unsafe_and_ambiguous_names_are_refused(self):
        for name in ("../x", "/x", "wad/./x", "wad//x", "wad/x:stream", "wad/CON.txt", "wad/NUL", "wad/a.", "wad/a ", "wad/a?", "wad\\x"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                pack.relative(name)

    def test_inventory_cannot_exceed_its_capacity_or_use_boolean_sizes(self):
        for length in (True, -1, pack.MAX_OWNED_BYTES + 1):
            with self.subTest(length=length):
                value = pack.describe(pack.base_inventory(), pack.kbza_view(None, None))
                value["files"][0]["bytes"] = length
                with self.assertRaises(ValueError):
                    pack.validate_manifest(pack.canonical(value))


if __name__ == "__main__":
    unittest.main()
