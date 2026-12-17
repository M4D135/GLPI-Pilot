"""Synthetic host-conformance checks against the pinned real KBZA source pack.

Run with GLPI_KBZA_SOURCE pointing to a prepared source-only pack. No real
conversation, model weights, user home or network connection is used.
"""
import base64
from contextlib import contextmanager
import io
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

import glpi_bridge as bridge
import prepare


class BridgeProtocol(unittest.TestCase):
    def test_wire_rejects_ambiguous_values_and_unterminated_frames(self):
        for raw in (b'{"id":1,"id":2}\n', b'{"value":{"ok":true,"ok":true}}\n',
                    b'{"score":NaN}\n', b'{"score":1e999}\n', b'{"text":"\xff"}\n', b'{}'):
            with self.subTest(raw=raw), self.assertRaises(ValueError):
                bridge.Wire(io.BytesIO(raw), io.BytesIO()).read()

    def test_wire_never_accepts_a_boolean_as_the_first_callback_id(self):
        data = {"id": True, "ok": True, "schema": bridge.SCHEMA, "result": []}
        wire = bridge.Wire(io.BytesIO((json.dumps(data) + "\n").encode()), io.BytesIO())
        with self.assertRaisesRegex(ValueError, "host_callback_unconfirmed"):
            wire.request("visible", {})

    def test_long_excerpt_is_exact_and_covers_distinct_query_terms_or_aliases(self):
        clue = "incident VPN 11081 détecté"
        full = "VPN " * 920 + clue + " suite" * 800
        excerpt = bridge._matched_excerpt(full, "vpn incident 11081")
        self.assertIn(excerpt, full)
        self.assertIn(clue, excerpt)
        self.assertLessEqual(len(excerpt), 2400)
        self.assertIn(clue, bridge._matched_excerpt(full, "panne", ["détecté"]))
        self.assertEqual(full[:2400], bridge._matched_excerpt(full, "absent"))
        self.assertEqual(clue, bridge._matched_excerpt(clue, "vpn"))


class ProcessInitialization(unittest.TestCase):
    def test_real_sqlite_api_selects_existing_unix_vfs_before_first_connection(self):
        script = """import ctypes, os, pathlib, sqlite3, sys, _sqlite3
sys.path.insert(0, sys.argv[1])
import glpi_bridge as bridge
os.umask(0o022)
bridge.prepare_process()
assert os.umask(0o077) == 0o077
library = ctypes.CDLL('/bin/cygsqlite3-0.dll' if sys.platform == 'cygwin' else _sqlite3.__file__)
bridge._select_sqlite_posix_vfs(library)
assert library.sqlite3_vfs_find(None) == library.sqlite3_vfs_find(b'unix')
path = pathlib.Path(sys.argv[2]) / 'transaction.sqlite3'
fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
os.close(fd)
connection = sqlite3.connect(path.as_uri() + '?mode=rw', uri=True, isolation_level=None)
try:
 connection.execute('PRAGMA journal_mode=DELETE')
 connection.execute('BEGIN IMMEDIATE')
 connection.execute('CREATE TABLE synthetic(value TEXT)')
 rollback = path.with_name(path.name + '-journal').stat()
 assert rollback.st_mode & 0o777 == 0o600
 assert rollback.st_uid == os.getuid() and rollback.st_nlink == 1
 connection.rollback()
finally:
 connection.close()
print('unix_private_transaction_verified')
"""
        with tempfile.TemporaryDirectory() as home:
            result = subprocess.run([sys.executable, "-I", "-B", "-c", script,
                                     str(Path(bridge.__file__).resolve().parent), home],
                                    capture_output=True, text=True, timeout=30, check=False)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), "unix_private_transaction_verified")

    def test_vfs_initialization_refuses_failed_or_missing_native_contract(self):
        import ctypes
        pointer = 2 ** 48 + 23  # Pointer width must survive the 64-bit FFI.
        for initialized, found, registered, expected in (
                (7, [], 0, "sqlite_initialization_failed"),
                (0, [None], 0, "sqlite_posix_vfs_unavailable"),
                (0, [pointer], 1, "sqlite_posix_vfs_not_selected"),
                (0, [pointer, pointer + 1], 0, "sqlite_posix_vfs_not_selected"),
                (0, [pointer, pointer], 0, None)):
            with self.subTest(expected=expected, found=found):
                library = SimpleNamespace(sqlite3_initialize=Mock(return_value=initialized),
                    sqlite3_vfs_find=Mock(side_effect=found), sqlite3_vfs_register=Mock(return_value=registered))
                if expected:
                    with self.assertRaisesRegex(ValueError, '^' + expected + '$'):
                        bridge._select_sqlite_posix_vfs(library)
                else:
                    bridge._select_sqlite_posix_vfs(library)
                    library.sqlite3_vfs_register.assert_called_once_with(pointer, 1)
                self.assertIs(library.sqlite3_vfs_find.restype, ctypes.c_void_p)
                self.assertEqual(library.sqlite3_vfs_register.argtypes, [ctypes.c_void_p, ctypes.c_int])


class Wire:
    def __init__(self):
        self.calls = []
        self.visible = True
        self.source_allowed = lambda source: True
        self.visibility_candidates = []
        self.rerank = None  # a host that does not announce a reranker is never asked for a score
        self.rerank_requests = []

    def request(self, action, args):
        self.calls.append(action)
        if action == "rerank" and self.rerank is not None:
            self.rerank_requests.append(json.loads(bridge.canonical(args)))
            return self.rerank(args)
        if action == "visible":
            self.visibility_candidates.extend(json.loads(bridge.canonical(args["candidates"])))
            return [row["id"] for row in args["candidates"]
                    if self.visible and all(self.source_allowed(source) for source in row["sources"])]
        if action == "embed":
            result = []
            for value in args["texts"]:
                # This verifies the actual vector storage/protocol, not BGE's
                # semantic quality. The frozen two-topic encoder is explicit.
                vector = bytearray(1024)
                topic = 0 if any(word in value.casefold() for word in ("papier", "imprimante", "copieur")) else 1
                vector[topic] = 127
                result.append(base64.b64encode(vector).decode("ascii"))
            return {"profile": bridge.VECTOR_PROFILE, "vectors": result}
        raise AssertionError("Unexpected external callback: " + action)


class HostConformance(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = os.environ.get("GLPI_KBZA_SOURCE")
        if not root:
            raise RuntimeError("GLPI_KBZA_SOURCE is required; do not report skipped KBZA checks as passing.")
        cls.pack = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.pack.cleanup)
        prepared = Path(cls.pack.name) / "component"
        prepare.build(root, prepared)
        cls.api = bridge.load_upstream(prepared / "upstream")
        if sys.platform == "cygwin":
            # Observe a refused guard before its connection removes rollback
            # files. The original guard is always called and rethrown intact;
            # no source file, permission, accepted condition or value changes.
            from kbza_core import conversation_journal
            original_files = conversation_journal.Journal._files
            def observed_files(journal, directory):
                try:
                    return original_files(journal, directory)
                except conversation_journal.JournalError as error:
                    if str(error) == "journal_storage_not_private":
                        receipt = {"schema": "glpi-kbza-storage-guard-diagnostic/1", "refused": True, "files": {}}
                        for role, suffix in (("database", ""), ("rollback", "-journal")):
                            try:
                                info = os.stat(conversation_journal.DATABASE_NAME + suffix, dir_fd=directory, follow_symlinks=False)
                                receipt["files"][role] = {"regular": stat.S_ISREG(info.st_mode), "mode": format(stat.S_IMODE(info.st_mode), "04o"),
                                                          "ownerMatches": info.st_uid == os.getuid(), "links": info.st_nlink}
                            except OSError as diagnostic:
                                receipt["files"][role] = {"reason": type(diagnostic).__name__, "errno": diagnostic.errno}
                        try:
                            print(json.dumps(receipt, sort_keys=True), file=sys.stderr, flush=True)
                        except (OSError, ValueError):
                            pass  # Diagnostic failure never replaces the guard refusal.
                    raise
            guard = patch.object(conversation_journal.Journal, "_files", observed_files)
            guard.start()
            cls.addClassCleanup(guard.stop)
            original_error_code = conversation_journal._error_code
            def observed_error_code(error):
                # Preserve the original refusal; SQLite's numeric/name codes
                # identify the primitive without logging its private message.
                code = getattr(error, "sqlite_errorcode", None)
                name = getattr(error, "sqlite_errorname", None)
                receipt = {"schema": "glpi-kbza-sqlite-diagnostic/1", "refused": True,
                    "code": code if type(code) is int else None,
                    "name": name if type(name) is str and re.fullmatch(r"SQLITE_[A-Z0-9_]{1,80}", name) else None}
                try:
                    print(json.dumps(receipt, sort_keys=True), file=sys.stderr, flush=True)
                except (OSError, ValueError):
                    pass
                return original_error_code(error)
            errors = patch.object(conversation_journal, "_error_code", observed_error_code)
            errors.start()
            cls.addClassCleanup(errors.stop)

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.wire = Wire()
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire)
        self.host = bridge.Bridge(self.adapter, self.api)

    def capture(self, question="Je préfère lire les journaux du serveur avant de redémarrer les services.",
                answer="Consultez les journaux puis vérifiez le résultat.", **changes):
        payload = dict(conversation="c1", turn="t1", question=question, answer=answer,
                       model="sans-modele", sources=[])
        payload.update(changes)
        return self.host.capture(payload)

    def test_production_entry_initializes_before_real_journal_capture(self):
        prepared = Path(self.pack.name) / "component"
        request = {"action": "glpi-capture", "arguments": {"conversation": "entry-check", "turn": "t1",
            "question": "La file du copieur de test est bloquée.", "answer": "Observation synthétique conservée.",
            "model": "sans-modele", "sources": [], "learn": False}}
        # exec starts a fresh interpreter: neither a prior VFS selection nor
        # the parent test's private umask can make this production entry pass.
        launcher = "import os,sys; os.umask(0o022); os.execv(sys.executable,[sys.executable,'-I','-B']+sys.argv[1:])"
        result = subprocess.run([sys.executable, "-I", "-B", "-c", launcher, str(prepared / "glpi_bridge.py"),
            "--upstream", str(prepared / "upstream"), "--home", self.temp.name, "--scope", "1" * 64],
            input=json.dumps(request) + "\n", capture_output=True, text=True, timeout=30, check=False)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        receipt = json.loads(result.stdout)
        self.assertTrue(receipt["ok"])
        self.assertEqual(receipt["result"]["receipt"]["stored"], 2)
        self.assertEqual(receipt["result"]["learning"]["state"], "off")
        events = self.host.journal.read("entry-check")["events"]
        self.assertEqual([item["content"] for item in events], [request["arguments"]["question"], request["arguments"]["answer"]])

    def test_exact_conversation_and_topic_survive_reopening_without_llm(self):
        result = self.capture()
        self.assertEqual(result["receipt"]["stored"], 2)
        reopened = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire), self.api)
        packet = reopened.recall({"query": "journaux du serveur"})
        self.assertEqual({row.get("role") for row in packet["sources"] if row["record_type"] == "event"}, {"user", "assistant"})
        self.assertTrue(all(row["sha256"] and row["revision"] for row in packet["sources"]))
        self.assertEqual(packet["truth"], "not_assessed")
        self.assertNotIn("embed", self.wire.calls)
        self.assertEqual(reopened.status()["learning"]["proposals"], 1)
        natural = reopened.conversation_search({"query": "Tu te souviens de ce qu’on avait dit sur les journaux du serveur ?"})
        self.assertTrue(any("journaux du serveur" in item["excerpt"] for item in natural["matches"]))
        self.assertEqual(natural["backend"], "lexical")
        self.assertFalse(natural["vectorComparison"])

    def test_assistant_claim_never_becomes_a_learned_fact(self):
        self.capture(question="Pourquoi la connexion réseau ne répond plus ?",
                     answer="Nous avons décidé que le composant Imaginaire corrige définitivement cette panne.")
        self.assertEqual(self.host.status()["learning"]["proposals"], 0)
        page = self.host.journal.read("c1")
        self.assertEqual(page["events"][1]["role"], "assistant")

    def test_native_turn_retry_is_idempotent_and_conflicting_replay_refused(self):
        self.capture()
        again = self.capture()
        self.assertEqual(again["receipt"]["duplicates"], 2)
        self.assertEqual(self.host.journal.status()["event_count"], 2)
        with self.assertRaisesRegex(ValueError, "event_id_conflict"):
            self.capture(answer="Une autre réponse ne remplace jamais silencieusement l’original.")
        self.assertEqual(self.host.journal.status()["event_count"], 2)

    def test_secret_filter_redacts_before_identifier_and_storage(self):
        synthetic = "ghp_" + "synthetic1" * 5
        result = self.capture(question="Le jeton de test est " + synthetic + ".", answer="Je ne conserve aucun secret de connexion.")
        self.assertTrue(result["redactions"])
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(synthetic.encode(), path.read_bytes())

    def test_technical_user_identity_and_installation_spaces_are_disjoint(self):
        self.capture()
        for opaque_scope in ("2" * 64, "3" * 64, "4" * 64):
            other = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, opaque_scope, self.wire), self.api)
            self.assertEqual(other.journal.status()["event_count"], 0)
            self.assertEqual(other.recall({"query": "journaux du serveur"})["sources"], [])

    def test_host_revocation_withholds_both_event_and_derived_proposal(self):
        self.capture(sources=[{"key": "ticket:fixture", "ticket": "fixture|Ticket|7", "document": ""}])
        self.wire.visible = False
        packet = self.host.recall({"query": "journaux du serveur"})
        self.assertEqual(packet["sources"], [])
        self.assertGreater(packet["withheld"], 0)

    @staticmethod
    def help_source(marker="AIDEJOURNAL"):
        passage = "Relisez les journaux du serveur " + marker + " avant de décider d’un redémarrage."
        receipt = {"schema": "glpi-help-receipt/1", "kind": "faq", "installation": "fixture",
            "owner": "a" * 64, "source": "https://glpi.example.invalid/front/helpdesk.faq.php?id=7",
            "title": "Aide synthétique " + marker, "query": "journaux du serveur", "passage": passage,
            "sha256": bridge.digest(passage)}
        return {"key": "help:fixture", "ticket": "", "document": "", "conversation": "", "help": bridge.canonical(receipt)}

    def assert_no_private_help(self, value):
        pending = [value]
        while pending:
            item = pending.pop()
            if type(item) is dict:
                self.assertNotIn("help", item)
                pending.extend(item.values())
            elif type(item) is list:
                pending.extend(item)

    def test_help_receipts_keep_legacy_shapes_bounds_and_retry_integrity(self):
        old = {"key": "ticket:fixture", "ticket": "fixture|Ticket|7", "document": ""}
        for index, source in enumerate((old, {**old, "conversation": ""}, {**old, "help": ""}, {**old, "help": "x" * 3000})):
            self.capture(conversation="legacy-" + str(index), sources=[source], learn=False)
        for invalid in (None, 7, {}, "x" * 3001, "a\0b"):
            with self.subTest(invalid_type=type(invalid).__name__):
                with self.assertRaisesRegex(ValueError, "invalid_capture_source"):
                    self.capture(conversation="invalid", sources=[{**old, "help": invalid}])
        for invalid in ({"key": "help:fixture", "help": "receipt"}, {**old, "unexpected": "field"}):
            with self.assertRaisesRegex(ValueError, "invalid_capture_source"):
                self.capture(conversation="invalid", sources=[invalid])
        source = self.help_source()
        self.capture(sources=[source])
        self.assertEqual(self.capture(sources=[source])["receipt"]["duplicates"], 2)
        with self.assertRaisesRegex(ValueError, "glpi_source_receipt_changed"):
            self.capture(sources=[{**source, "help": self.help_source("MODIFIE")["help"]}])
        event = self.host.journal.read("c1")["events"][0]
        record = self.host.journal.read_record("event", event["event_id"])
        self.assertEqual(self.host._sources_of(record), [source])

    def test_help_source_secrets_refuse_capture_before_any_durable_write(self):
        from kbza_core.secret_filter import has_secret
        synthetic = "ghp_" + "synthetic1" * 5
        announced = "mot de passe : Synthese927!"
        self.assertTrue(has_secret(synthetic) and has_secret(announced))
        self.capture()
        def files():
            return {str(path.relative_to(self.temp.name)): path.read_bytes()
                    for path in Path(self.temp.name).rglob("*") if path.is_file()}
        before = files()
        source = self.help_source()
        receipt = json.loads(source["help"])
        cases = []
        for field, secret in (("passage", synthetic), ("query", announced)):
            changed = {**receipt, field: secret}
            changed["sha256"] = bridge.digest(changed["passage"])
            cases.append(bridge.canonical(changed))
        # Encoded JSON may hide a recognized token from a raw-text-only scan.
        cases.append(cases[0].replace(synthetic, "".join("\\u%04x" % ord(character) for character in synthetic)))
        cases.append(synthetic)  # No trusted schema is assumed by the bridge.
        for index, encoded in enumerate(cases):
            with self.subTest(case=index):
                with self.assertRaisesRegex(ValueError, "^capture_source_contains_secret$"):
                    self.capture(conversation="refused-help", turn="t" + str(index), sources=[{**source, "help": encoded}])
                self.assertEqual(files(), before, "A refused source must not write events, receipts, proposals or projections.")
        self.assertEqual(self.host.journal.status()["event_count"], 2)
        for value in files().values():
            self.assertNotIn(synthetic.encode(), value)
            self.assertNotIn(announced.encode(), value)

    def test_help_rights_revalidate_proposals_consolidations_and_cited_conversations(self):
        source = self.help_source()
        current = {"receipt": source["help"]}
        self.wire.source_allowed = lambda row: not row["key"].startswith("help:") or row.get("help") == current["receipt"]
        self.capture(sources=[source])
        draft = self.draft()
        self.apply_draft(draft)
        found = self.host.conversation_search({"query": "journaux du serveur"})
        row = next(row for row in found["matches"] if row["role"] == "user")
        parent = {"conversation": row["conversation"], "id": row["message"], "revision": row["reference"]["revision"],
            "sha256": row["reference"]["sha256"], "graph": row["revisionGraph"]}
        self.capture(conversation="derived-help", turn="derived", question="Retrouvons la proposition sur les journaux.",
            answer="Le passage cité disait : " + row["excerpt"], learn=False,
            sources=[{"key": "conversation:" + row["message"], "ticket": "", "document": "", "conversation": bridge.canonical(parent)}])
        public = [found, self.host.recall({"query": "journaux du serveur"}),
            self.host.conversation_read({"conversation": "c1"}), self.host.conversation_read({"conversation": "derived-help"}),
            self.host.conversation_window({"event": row["message"]})]
        for action, args, field in (("learn-review", {}, "items"), ("memory-views", {"view": "preference"}, "cards"),
                                    ("consolidation-status", {"plan_id": draft["plan"]["id"]}, "plans")):
            result = self.host.operate({"action": action, "arguments": args})
            self.assertTrue(result[field])
            public.append(result)
        self.assert_no_private_help(public)
        self.assertTrue(self.host.conversation_current({"references": [parent]})["current"])
        derived = self.host.journal.read("derived-help")["events"][1]["event_id"]
        self.assertTrue(any(row["id"] == derived and source in row["sources"] for row in self.wire.visibility_candidates))
        learning = self.host.operate({"action": "learn-review", "arguments": {}})["items"]
        self.assertTrue(any(source in row["sources"] for row in self.wire.visibility_candidates if row["id"] in {item["id"] for item in learning}))
        current["receipt"] = "withdrawn-or-republished"
        self.assertEqual(self.host.recall({"query": "journaux du serveur"})["sources"], [])
        self.assertEqual(self.host.conversation_search({"query": "journaux du serveur"})["matches"], [])
        self.assertFalse(self.host.conversation_current({"references": [parent]})["current"])
        for conversation in ("c1", "derived-help"):
            self.assertTrue(all(row["withheld"] and not row["content"] for row in self.host.conversation_read({"conversation": conversation})["messages"]))
        for action, args, field in (("learn-review", {}, "items"), ("memory-views", {"view": "preference"}, "cards"),
                                    ("consolidation-status", {"plan_id": draft["plan"]["id"]}, "plans")):
            self.assertEqual(self.host.operate({"action": action, "arguments": args})[field], [])
        with self.assertRaisesRegex(ValueError, "conversation_capture_source_changed"):
            self.capture(conversation="refused-copy", sources=[{"key": "conversation:" + parent["id"], "ticket": "", "document": "", "conversation": bridge.canonical(parent)}])

    def test_help_correction_preserves_receipt_and_invalidates_existing_copies(self):
        source = self.help_source()
        self.capture(question="Le serveur de test se nomme ALPHA.", sources=[source])
        row = self.host.conversation_search({"query": "serveur ALPHA"})["matches"][0]
        parent = {"conversation": row["conversation"], "id": row["message"], "revision": row["reference"]["revision"],
            "sha256": row["reference"]["sha256"], "graph": row["revisionGraph"]}
        self.capture(conversation="copy-help", turn="copied", question="Rappel du nom déclaré.", answer=row["excerpt"], learn=False,
            sources=[{"key": "conversation:" + row["message"], "ticket": "", "document": "", "conversation": bridge.canonical(parent)}])
        self.host.correct({"id": "help-correction", "target": {"record_type": "event", **{key: parent[key] for key in ("id", "revision", "sha256")}},
            "text": "Le nom exact déclaré est BETA et remplace ALPHA."})
        self.assertFalse(self.host.conversation_current({"references": [parent]})["current"])
        self.assertTrue(all(row["withheld"] for row in self.host.conversation_read({"conversation": "copy-help"})["messages"]))
        window = self.host.conversation_window({"event": parent["id"]})
        self.assertTrue(any(row["correctionNotice"] for row in window["matches"]))
        corrected = next(row for row in window["matches"] if row["excerpt"].startswith("Le nom exact déclaré est BETA"))
        record = self.host.journal.read_record("event", corrected["message"])
        self.assertEqual(self.host._sources_of(record), [source])
        self.assert_no_private_help(window)

    def test_help_forgetting_removes_private_receipts_and_dependent_copies(self):
        marker = "HELPMEMORYERASURE"
        source = self.help_source(marker)
        self.capture(question="Je préfère lire les journaux " + marker + " avant un essai.", sources=[source])
        row = self.host.conversation_search({"query": marker})["matches"][0]
        parent = {"conversation": row["conversation"], "id": row["message"], "revision": row["reference"]["revision"],
            "sha256": row["reference"]["sha256"], "graph": row["revisionGraph"]}
        self.capture(conversation="forgotten-help-copy", turn="copied", question="Rappel de la proposition.", answer=row["excerpt"], learn=False,
            sources=[{"key": "conversation:" + row["message"], "ticket": "", "document": "", "conversation": bridge.canonical(parent)}])
        self.host.operate({"action": "recovery-backup", "arguments": {"operation_id": "help-before-forget"}})
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertTrue(result["deleted"] and result["nativePurged"])
        self.assertFalse(self.host.conversation_current({"references": [parent]})["current"])
        self.assertEqual(self.host.conversation_search({"query": marker})["matches"], [])
        self.assertTrue(all(row["withheld"] for row in self.host.conversation_read({"conversation": "forgotten-help-copy"})["messages"]))
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(marker.encode(), path.read_bytes())

    def test_revocation_hides_canonical_review_cards_plans_and_raw_read_alias(self):
        self.capture(sources=[{"key": "d1", "ticket": "", "document": "fixture|hash|passage|hash"}])
        draft = self.draft()
        self.apply_draft(draft)
        self.wire.visible = False
        for action, args, field in (("learn-review", {}, "items"), ("memory-views", {"view": "preference"}, "cards"),
                                    ("consolidation-status", {"plan_id": draft["plan"]["id"]}, "plans")):
            result = self.host.operate({"action": action, "arguments": args})
            self.assertEqual(result[field], [])
            self.assertGreater(result["withheld"], 0)
        with self.assertRaisesRegex(ValueError, "conversation_source_unavailable"):
            self.host.operate({"action": "read", "arguments": {"session_id": "c1"}})

    def test_real_kbza_segmented_vectors_recall_without_chat_model(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        kept = self.capture(question="Le papier reste coincé dans la file et ne sort plus.", answer="Vérifiez la file en attente.")
        self.assertEqual(kept["projection"]["state"], "pending")
        self.assertNotIn("embed", self.wire.calls)  # capture does not wait for inference
        projection = self.host.operate({"action": "engine-run", "arguments": {"operation_id": "projection-1"}})
        self.assertEqual(projection["state"], "complete")
        result = self.host.recall({"query": "imprimante bloquée"})
        self.assertEqual(result["backend"], "local_native")
        self.assertTrue(result["vectorComparison"])
        self.assertTrue(result["comparedIds"])
        self.assertTrue(any("papier" in row["text"] for row in result["sources"]))
        self.assertIn("embed", self.wire.calls)
        status = self.host.status()["engine"]["native_status"]
        self.assertGreater(status["stored_vectors"], 0)
        self.assertEqual(status["model_revision"], bridge.VECTOR_PROFILE)

    def test_host_reranker_orders_the_recalled_passages_and_any_refusal_keeps_the_fusion_order(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True, rerank=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        told = {"c1": "Le papier reste coincé dans le bac de l’imprimante du service comptable.",
                "c2": "L’imprimante réseau ne répond plus depuis la mise à jour du pilote.",
                "c3": "Le copieur de l’accueil imprime des pages blanches."}
        for conversation, question in told.items():
            self.capture(conversation=conversation, question=question, answer="Observation conservée.")
        self.assertEqual(self.host.operate({"action": "engine-run", "arguments": {"operation_id": "projection-rerank"}})["state"], "complete")
        self.assertTrue(self.host.status()["capabilities"]["rerank"])
        # The score is the host's alone: this frozen one prefers a single word, and verifies the protocol, not a real model.
        def prefer(word):
            return lambda args: {"profile": bridge.RERANK_PROFILE, "scores": [5.0 if word in value else -5.0 for value in args["texts"]]}
        query = "imprimante bloquée"
        self.wire.rerank = prefer("pilote")
        first = self.host.recall({"query": query})
        self.assertEqual(first["rerank"], "applied")
        self.assertIn("pilote", first["sources"][0]["text"])
        asked = self.wire.rerank_requests[-1]
        self.assertEqual((asked["profile"], asked["query"]), (bridge.RERANK_PROFILE, query))
        self.assertGreaterEqual(len(asked["texts"]), 2)
        self.wire.rerank = prefer("pages blanches")
        self.assertIn("pages blanches", self.host.recall({"query": query})["sources"][0]["text"])
        # Without a confirmed score KBZA answers exactly as it does for a host that has no reranker, and says so.
        plain = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True), self.api)
        fusion = [row["id"] for row in plain.recall({"query": query})["sources"]]
        self.assertTrue(fusion)
        def refused(args):
            raise ValueError("host_callback_unconfirmed")
        for reply in (refused, lambda args: {"profile": "another-model/1", "scores": [0.0] * len(args["texts"])},
                      lambda args: {"profile": bridge.RERANK_PROFILE, "scores": [1.0]},
                      lambda args: {"profile": bridge.RERANK_PROFILE, "scores": [float("nan")] * len(args["texts"])},
                      lambda args: {"profile": bridge.RERANK_PROFILE, "scores": [10**400] * len(args["texts"])},
                      lambda args: {"profile": bridge.RERANK_PROFILE, "scores": [True] * len(args["texts"])}):
            self.wire.rerank = reply
            kept = self.host.recall({"query": query})
            self.assertEqual(kept["rerank"], "failed")
            self.assertIn("conversation_rerank_unconfirmed; fusion_order", kept["warnings"])
            self.assertEqual([row["id"] for row in kept["sources"]], fusion)

    def test_without_an_announced_reranker_no_score_is_ever_requested(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        self.capture(question="Le papier reste coincé dans la file et ne sort plus.", answer="Vérifiez la file en attente.")
        self.host.operate({"action": "engine-run", "arguments": {"operation_id": "projection-plain"}})
        self.wire.rerank = lambda args: self.fail("A host without a reranker was asked for a score.")
        result = self.host.recall({"query": "imprimante bloquée"})
        self.assertEqual(result["rerank"], "disabled")
        self.assertTrue(result["sources"])
        self.assertNotIn("rerank", self.wire.calls)
        self.assertFalse(self.host.status()["capabilities"]["rerank"])

    def test_forget_removes_original_title_learning_and_native_vectors(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        exact = "Je préfère lire les journaux ZEBRAFIXTURE avant de redémarrer les services."
        self.capture(question=exact, answer="Proposition temporaire.")
        self.host.operate({"action": "engine-run", "arguments": {"operation_id": "projection-1"}})
        event = self.host.journal.read("c1")["events"][0]
        payload = {"id": "forget-1", "targets": [{"record_type": "event", "id": event["event_id"]}],
                   "mode": "record", "reason": "Essai synthétique d’oubli explicite", "actor": "test"}
        plan = self.host.operate({"action": "forget-plan", "arguments": {"payload": payload}})
        self.assertEqual(plan["state"], "ready")
        result = self.host.operate({"action": "forget-apply", "arguments": {"payload": payload, "revision": plan["revision"]}})
        self.assertEqual(result["state"], "applied")
        self.assertEqual(result["native_purge"]["state"], "done")
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(b"ZEBRAFIXTURE", path.read_bytes())
        with self.assertRaisesRegex(ValueError, "event_id_conflict"):
            self.capture(question=exact, answer="Proposition temporaire.")

    def test_correction_keeps_original_and_links_exact_replacement(self):
        self.capture(question="Le serveur de test se nomme ALPHA.", answer="Nom déclaré par la personne.")
        event = self.host.journal.read("c1")["events"][0]
        target = {"record_type": "event", "id": event["event_id"], "revision": event["revision"], "sha256": event["sha256"]}
        result = self.host.operate({"action": "glpi-correct", "arguments": {"id": "correct-1", "target": target,
                                                   "text": "Le serveur de test se nomme BETA, et non ALPHA."}})
        self.assertTrue(result)
        self.assertEqual(self.host.journal.read("c1")["events"][0]["content"], "Le serveur de test se nomme ALPHA.")
        relations = self.host.operate({"action": "revision-list", "arguments": {}})
        self.assertEqual(relations["relations"][0]["relation"], "replaces")

    def test_unrelated_question_abstains_and_external_imports_stay_disabled(self):
        self.capture()
        self.assertEqual(self.host.recall({"query": "cyclone pluvieux tropical"})["sources"], [])
        for action in ("import-apply", "qwen-run", "hook-apply", "spark-learn-run"):
            with self.assertRaisesRegex(ValueError, "external_capability_not_configured"):
                self.host.operate({"action": action, "arguments": {}})

    def test_history_without_learning_stays_excluded_from_later_extraction(self):
        self.capture(learn=False)
        self.assertEqual(self.host.journal.status()["event_count"], 2)
        self.assertEqual(self.host.status()["learning"]["proposals"], 0)
        self.capture(conversation="c2", turn="t2", question="Je préfère vérifier les paramètres du réseau avant chaque essai.")
        self.host.operate({"action": "learn-run", "arguments": {"operation_id": "catchup"}})
        items = self.host.operate({"action": "learn-review", "arguments": {}})["items"]
        self.assertFalse(any("journaux du serveur" in item["text"] for item in items))
        self.assertTrue(any("paramètres du réseau" in item["text"] for item in items))

    def test_history_lists_renames_reads_paginates_and_searches(self):
        self.capture(question="Pourquoi la file du copieur conserve le papier ?")
        page = self.host.conversations({"limit": 20})
        self.assertEqual(page["sessions"][0]["id"], "c1")
        self.host.conversation_rename({"conversation": "c1", "title": "Copieur de test"})
        read = self.host.conversation_read({"conversation": "c1", "limit": 1})
        self.assertEqual(read["title"], "Copieur de test")
        self.assertEqual(read["messages"][0]["role"], "user")
        self.assertTrue(read["hasMore"])
        rest = self.host.conversation_read({"conversation": "c1", "limit": 1, "after": read["after"]})
        self.assertEqual(rest["messages"][0]["role"], "assistant")
        self.assertFalse(rest["hasMore"])
        self.assertEqual(self.host.conversation_search({"query": "copieur papier"})["matches"][0]["conversation"], "c1")
        other = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "2" * 64, self.wire), self.api)
        with self.assertRaisesRegex(ValueError, "conversation_cursor_wrong_scope"):
            other.conversation_read({"conversation": "c1", "after": read["after"]})

    def test_history_read_masks_revoked_sources(self):
        self.capture(sources=[{"key": "d1", "ticket": "", "document": "fixture|old|passage|hash"}])
        self.wire.visible = False
        read = self.host.conversation_read({"conversation": "c1"})
        self.assertTrue(all(item["withheld"] and not item["content"] for item in read["messages"]))

    def test_whole_conversation_delete_forgets_derivatives_and_cannot_reopen_capture(self):
        self.capture()
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertTrue(result["deleted"])
        self.assertTrue(result["nativePurged"])
        self.assertEqual(self.host.conversations({})["sessions"], [])
        self.assertEqual(self.host.recall({"query": "journaux serveur"})["sources"], [])
        with self.assertRaisesRegex(ValueError, "conversation_was_deleted"):
            self.capture(turn="new", question="Nouveau contenu ne réanime pas la conversation supprimée.")

    def draft(self, ident="plan-1"):
        event = self.host.journal.read("c1")["events"][0]
        return self.host.consolidation_draft({"conversation": "c1", "events": [event["event_id"]], "id": ident, "kind": "preference"})

    def apply_draft(self, draft):
        return self.host.operate({"action": "consolidation-apply", "arguments": {
            "plan_id": draft["plan"]["id"], "revision": draft["plan"]["revision"], "items": draft["items"]}})

    def test_consolidation_real_plan_apply_is_source_bound_and_idempotent(self):
        self.capture()
        draft = self.draft()
        before = self.host.journal.status()["learning_count"]
        self.assertEqual(draft["cancel"], "leave_plan_unapplied")
        self.assertEqual(self.host.journal.status()["learning_count"], before)
        result = self.apply_draft(draft)
        self.assertTrue(result["originals_preserved"])
        self.assertEqual(result["state"], "applied")
        self.assertTrue(self.apply_draft(draft)["duplicate"])
        view = self.host.operate({"action": "memory-views", "arguments": {"view": "preference"}})
        self.assertTrue(view["cards"])
        self.assertEqual(self.host.journal.status()["learning_count"], before + 1)

    def test_consolidation_refuses_false_quote_assistant_fact_and_stale_plan(self):
        self.capture()
        draft = self.draft()
        draft["items"][0]["sources"][0]["quote"] = "Z" * len(draft["items"][0]["sources"][0]["quote"])
        with self.assertRaisesRegex(ValueError, "consolidation_quote_mismatch"):
            self.apply_draft(draft)
        assistant = self.host.journal.read("c1")["events"][1]
        with self.assertRaisesRegex(ValueError, "bounded_user_messages"):
            self.host.consolidation_draft({"conversation": "c1", "id": "assistant-fact", "events": [assistant["event_id"]], "kind": "knowledge"})
        draft = self.draft("stale-plan")
        self.capture(turn="t2", question="Une précision supplémentaire arrive après le plan.")
        with self.assertRaisesRegex(ValueError, "consolidation_plan_stale"):
            self.apply_draft(draft)

    def test_consolidated_source_is_not_silently_deleted_through_history(self):
        self.capture()
        self.apply_draft(self.draft())
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertFalse(result["deleted"])
        self.assertEqual(result["state"], "blocked")
        self.assertTrue(result["blocking"])
        self.assertEqual(result["nextAction"], "glpi-space-clear-plan")
        self.assertTrue(self.host.journal.read("c1")["events"][0]["content"])

    def test_explicit_space_erasure_clears_consolidations_vectors_backups_without_other_scope_or_resurrection(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        self.capture(question="Je préfère lire les journaux WOLKENPROBE du copieur avant tout redémarrage.")
        self.apply_draft(self.draft())
        self.capture(conversation="c2", turn="second", question="Une autre conversation WOLKENPROBE dans cet espace.")
        self.host.operate({"action": "engine-run", "arguments": {"operation_id": "before-scope-erasure"}})
        self.host.operate({"action": "recovery-backup", "arguments": {"operation_id": "before-scope-erasure"}})
        other = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "2" * 64, self.wire), self.api)
        other.capture({"conversation": "other-scope", "turn": "first", "question": "Ce poste distinct conserve sa propre mémoire.",
                       "answer": "Proposition du deuxième espace.", "model": "sans-modele", "sources": [], "learn": False})
        plan = self.host.operate({"action": "glpi-space-clear-plan", "arguments": {}})
        self.assertEqual(plan["counts"]["conversations"], 2)
        self.assertEqual(plan["counts"]["consolidations"], 1)
        self.assertEqual(plan["counts"]["backups"], 1)
        with self.assertRaisesRegex(ValueError, "scope_acknowledgement"):
            self.host.operate({"action": "glpi-space-clear-apply", "arguments": {"revision": plan["revision"], "acknowledge": "only-one-conversation"}})
        self.capture(conversation="c2", turn="changed", question="Un nouveau message périme cet aperçu.")
        with self.assertRaisesRegex(ValueError, "plan_stale"):
            self.host.operate({"action": "glpi-space-clear-apply", "arguments": {"revision": plan["revision"], "acknowledge": "all-conversations-and-knowledge"}})
        plan = self.host.operate({"action": "glpi-space-clear-plan", "arguments": {}})
        cleared = self.host.operate({"action": "glpi-space-clear-apply", "arguments": {"revision": plan["revision"], "acknowledge": "all-conversations-and-knowledge"}})
        self.assertEqual(cleared["state"], "cleared")
        self.assertTrue(cleared["noResurrection"])
        self.assertEqual(self.host.status()["journal"]["event_count"], 0)
        self.assertEqual(self.host.conversations({})["sessions"], [])
        self.assertEqual(other.journal.status()["event_count"], 2)
        self.host.operate({"action": "engine-run", "arguments": {"operation_id": "after-scope-erasure"}})
        self.assertEqual(self.host.recall({"query": "journaux WOLKENPROBE copieur"})["sources"], [])
        self.assertEqual(self.host.operate({"action": "memory-views", "arguments": {"view": "preference"}})["cards"], [])
        with self.assertRaisesRegex(ValueError, "conversation_was_deleted"):
            self.capture(turn="later", question="Tentative de recréer automatiquement un ancien fil.")
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(b"WOLKENPROBE", path.read_bytes())

    def test_interrupted_space_erasure_stays_fenced_until_explicit_resumption(self):
        self.capture(question="Je préfère relire les journaux LILAERASURE avant un nouveau test.")
        self.apply_draft(self.draft())
        plan = self.host.operate({"action": "glpi-space-clear-plan", "arguments": {}})
        with patch.object(self.host, "_erase_space_files", side_effect=OSError("Synthetic interruption before deletion")):
            with self.assertRaisesRegex(ValueError, "journal_storage_unavailable"):
                self.host.operate({"action": "glpi-space-clear-apply", "arguments": {"revision": plan["revision"], "acknowledge": "all-conversations-and-knowledge"}})
        reopened = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire), self.api)
        with self.assertRaisesRegex(ValueError, "scope_erasure_incomplete"):
            reopened.operate({"action": "glpi-conversation-search", "arguments": {"query": "LILAERASURE"}})
        status = reopened.operate({"action": "glpi-status", "arguments": {}})
        self.assertTrue(status["erasurePending"])
        retry = reopened.operate({"action": "glpi-space-clear-plan", "arguments": {}})
        self.assertEqual(retry["state"], "interrupted")
        self.assertEqual(retry["revision"], plan["revision"])
        self.assertEqual(reopened.operate({"action": "glpi-space-clear-apply", "arguments": {"revision": retry["revision"], "acknowledge": "all-conversations-and-knowledge"}})["state"], "cleared")
        self.assertEqual(reopened.operate({"action": "glpi-conversations", "arguments": {}})["sessions"], [])

    def test_real_private_backup_verification_trace_and_vector_storage_status(self):
        self.capture()
        result = self.host.operate({"action": "recovery-backup", "arguments": {"operation_id": "backup-1"}})
        backup = result.get("backup_id") or result.get("backup", {}).get("backup_id")
        self.assertIsNotNone(backup, result)
        checked = self.host.operate({"action": "recovery-verify", "arguments": {"backup_id": backup}})
        self.assertEqual(checked.get("state"), "verified", checked)
        event = self.host.journal.read("c1")["events"][0]
        trace = self.host.operate({"action": "trace", "arguments": {"event_id": event["event_id"]}})
        self.assertEqual(trace["steps"][0]["state"], "present")
        storage = self.host.operate({"action": "vector-storage-plan", "arguments": {"operation_id": "storage-1"}})
        self.assertFalse(storage["can_apply"])
        self.assertFalse(storage["migration_needed"])

    def test_native_rebuild_retains_originals_and_recalls(self):
        self.adapter = bridge.GlpiAdapter(self.temp.name, "1" * 64, self.wire, embeddings=True)
        self.host = bridge.Bridge(self.adapter, self.api)
        self.capture(question="Le papier reste coincé dans le copieur.")
        result = self.host.rebuild({"id": "rebuild-1"})
        self.assertTrue(result["originals_preserved"])
        self.assertTrue(result["complete"])
        self.assertTrue(self.host.recall({"query": "imprimante"})["sources"])

    def test_forget_purges_managed_backups_before_claiming_complete(self):
        self.capture(question="Je préfère lire les journaux FIRNBEISPIEL avant de relancer le poste.")
        self.host.operate({"action": "recovery-backup", "arguments": {"operation_id": "before-forget"}})
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertTrue(result["deleted"] and result["nativePurged"])
        self.assertEqual(self.host.operate({"action": "recovery-status", "arguments": {}})["backups"], [])
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(b"FIRNBEISPIEL", path.read_bytes())

    def test_window_current_and_recall_preserve_correction_warning(self):
        self.capture(question="Le serveur de test se nomme ALPHA.", answer="Le nom déclaré est ALPHA.")
        event = self.host.journal.read("c1")["events"][0]
        target = {"record_type": "event", "id": event["event_id"], "revision": event["revision"], "sha256": event["sha256"]}
        self.host.correct({"id": "corr-window", "target": target, "text": "Le nom exact déclaré est BETA et remplace ALPHA."})
        packet = self.host.recall({"query": "ALPHA BETA"})
        self.assertTrue(any(row["correctionNotice"] for row in packet["sources"]), packet)
        original_connection, active = self.host.journal._connection, False
        @contextmanager
        def single_snapshot(*args, **kwargs):
            nonlocal active
            self.assertFalse(active, "The window must not open a second journal connection inside its snapshot.")
            active = True
            try:
                with original_connection(*args, **kwargs) as db:
                    yield db
            finally:
                active = False
        with patch.object(self.host.journal, "_connection", single_snapshot):
            window = self.host.conversation_window({"event": event["event_id"]})
        self.assertTrue(any("BETA" in row["excerpt"] for row in window["matches"]))
        self.assertTrue(next(row for row in window["matches"] if row["message"] == event["event_id"])["correctionNotice"])
        refs = [{"conversation": row["conversation"], "id": row["message"], "revision": row["reference"]["revision"], "sha256": row["reference"]["sha256"], "graph": row["revisionGraph"]} for row in window["matches"]]
        self.assertTrue(self.host.conversation_current({"references": refs})["current"])
        self.wire.visible = False
        self.assertFalse(self.host.conversation_current({"references": refs})["current"])

    def derived(self, word="RUBINPROBE"):
        self.capture(question="Pourquoi le copieur bloque le papier " + word + " ?", answer="Déclaration conservée pour cette expérience.")
        row = self.host.conversation_search({"query": "copieur " + word})["matches"][0]
        parent = {"conversation": row["conversation"], "id": row["message"], "revision": row["reference"]["revision"],
            "sha256": row["reference"]["sha256"], "graph": row["revisionGraph"]}
        self.capture(conversation="derived", turn="d1", question="Retrouvons ce qui avait été proposé pour le copieur.",
            answer="Le passage retrouvé disait : " + row["excerpt"], sources=[{"key": "conversation:" + row["message"], "ticket": "", "document": "", "conversation": bridge.canonical(parent)}])
        return parent

    def test_forget_cascades_into_later_conversation_copies_without_resurrection(self):
        parent = self.derived()
        self.host.operate({"action": "recovery-backup", "arguments": {"operation_id": "with-derived"}})
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertTrue(result["deleted"])
        read = self.host.conversation_read({"conversation": "derived"})
        self.assertTrue(all(item["withheld"] for item in read["messages"]))
        self.assertEqual(self.host.conversation_search({"query": "RUBINPROBE"})["matches"], [])
        for path in Path(self.temp.name).rglob("*"):
            if path.is_file():
                self.assertNotIn(b"RUBINPROBE", path.read_bytes())

    def test_correction_invalidates_existing_derived_copies_and_source_revalidation(self):
        parent = self.derived()
        target = {key: parent[key] for key in ("id", "revision", "sha256")}
        self.host.correct({"id": "correct-copied", "target": {"record_type": "event", **target},
            "text": "Le blocage RUBINPROBE concernait un autre copieur."})
        self.assertFalse(self.host.conversation_current({"references": [parent]})["current"])
        self.assertTrue(all(item["withheld"] for item in self.host.conversation_read({"conversation": "derived"})["messages"]))

    def test_long_conversation_delete_is_one_verified_plan_not_fifty_message_truncation(self):
        for index in range(28):
            self.capture(turn="long-" + str(index), question="Message synthétique de la conversation longue numéro " + str(index), learn=False)
        self.assertEqual(self.host.journal.status()["event_count"], 56)
        result = self.host.conversation_delete({"conversation": "c1", "mode": "all"})
        self.assertTrue(result["deleted"])
        self.assertEqual(result["events"], 56)
        self.assertTrue(all(row["content"] == "[oublié]" for row in self.host.journal.read("c1", limit=100)["events"]))

    def test_history_anchor_and_previous_pages_retrieve_late_hit_without_loading_whole_thread(self):
        for index in range(50):
            self.capture(turn="paged-" + str(index), question="Message synthétique numéro " + str(index), learn=False)
        anchor = self.host.journal.read("c1", after=79, limit=1)["events"][0]["event_id"]
        page = self.host.conversation_read({"conversation": "c1", "anchor": anchor, "limit": 40})
        self.assertEqual(page["anchor"], anchor)
        self.assertTrue(any(row["id"] == anchor for row in page["messages"]))
        self.assertLessEqual(len(page["messages"]), 40)
        self.assertTrue(page["hasBefore"])
        previous = self.host.conversation_read({"conversation": "c1", "before": page["before"], "limit": 40})
        self.assertEqual(previous["messages"][-1]["sequence"] + 1, page["messages"][0]["sequence"])
        self.assertTrue(previous["hasMore"])
        forward = self.host.conversation_read({"conversation": "c1", "after": previous["after"], "limit": 40})
        self.assertEqual(forward["messages"][0]["id"], page["messages"][0]["id"])
        with self.assertRaisesRegex(ValueError, "cursor_wrong_scope"):
            self.host.conversation_read({"conversation": "other", "before": page["before"]})
        with self.assertRaisesRegex(ValueError, "anchor_unavailable"):
            self.host.conversation_read({"conversation": "other", "anchor": anchor})

    def test_history_anchor_large_predecessor_and_backwards_fragments_keep_codepoint_boundaries(self):
        original = "Texte de test " + "é" * 64000 + "😀" * 4
        self.capture(question="Précision synthétique préalable.", answer=original, learn=False)
        self.capture(turn="late", question="Sujet à retrouver après la longue réponse.", answer="Réponse courte.", learn=False)
        event = self.host.journal.read("c1", after=2, limit=1)["events"][0]
        page = self.host.conversation_read({"conversation": "c1", "anchor": event["event_id"]})
        self.assertEqual(page["messages"][0]["id"], event["event_id"])
        previous = self.host.conversation_read({"conversation": "c1", "before": page["before"]})
        tail = previous["messages"][0]
        self.assertGreater(tail["offset"], 0)
        prefix = self.host.conversation_read({"conversation": "c1", "before": previous["before"]})["messages"][0]
        self.assertEqual(prefix["content"] + tail["content"], original)
        self.assertEqual(len(prefix["content"]), tail["offset"])


if __name__ == "__main__":
    unittest.main()
