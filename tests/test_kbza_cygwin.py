"""Archive and supply-chain checks for the private runtime constructor."""
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tarfile
import tempfile
import threading
import unittest
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parents[1] / "build-tools/kbza_cygwin.py"
SPEC = importlib.util.spec_from_file_location("kbza_cygwin_fixture", SOURCE)
pack = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(pack)


def tar(path, entries):
    with tarfile.open(path, "w") as output:
        for name, content, kind in entries:
            member = tarfile.TarInfo(name)
            member.mode = 0o755 if name.endswith(".exe") else 0o644
            if kind == "file":
                member.size = len(content)
                output.addfile(member, io.BytesIO(content))
            else:
                member.type = {"link": tarfile.SYMTYPE, "hard": tarfile.LNKTYPE, "dir": tarfile.DIRTYPE}[kind]
                if kind != "dir":
                    member.linkname = content
                output.addfile(member)


class CygwinArchiveChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        self.tree = pack.RuntimeTree(self.root / "runtime")

    def tearDown(self):
        self.temporary.cleanup()

    def extract(self, entries, package=""):
        archive = self.root / "fixture.tar"
        tar(archive, entries)
        self.tree.extract(archive, package)

    def test_parent_and_absolute_file_paths_cannot_escape(self):
        for path in ("../outside", "/etc/passwd", "usr/../../outside", "bin/CON.exe"):
            with self.subTest(path=path), self.assertRaises(ValueError):
                self.extract([(path, b"untrusted", "file")])
        self.assertFalse((self.root / "outside").exists())

    def test_absolute_symlink_uses_only_private_tree(self):
        self.extract([("usr/bin/private-copy", "/etc/passwd", "link")])
        with self.assertRaisesRegex(ValueError, "Unresolved"):
            self.tree.materialize()
        self.assertFalse((self.tree.root / "bin/private-copy").exists())

    def test_verified_internal_links_become_independent_regular_files(self):
        self.extract([("usr/bin/tool.exe", b"MZ-fixture", "file"),
                      ("usr/bin/alias.exe", "tool.exe", "link"),
                      ("usr/libexec/tool.exe", "usr/bin/tool.exe", "hard")])
        self.tree.materialize()
        for name in ("bin/tool.exe", "bin/alias.exe", "usr/libexec/tool.exe"):
            path = self.tree.root / name
            self.assertFalse(path.is_symlink())
            self.assertEqual(path.stat().st_nlink, 1)
            self.assertEqual(path.read_bytes(), b"MZ-fixture")

    def test_directory_alias_waits_for_its_internal_link(self):
        self.extract([("usr/share/fixtures/a", b"verified", "file"),
                      ("usr/share/fixtures/b", "a", "link"),
                      ("etc/fixture-copy", "/usr/share/fixtures", "link")])
        self.tree.materialize()
        self.assertEqual((self.tree.root / "etc/fixture-copy/b").read_bytes(), b"verified")

    def test_cyclic_links_are_not_materialized(self):
        self.extract([("usr/bin/a", "b", "link"), ("usr/bin/b", "a", "link")])
        with self.assertRaisesRegex(ValueError, "cyclic"):
            self.tree.materialize()

    def test_case_collision_fails_but_audited_document_names_are_preserved(self):
        with self.assertRaisesRegex(ValueError, "case collision"):
            self.extract([("usr/share/Manual", b"A", "file"), ("usr/share/manual", b"B", "file")])
        self.extract([("usr/share/doc/grep/README", b"upper", "file"),
                      ("usr/share/doc/grep/readme", b"lower", "file"),
                      ("usr/share/man/man1/:.1.gz", b"manual", "file")])
        self.assertEqual((self.tree.root / "usr/share/doc/grep/README").read_bytes(), b"upper")
        self.assertEqual((self.tree.root / "usr/share/doc/grep/readme-lowercase.txt").read_bytes(), b"lower")
        self.assertEqual((self.tree.root / "usr/share/man/man1/colon-builtin.1.gz").read_bytes(), b"manual")

    def test_conflicting_binary_bytes_are_not_overwritten(self):
        self.extract([("usr/bin/tool.exe", b"first", "file")])
        with self.assertRaisesRegex(ValueError, "Conflicting"):
            self.extract([("usr/bin/tool.exe", b"different", "file")])
        self.assertEqual((self.tree.root / "bin/tool.exe").read_bytes(), b"first")

    def test_both_official_ssl_default_templates_are_preserved(self):
        name = "etc/defaults/etc/pki/tls/openssl.cnf"
        self.extract([(name, b"legacy template", "file")], "libssl1.1")
        self.extract([(name, b"current template", "file")], "libssl3")
        self.assertEqual((self.tree.root / name).read_bytes(), b"current template")
        self.assertEqual((self.tree.root / "usr/share/glpi-runtime/original-defaults/libssl1.1/openssl.cnf").read_bytes(), b"legacy template")

    def test_archive_requires_both_signed_index_and_pinned_hash(self):
        path = self.root / "payload"
        path.write_bytes(b"archive")
        row = {"path": "example.tar", "bytes": 7, "sha256": hashlib.sha256(b"archive").hexdigest(), "sha512": hashlib.sha512(b"archive").hexdigest()}
        self.assertEqual(pack.verify_archive(path, row), path)
        with self.assertRaisesRegex(ValueError, "mismatch"):
            pack.verify_archive(path, {**row, "sha512": "1" * 128})
        path.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "mismatch"):
            pack.verify_archive(path, row)

    def test_lock_dependency_and_source_closure_are_explicit(self):
        lock = pack.load_lock()
        self.assertEqual(len(lock["packages"]), 88)
        self.assertEqual(lock["packages"]["python312"]["version"], "3.12.12-1")
        self.assertEqual(lock["packages"]["cygwin"]["version"], "3.6.12-1")
        lock["packages"]["git"]["dependencies"].append("unresolved_dependency")
        changed = self.root / "bad-lock.json"
        changed.write_text(json.dumps(lock))
        with self.assertRaisesRegex(ValueError, "incomplete"):
            pack.load_lock(changed)

    def test_parallel_inputs_remain_bounded_and_report_only_verified_archives(self):
        cache = self.root / "cache"
        cache.mkdir()
        rows = {}
        for number in range(9):
            path = cache / (str(number) + ".tar")
            path.write_bytes(("synthetic-archive-" + str(number)).encode())
            rows[path.name] = {"path": path.name, "bytes": path.stat().st_size,
                               "sha256": pack.digest(path), "sha512": pack.digest(path, "sha512")}
        original = pack.archive_input
        barrier, guard = threading.Barrier(4), threading.Lock()
        active = peak = started = 0
        def observed(*args):
            nonlocal active, peak, started
            with guard:
                active += 1; started += 1; peak = max(peak, active); first_wave = started <= 4
            try:
                if first_wave:
                    barrier.wait(timeout=3)
                return original(*args)
            finally:
                with guard:
                    active -= 1
        reports = []
        lock = {"archives": rows, "mirrors": []}
        with patch.object(pack, "archive_input", side_effect=observed):
            paths = pack.archive_inputs(lock, cache, workers=4, progress=reports.append)
        self.assertEqual(peak, 4, "Independent verification must use at most four active workers.")
        self.assertEqual(set(paths), set(rows))
        self.assertEqual([row["completed"] for row in reports], list(range(1, 10)))
        self.assertEqual({row["path"] for row in reports}, set(rows))
        self.assertTrue(all(row["state"] == "verified" and row["total"] == 9 for row in reports))
        reports.clear()
        (cache / "0.tar").write_bytes(b"wrong bytes")
        with self.assertRaisesRegex(ValueError, "mismatch"):
            pack.archive_inputs(lock, cache, workers=4, progress=reports.append)
        self.assertNotIn("0.tar", [row["path"] for row in reports], "A failed hash must never receive verified progress.")
        for workers in (0, 5, True):
            with self.assertRaisesRegex(ValueError, "between 1 and 4"):
                pack.archive_inputs(lock, cache, workers=workers)

    def test_builder_cannot_publish_a_manifest_it_has_just_approved_itself(self):
        cache = self.root / "cache"
        cache.mkdir()
        archive = cache / "fixture.tar"
        entries = [(name, b"synthetic runtime fixture", "file") for name in pack.ROLES if name != "usr/share/glpi-runtime/SOURCES.txt"]
        tar(archive, entries)
        row = {"path": "fixture.tar", "bytes": archive.stat().st_size, "sha256": pack.digest(archive), "sha512": pack.digest(archive, "sha512")}
        fixture = {"archives": {"fixture.tar": row}, "packages": {"fixture": {"install": "fixture.tar", "source": "fixture.tar"}},
                   "mirrors": [], "runtimeManifestSha256": "1" * 64}
        output = self.root / "unapproved"
        with patch.object(pack, "load_lock", return_value=fixture), self.assertRaisesRegex(ValueError, "independently reviewed"):
            pack.build(output, cache)
        self.assertFalse(output.exists(), "No unreviewed runtime directory may be published.")


if __name__ == "__main__":
    unittest.main()
