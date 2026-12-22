"""The Windows layer against the real NTFS rights and locks; run by qualify.py only."""
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest

import fixture
import glpi_bridge as bridge

EVERYONE = "*S-1-1-0"


def icacls(*arguments):
    subprocess.run([os.path.join(os.environ["SystemRoot"], "System32", "icacls.exe"), *map(str, arguments)], check=True, capture_output=True)


class PrivateFolder(unittest.TestCase):
    def setUp(self):
        self.api = fixture.api()
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.home = Path(self.temp.name)

    def host(self):
        fixture._state["begin"]()
        return fixture.bridge.Bridge(bridge.GlpiAdapter(self.home, "1" * 64, None), self.api)

    def capture(self, host, turn="t1"):
        return host.capture({"conversation": "c1", "turn": turn, "question": "Une phrase inventée " + turn, "answer": "Réponse.",
                             "model": "sans-modele", "sources": [], "learn": False})

    def journal(self):
        return next(self.home.rglob("*.sqlite3"))

    def test_the_journal_belongs_to_this_account_alone(self):
        self.capture(self.host())
        files = [path for path in self.home.rglob("*") if path.is_file()]
        self.assertGreater(len(files), 1)
        for path in files:
            info = os.stat(path)
            self.assertEqual((stat.S_IMODE(info.st_mode), info.st_uid), (0o600, os.getuid()), path.name)

    def test_a_file_or_folder_opened_to_others_is_refused_then_accepted_again(self):
        self.capture(self.host())
        for path in (self.journal(), self.journal().parent, self.home):
            with self.subTest(path=path.name):
                icacls(path, "/grant", EVERYONE + ":R")
                with self.assertRaisesRegex(Exception, "not_private|not_trusted"):
                    self.host().journal.status()
                icacls(path, "/remove", EVERYONE)
                self.assertEqual(self.host().journal.status()["event_count"], 2)

    def test_a_denial_or_another_owner_is_not_interpreted(self):
        self.capture(self.host())
        icacls(self.journal(), "/deny", EVERYONE + ":(WD)")
        with self.assertRaisesRegex(Exception, "not_private|not_trusted"):
            self.host().journal.status()
        icacls(self.journal(), "/remove:d", EVERYONE)
        icacls(self.journal(), "/setowner", "*S-1-5-32-544")
        with self.assertRaisesRegex(Exception, "not_private|not_trusted"):
            self.host().journal.status()

    def test_a_junction_or_a_symbolic_link_never_replaces_a_private_folder(self):
        self.capture(self.host())
        folder = self.journal().parent
        moved = self.home / "ailleurs"
        os.rename(folder, moved)
        for option in ("/J", "/D"):
            with self.subTest(option=option):
                subprocess.run(["cmd", "/d", "/c", "mklink", option, str(folder), str(moved)], check=True, capture_output=True)
                with self.assertRaises(Exception):
                    self.host().journal.read("c1")
                with self.assertRaises(Exception):
                    self.capture(self.host(), "t2")
                os.rmdir(folder)
        os.rename(moved, folder)
        self.assertEqual(len(self.host().journal.read("c1")["events"]), 2)

    def test_a_swapped_directory_and_alternate_names_are_refused(self):
        folder = self.home / "dossier"
        folder.mkdir()
        descriptor = os.open(folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            for name in ("a\\b", "a/b", "..", "", "a:flux"):
                with self.subTest(name=name), self.assertRaises(OSError):
                    os.open(name, os.O_RDWR | os.O_CREAT, 0o600, dir_fd=descriptor)
            os.rename(folder, self.home / "ancien")
            folder.mkdir()
            with self.assertRaises(OSError):
                os.open("x", os.O_RDWR | os.O_CREAT, 0o600, dir_fd=descriptor)
        finally:
            os.close(descriptor)

    def test_locks_are_shared_or_exclusive_between_processes(self):
        import fcntl
        path = self.home / "verrou"
        path.write_bytes(b"contenu")
        code = ("import sys; sys.path.append(sys.argv[1]); import windows_layer as w, os; s=w.WindowsSystem(sys.argv[2]); w.install(s)\n"
                "import fcntl; f=os.open(sys.argv[3],os.O_RDWR); fcntl.flock(f,int(sys.argv[4])); print('tenu',flush=True); sys.stdin.read()")
        for held, wanted, allowed in ((fcntl.LOCK_EX, fcntl.LOCK_SH, False), (fcntl.LOCK_SH, fcntl.LOCK_EX, False), (fcntl.LOCK_SH, fcntl.LOCK_SH, True)):
            with self.subTest(held=held, wanted=wanted), subprocess.Popen([sys.executable, "-I", "-B", "-c", code, str(fixture.component()), str(self.home),
                    str(path), str(held)], stdin=subprocess.PIPE, stdout=subprocess.PIPE) as other:
                self.assertEqual(other.stdout.readline().strip(), b"tenu")
                descriptor = os.open(path, os.O_RDWR)
                try:
                    if allowed:
                        fcntl.flock(descriptor, wanted | fcntl.LOCK_NB)
                    else:
                        with self.assertRaises(BlockingIOError):
                            fcntl.flock(descriptor, wanted | fcntl.LOCK_NB)
                    self.assertEqual(path.read_bytes(), b"contenu")  # A lock never prevents reading the content.
                    other.kill()
                    other.wait()
                    fcntl.flock(descriptor, wanted)  # Windows frees the lock of a dead process.
                finally:
                    os.close(descriptor)

    def test_a_folder_deeper_than_the_windows_limit_works_with_accents(self):
        # The application names its folder this way: the limit of 259 characters is a setting of each computer.
        self.home = Path("\\\\?\\" + os.path.realpath(self.home)) / ("Données « réseau » " + "é" * 180)
        self.home.mkdir()
        self.addCleanup(shutil.rmtree, self.home)
        self.capture(self.host())
        self.host().operate({"action": "recovery-backup", "arguments": {"operation_id": "chemin"}})
        self.assertGreater(max(len(str(path)) for path in self.home.rglob("*")), 300)
        found = self.host().operate({"action": "glpi-conversation-search", "arguments": {"query": "phrase inventée"}})
        self.assertEqual(found["matches"][0]["conversation"], "c1")

    def test_the_program_depends_on_its_own_folder_only(self):
        output = subprocess.run([sys.executable, "-I", "-B", "-c", "import sys, sqlite3, ctypes, json; print(json.dumps([sys.path, sys.prefix]))"],
                                capture_output=True, check=True, env={"SystemRoot": os.environ["SystemRoot"], "PYTHONPATH": str(self.home)}).stdout
        import json
        paths, prefix = json.loads(output)
        self.assertEqual(Path(prefix), Path(sys.executable).parent)
        self.assertTrue(all(Path(path).is_relative_to(prefix) for path in paths), paths)
        for name in ("socket", "ssl", "asyncio"):
            with self.subTest(name=name), self.assertRaises(ImportError):
                __import__(name)


if __name__ == "__main__":
    unittest.main()
