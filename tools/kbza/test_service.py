"""The resident process: one start for many requests, and a journal that survives its death."""
from pathlib import Path
import shutil
import tempfile
import threading
import time
import unittest

import fixture
import glpi_bridge as bridge

OTHER = "2" * 64


class ResidentService(unittest.TestCase):
    def setUp(self):
        fixture.component()  # Python alone would also open a temporary folder to the administrators.
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)

    def service(self, home=None, pack=None):
        service = fixture.Service(home or self.temp.name, pack)
        self.addCleanup(lambda: service.process.poll() is None and (service.process.kill(), service.process.wait()))
        self.addCleanup(service.process.stdout.close)
        self.addCleanup(service.process.stdin.close)
        return service

    def test_one_process_answers_in_order_and_each_request_names_its_space(self):
        service = self.service()
        first = service.capture("c1", "La file du copieur de test est bloquée depuis l’étage.")
        self.assertTrue(first["ok"], first)
        self.assertEqual((first["id"], first["result"]["receipt"]["stored"]), (1, 2))
        self.assertTrue(service.capture("c2", "Un autre compte garde sa propre mémoire.", scope=OTHER)["ok"])
        self.assertEqual([row["id"] for row in service.result("glpi-conversations", {})["sessions"]], ["c1"])
        self.assertEqual([row["id"] for row in service.result("glpi-conversations", {}, scope=OTHER)["sessions"]], ["c2"])
        found = service.result("glpi-recall", {"query": "file du copieur"})
        self.assertEqual(found["sources"][0]["conversation"], "c1")
        service.ask("glpi-recall", {"query": "file du copieur"})
        self.assertEqual(service.callbacks.count(1), 2, "Callback numbers start again with each request")
        self.assertEqual(service.close(), 0)

    def test_a_refused_request_leaves_the_process_ready_for_the_next(self):
        service = self.service()
        for fields in ({"scope": "ailleurs"}, {"embeddings": "oui"}, {"extra": 1}):
            with self.subTest(fields=fields):
                self.assertFalse(service.ask("glpi-status", {}, **fields)["ok"])
        self.assertEqual(service.ask("hook-run", {})["error"], "external_capability_not_configured")
        self.assertEqual(service.result("glpi-status", {})["state"], "ready")

    def test_a_reply_out_of_step_ends_the_process_without_a_result(self):
        service = self.service()
        service.capture("c1", "Une phrase inventée pour cet essai de dialogue.")
        service.send("glpi-conversation-read", {"conversation": "c1"})
        self.assertEqual(service.wire.read()["kind"], "request")
        service.wire.write({"schema": bridge.SCHEMA, "id": 99, "ok": True, "result": []})
        self.assertEqual(service.process.stdout.read(), b"")
        self.assertEqual(service.process.wait(30), 2)

    def test_changed_sources_are_reported_to_the_first_request(self):
        pack = Path(self.temp.name) / "pack"
        shutil.copytree(fixture.component(), pack)
        with (pack / "upstream/client/rerank.py").open("ab") as stream:
            stream.write(b"\n")
        service = self.service(pack=pack)
        self.assertEqual(service.ask("glpi-status", {})["error"], "upstream_source_changed")
        self.assertEqual(service.process.wait(30), 2)

    def test_two_processes_never_lose_nor_mix_a_write(self):
        services, failures = [self.service(), self.service()], []

        def write(service, name):
            for turn in range(12):
                reply = service.capture(name, "Phrase numéro %d écrite par le processus %s." % (turn, name), "t%d" % turn)
                if not reply["ok"]:
                    failures.append(reply["error"])
        threads = [threading.Thread(target=write, args=(service, "p%d" % index)) for index, service in enumerate(services)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        self.assertEqual(failures, [])
        for name in ("p0", "p1"):
            page = services[0].result("glpi-conversation-read", {"conversation": name})
            self.assertEqual([row["sequence"] for row in page["messages"]], list(range(1, 25)))

    def test_a_process_killed_while_writing_leaves_whole_turns_only(self):
        confirmed = set()
        for attempt in range(8):
            service = self.service()
            for turn in range(3):
                self.assertTrue(service.capture("c%d" % attempt, "Phrase entière %d.%d." % (attempt, turn), "t%d" % turn)["ok"])
                confirmed.add((attempt, turn))
            service.send("glpi-capture", {"conversation": "c%d" % attempt, "turn": "last", "question": "Coupure %d. " % attempt + "x" * 100000,
                "answer": "y" * 100000, "model": "sans-modele", "sources": [], "learn": False})
            time.sleep(0.004 * attempt)
            service.process.kill()
            service.process.wait(30)
        service = self.service()
        for attempt in range(8):
            page = service.ask("glpi-conversation-read", {"conversation": "c%d" % attempt, "limit": 12})
            self.assertTrue(page["ok"], page)
            texts = [row["content"] for row in page["result"]["messages"] if row["role"] == "user"]
            self.assertEqual(texts[:3], ["Phrase entière %d.%d." % (attempt, turn) for turn in range(3)])
            self.assertEqual(len(page["result"]["messages"]) % 2, 0)
        # The same turn, sent again after the restart, is stored once.
        again = [service.capture("c0", "Phrase entière 0.0.", "t0") for _ in range(2)]
        self.assertEqual([reply["result"]["receipt"]["stored"] for reply in again], [0, 0])

    def test_accents_and_a_deep_folder_are_ordinary(self):
        home = Path(self.temp.name) / "Données d’été" / "Équipe « réseau »"
        home.mkdir(parents=True)
        self.addCleanup(shutil.rmtree, fixture.whole(home))
        service = self.service(home=home)
        self.assertTrue(service.capture("c1", "Le télécopieur de l’accueil n’imprime plus.")["ok"])
        self.assertEqual(service.result("glpi-conversation-search", {"query": "télécopieur"})["matches"][0]["conversation"], "c1")

    def test_a_first_start_knows_nothing(self):
        service = self.service()
        self.assertEqual(service.result("glpi-status", {})["journal"]["event_count"], 0)
        self.assertEqual(service.result("glpi-conversations", {})["sessions"], [])
        self.assertEqual(service.result("glpi-recall", {"query": "copieur imprimante réseau"})["sources"], [])


if __name__ == "__main__":
    unittest.main()
