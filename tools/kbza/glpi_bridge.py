"""GLPI Pilot host adapter for the pinned, unmodified KBZA product and vector core.

Only the selected GLPI scope is opened. No transcript discovery, external model,
network, hook installation or shared knowledge publication occurs here. The
upstream sources and Python/POSIX runtime are supplied by the private pack.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import math
import os
from pathlib import Path
import re
import sys

SCHEMA = "glpi-kbza/1"
UPSTREAM = "01dd0682aec02d75b2daf6be92910b8eada50c0e"
SOURCE_MANIFEST_SHA256 = "740f6d23de3552a059a745793312837a48a9db39296e54f6b5c702c5694b2fd3"
VECTOR_PROFILE = "glpi-bge-m3-q4_k_m-int8-normalized/1"
MAX_WIRE = 2 * 1024 * 1024
MAX_TURN = 128 * 1024
_SHA = re.compile(r"[0-9a-f]{64}\Z")
_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}\Z")


def canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)


def digest(value):
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def text(value, maximum, *, empty=False):
    if type(value) is not str or "\0" in value or (not empty and not value.strip()):
        raise ValueError("invalid_text")
    if len(value.encode("utf-8")) > maximum:
        raise ValueError("text_budget_exceeded")
    return value


def identifier(value):
    if type(value) is not str or not _ID.fullmatch(value):
        raise ValueError("invalid_identifier")
    return value


def load_upstream(root):
    """Use only the explicit source pack, never an installed or personal checkout."""
    root = Path(root).absolute()
    raw_manifest = (root / "upstream.json").read_bytes()
    if hashlib.sha256(raw_manifest).hexdigest() != SOURCE_MANIFEST_SHA256:
        raise ValueError("upstream_manifest_changed")
    manifest = json.loads(raw_manifest)
    if manifest.get("commit") != UPSTREAM or manifest.get("schema") != "glpi-kbza-source/1":
        raise ValueError("upstream_version_mismatch")
    expected = {row["path"] for row in manifest["files"]}
    actual = {path.relative_to(root).as_posix() for directory in (root / "product/src", root / "client")
              for path in directory.rglob("*") if path.is_file() or path.is_symlink()}
    if actual != expected:
        raise ValueError("upstream_unlisted_source")
    for row in manifest["files"]:
        name = row["path"]
        if not (name.startswith("product/src/") or name.startswith("client/")):
            raise ValueError("upstream_path_refused")
        if ".." in Path(name).parts or Path(name).is_absolute():
            raise ValueError("upstream_path_refused")
        path = root / name
        if any(part.is_symlink() for part in (path, *path.parents)) or not path.is_file():
            raise ValueError("upstream_source_unavailable")
        if hashlib.sha256(path.read_bytes()).hexdigest() != row["sha256"]:
            raise ValueError("upstream_source_changed")
    # -I at launch excludes host PYTHONPATH and user site packages; these two
    # verified source locations are the only additional import paths.
    sys.dont_write_bytecode = True
    sys.path[:0] = [str(root / "product/src"), str(root / "client")]
    from kbza_core import conversation_api
    return conversation_api


class Wire:
    def __init__(self, source=None, target=None):
        self.source = source or sys.stdin.buffer
        self.target = target or sys.stdout.buffer
        self.next_id = 0

    def read(self):
        raw = self.source.readline(MAX_WIRE + 1)
        if not raw or len(raw) > MAX_WIRE or not raw.endswith(b"\n"):
            raise ValueError("wire_unavailable_or_oversize")
        return json.loads(raw)

    def write(self, payload):
        raw = (canonical(payload) + "\n").encode("utf-8")
        if len(raw) > MAX_WIRE:
            raise ValueError("wire_budget_exceeded")
        self.target.write(raw)
        self.target.flush()

    def request(self, action, arguments):
        self.next_id += 1
        self.write({"schema": SCHEMA, "kind": "request", "id": self.next_id,
                    "action": action, "arguments": arguments})
        reply = self.read()
        if (type(reply) is not dict or reply.get("id") != self.next_id
                or reply.get("schema") != SCHEMA or reply.get("ok") is not True):
            raise ValueError("host_callback_unconfirmed")
        return reply.get("result")


class HostEncoder:
    def __init__(self, wire, ready):
        self.wire, self.ready, self.last_inference = wire, ready, False

    def availability(self):
        return {"ready": self.ready, "runtime_available": self.ready, "model_available": self.ready}

    def encode(self, texts, query=False):
        self.last_inference = False
        if not self.ready or not 1 <= len(texts) <= 32:
            raise ValueError("host_bge_unavailable")
        if sum(len(t.encode("utf-8")) for t in texts) > 256 * 1024:
            raise ValueError("embedding_text_budget_exceeded")
        reply = self.wire.request("embed", {"texts": texts, "query": query, "profile": VECTOR_PROFILE})
        if type(reply) is not dict or reply.get("profile") != VECTOR_PROFILE:
            raise ValueError("embedding_profile_changed")
        vectors = reply.get("vectors")
        if type(vectors) is not list or len(vectors) != len(texts):
            raise ValueError("embedding_count_mismatch")
        result = []
        for encoded in vectors:
            packed = base64.b64decode(encoded, validate=True)
            if len(packed) != 1024:
                raise ValueError("embedding_dimension_mismatch")
            values = [value if value < 128 else value - 256 for value in packed]
            norm = math.sqrt(sum(value * value for value in values))
            if norm == 0:
                raise ValueError("embedding_zero_vector")
            result.append([value / norm for value in values])
        self.last_inference = True
        return result


class NoReranker:
    def availability(self):
        return {"ready": False, "disabled": True, "fallback": "fusion_order"}

    def score(self, query, texts):
        raise ValueError("reranker_not_configured")


def bge_connector(journal, home, encoder, audit=None):
    # Reuse the actual KBZA journal validation, segmented SQLite vectors,
    # binary-signature candidate scan and reciprocal-rank lexical fusion.
    from conversation_backends import E5Connector

    class GlpiBgeConnector(E5Connector):
        def profile(self):
            profile = super().profile()
            return {**profile, "backend": "glpi_bge_m3", "model_revision": VECTOR_PROFILE,
                    "profile_version": VECTOR_PROFILE + "/1200chars-overlap200"}

        def search(self, payload):
            result = super().search(payload)
            if audit is not None:
                audit({"vectorsScanned": result.get("search_metrics", {}).get("vectors_scanned", 0),
                    "embeddingCompleted": result.get("embedding_inference", {}).get("completed") is True,
                    "comparedIds": [row["id"] for row in result.get("results", []) if "e5" in row.get("channel", "")]})
            return result

    return GlpiBgeConnector(journal, home=home, encoder=encoder, reranker=NoReranker(), embedding="bge-m3")


class GlpiAdapter:
    """A selected GLPI memory space; no implicit home, workspace or remote."""
    component = "glpi-pilot"
    machine = "glpi-pilot"

    def __init__(self, home, scope, wire, embeddings=False):
        if type(scope) is not str or not _SHA.fullmatch(scope):
            raise ValueError("invalid_glpi_scope")
        self.home = Path(home).absolute()
        self.repo = self.home
        self.private = self.home / ".kbza/workbench" / scope
        self._scope, self.wire, self.embeddings = scope, wire, embeddings
        self.encoder = HostEncoder(wire, embeddings)
        self.last_search = {}

    def scope(self):
        return self._scope

    def check_identity(self):
        # The host owns the authenticated identity. Scope is immutable for this
        # short process and every journal row checks it again under its lock.
        if not _SHA.fullmatch(self._scope):
            raise ValueError("glpi_scope_changed")

    def conversation_connector(self, journal):
        return bge_connector(journal, self.home, self.encoder, lambda report: setattr(self, "last_search", report))

    def conversation_storage(self, journal):
        from conversation_storage import VectorStorage
        return VectorStorage(self.conversation_connector(journal))

    def conversation_trace(self, journal):
        from conversation_trace import ConversationTrace
        connector = self.conversation_connector(journal)
        return ConversationTrace(journal, connector.index.path)

    def conversation_recovery(self, journal):
        from kbza_core.conversation_recovery import ConversationRecovery
        return ConversationRecovery(journal, self.home / ".kbza/glpi-backups", producer="glpi-pilot/" + UPSTREAM)

    def vector_status(self):
        return {"available_via": "glpi-pilot-bge", "configured_engine": "local_native" if self.embeddings else "lexical",
                "ready": self.embeddings, "profile": VECTOR_PROFILE, "network": "not_used"}

    def read_reference(self, reference):
        # No pathname from an archived message is opened by the sidecar.
        result = self.wire.request("source", reference)
        if type(result) is not dict or result.get("citation_verified") is not True:
            raise ValueError("glpi_source_not_verified")
        return result


# These capabilities require an independently configured external host, model,
# recovery destination or transcript directory. They remain present upstream,
# but are not silently configured or triggered by a GLPI chat.
EXTERNAL_PREFIXES = ("hook-", "qwen-", "claude-", "opencode-", "codex-", "hermes-",
                     "spark-", "embedding-")
EXTERNAL_ACTIONS = {"import-apply", "import-plan", "import-settings-apply", "import-settings-plan",
                    "capture-selftest", "capture-status", "append", "propose"}


class Bridge:
    def __init__(self, adapter, api):
        self.adapter, self.api = adapter, api
        self.journal = api.journal_for(adapter)

    def _engine(self):
        return self.api.engine_for(self.adapter)

    def _revision_graph(self):
        from kbza_core.conversation_revisions import ConversationRevisions
        return ConversationRevisions(self.journal).status()["revision"]

    def configure(self):
        engine = self._engine()
        settings = {"include_in_context": True, "auto_project": True,
                    "backend": "local_native" if self.adapter.embeddings else "lexical", "max_events_per_run": 20}
        plan = engine.plan(settings)
        if plan["changed"]:
            engine.apply(settings, plan["revision"])

    def _learner(self):
        # A later learn-run must not learn a historical turn whose extraction
        # was disabled. The per-event choice survives rule-set upgrades.
        from kbza_core.conversation_learn import Learner, RECEIPT_RULESET, _now
        class GlpiLearner(Learner):
            def _read_event(self, row, result):
                with self.journal._connection() as db:
                    policy = None if not self._present(db, "glpi_capture_policy") else db.execute(
                        "SELECT learn FROM glpi_capture_policy WHERE event_id=?", (row["event_id"],)).fetchone()
                if policy is not None and not policy["learn"]:
                    with self.journal._connection(write=True) as db:
                        db.execute("INSERT OR REPLACE INTO conversation_learn_receipts VALUES (?,?,?,?,?,?)",
                                   (row["event_id"], row["revision"], RECEIPT_RULESET, 0, "glpi_learning_disabled", _now()))
                    result["skipped"]["glpi_learning_disabled"] = result["skipped"].get("glpi_learning_disabled", 0) + 1
                    return
                super()._read_event(row, result)
        return GlpiLearner(self.journal)

    def status(self):
        engine = self._engine().status()
        return {"schema": SCHEMA, "state": "ready", "upstream_commit": UPSTREAM,
                "journal": self.journal.status(), "learning": self._learner().status(), "engine": engine,
                "conversation_model_required": False, "network": "not_used", "private": True,
                "encryption": "not_provided_by_kbza", "scope": self.adapter.scope(),
                "capabilities": {"history": True, "lexicalRecall": True, "vectorRecall": self.adapter.embeddings,
                    "extraction": True, "consolidation": True, "correction": True, "forget": True,
                    "vectorMaintenance": True, "backup": True, "backupVerification": True,
                    "backupRestore": False, "appliedConsolidationUndo": False,
                    "boundedSearch": sys.platform in ("linux", "darwin"), "conversationModelRequired": False},
                "available_actions": sorted(action for action in self.api.ACTION_KEYS if self.allowed(action))}

    @staticmethod
    def allowed(action):
        return not action.startswith(EXTERNAL_PREFIXES) and action not in EXTERNAL_ACTIONS

    def capture(self, args):
        from kbza_core.conversation_import import Importer
        from kbza_core.conversation_journal import _now
        from kbza_core.secret_filter import redact
        required = {"conversation", "turn", "question", "answer", "model", "sources"}
        if type(args) is not dict or set(args) - {"learn"} != required or type(args.get("learn", True)) is not bool:
            raise ValueError("invalid_capture")
        learn = args.get("learn", True)
        conversation, turn = identifier(args["conversation"]), identifier(args["turn"])
        question, q_secrets = redact(text(args["question"], MAX_TURN))
        answer, a_secrets = redact(text(args["answer"], MAX_TURN, empty=True))
        model = text(args["model"], 400)
        sources = args["sources"]
        if type(sources) is not list or len(sources) > 40:
            raise ValueError("invalid_capture_sources")
        for source in sources:
            if (type(source) is not dict or set(source) not in ({"key", "ticket", "document"}, {"key", "ticket", "document", "conversation"})
                    or any(type(value) is not str or len(value) > 3000 or "\0" in value for value in source.values())):
                raise ValueError("invalid_capture_source")
            if source.get("conversation"):
                ref = json.loads(source["conversation"])
                if not self.conversation_current({"references": [ref]})["current"]:
                    raise ValueError("conversation_capture_source_changed")
        source_json = canonical(sources)
        # Native turn IDs, not matching text, identify retries. No date changes
        # an idempotent retry; receipt time is recorded by the journal itself.
        key = digest(conversation + "\n" + turn)
        events = [{"session_id": conversation, "event_id": "glpi:" + key + ":user", "role": "user",
                   "content": question, "provider": "glpi-pilot", "model": "human"}]
        if answer:
            events.append({"session_id": conversation, "event_id": "glpi:" + key + ":assistant", "role": "assistant",
                           "content": answer, "provider": "glpi-pilot", "model": model})

        def metadata(db, outcomes):
            Importer._tables(db, create=True)
            if db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_deleted_conversations'").fetchone() and db.execute(
                    "SELECT 1 FROM glpi_deleted_conversations WHERE session_id=?", (conversation,)).fetchone():
                raise ValueError("conversation_was_deleted")
            now = _now()
            prior = db.execute("SELECT title,started_at FROM conversation_session_meta WHERE session_id=?", (conversation,)).fetchone()
            title = prior["title"] if prior else " ".join(question.split())[:180]
            started = prior["started_at"] if prior else now
            db.execute("INSERT OR REPLACE INTO conversation_session_meta VALUES (?,?,?,?,?,?,?,?,?,?,?)",
                       (conversation, "unknown", "real", "GLPI Pilot", None, title, started, now, model,
                        canonical({"host": "glpi-pilot", "capture": "completed_turn", "automatic": True}), now))
            db.execute("CREATE TABLE IF NOT EXISTS glpi_source_receipts(event_id TEXT PRIMARY KEY,sources TEXT NOT NULL)")
            db.execute("CREATE TABLE IF NOT EXISTS glpi_capture_policy(event_id TEXT PRIMARY KEY,learn INTEGER NOT NULL)")
            db.execute("CREATE TABLE IF NOT EXISTS glpi_conversation_links(event_id TEXT NOT NULL,parent_event TEXT NOT NULL,PRIMARY KEY(event_id,parent_event))")
            parents = []
            for source in sources:
                if not source.get("conversation"):
                    continue
                from kbza_core.conversation_revisions import ConversationRevisions
                ref = json.loads(source["conversation"])
                parent = self.journal._record(db, "event", ref["id"])
                if (parent["session_id"] != ref["conversation"] or any(parent[key] != ref[key] for key in ("revision", "sha256"))
                        or ConversationRevisions(self.journal)._graph(db)["revision"] != ref["graph"]):
                    raise ValueError("conversation_capture_source_changed")
                parents.append(ref["id"])
            for event in outcomes:
                row = db.execute("SELECT sources FROM glpi_source_receipts WHERE event_id=?", (event["event_id"],)).fetchone()
                if row is not None and row["sources"] != source_json:
                    raise ValueError("glpi_source_receipt_changed")
                db.execute("INSERT OR IGNORE INTO glpi_source_receipts VALUES (?,?)", (event["event_id"], source_json))
                prior = db.execute("SELECT learn FROM glpi_capture_policy WHERE event_id=?", (event["event_id"],)).fetchone()
                if prior is not None and bool(prior["learn"]) != learn:
                    raise ValueError("glpi_capture_policy_changed")
                db.execute("INSERT OR IGNORE INTO glpi_capture_policy VALUES (?,?)", (event["event_id"], int(learn)))
                for parent in parents:
                    db.execute("INSERT OR IGNORE INTO glpi_conversation_links VALUES (?,?)", (event["event_id"], parent))

        receipt = self.journal.append_batch(events, extra=metadata)
        # Learner extracts exact quoted user declarations into private proposals;
        # it never learns the assistant answer as an established fact.
        learning = (self._learner().run("glpi:" + key, limit=20, max_seconds=2)
                    if learn else {"state": "off", "proposals_new": 0, "truth": "not_assessed"})
        self.configure()
        # A CPU embedding pass must not delay the visible chat answer. The host
        # starts engine-run in a bounded background operation after this receipt.
        projection = ({"state": "pending", "originals_preserved": True, "model_invoked": False}
                      if self.adapter.embeddings else self._engine().auto_project("glpi:" + key))
        return {"schema": SCHEMA, "state": "stored", "conversation": conversation,
                "receipt": receipt, "learning": learning, "projection": projection,
                "redactions": q_secrets + a_secrets, "network": "not_used", "truth": "not_assessed"}

    def _sources_of(self, record, *, seen=frozenset(), depth=0):
        """Host rights are rechecked on every recalled source, including proposals."""
        if depth > 12 or record["id"] in seen:
            return None
        seen = seen | {record["id"]}
        event_ids = [record["id"]] if record["record_type"] == "event" else [ref["event_id"] for ref in record.get("sources", [])]
        sources = []
        with self.journal._connection() as db:
            if db is None or not db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_source_receipts'").fetchone():
                return None
            for event_id in event_ids:
                row = db.execute("SELECT sources FROM glpi_source_receipts WHERE event_id=?", (event_id,)).fetchone()
                if row is None:
                    return None
                sources.extend(json.loads(row["sources"]))
        inherited = []
        for source in sources:
            if not source.get("conversation"):
                continue
            try:
                ref = json.loads(source["conversation"])
                if (set(ref) != {"conversation", "id", "revision", "sha256", "graph"}
                        or ref["graph"] != self._revision_graph()):
                    return None
                parent = self.journal.read_record("event", ref["id"], ref["revision"], ref["sha256"])
                if parent["session_id"] != ref["conversation"] or parent["text"] == "[oublié]":
                    return None
                lineage = self._sources_of(parent, seen=seen, depth=depth + 1)
                if lineage is None:
                    return None
                inherited.extend(lineage)
            except (ValueError, KeyError, TypeError):
                return None
        sources.extend(inherited)
        return list({canonical(source): source for source in sources}.values())

    def recall(self, args):
        self.configure()
        self.adapter.last_search = {}
        query = text(args.get("query"), 2000)
        packet = self._engine().context(query, max_chars=8000, limit=6)
        candidates, records = [], []
        for source in packet.get("sources", []):
            record = self.journal.read_record(source["record_type"], source["id"], source["revision"], source["sha256"])
            refs = self._sources_of(record)
            if refs is None:
                continue
            candidates.append({"id": source["id"], "sources": refs})
            records.append(source)
        visible = self.adapter.wire.request("visible", {"candidates": candidates}) if candidates else []
        if type(visible) is not list or any(type(value) is not str for value in visible):
            raise ValueError("visibility_reply_invalid")
        allowed = set(visible)
        kept = [source for source in records if source["id"] in allowed]
        notices = {}
        for relation in packet.get("correction_relations", []):
            target, replacement = relation["target"]["id"], relation["source"]["id"]
            if target not in allowed or replacement not in allowed:
                kept = [source for source in kept if source["id"] not in {target, replacement}]
                continue
            notices.setdefault(target, []).append("Déclaration " + ("remplacée" if relation["relation"] == "replaces" else "contestée")
                + " par le passage " + replacement + ". Ne pas la présenter comme actuelle sans cette correction.")
            notices.setdefault(replacement, []).append("Correction déclarée du passage " + target + ", sans validation automatique de vérité.")
        for source in kept:
            source["correctionNotice"] = " ".join(notices.get(source["id"], []))
            record = self.journal.read_record(source["record_type"], source["id"], source["revision"], source["sha256"])
            events = [record] if record["record_type"] == "event" else [self.journal.read_record("event", item["event_id"]) for item in record["sources"]]
            source["references"] = [{"conversation": event["session_id"], "id": event["id"], "revision": event["revision"],
                "sha256": event["sha256"], "graph": packet.get("revision_graph", self._revision_graph())} for event in events]
        # Never pass the original packet text: it can contain a withheld source.
        return {"schema": SCHEMA, "sources": kept, "withheld": len(records) - len(kept),
                "backend": packet.get("backend"), "warnings": packet.get("warnings", []),
                "revisionGraph": packet.get("revision_graph", self._revision_graph()),
                "vectorComparison": self.adapter.last_search.get("embeddingCompleted", False) and self.adapter.last_search.get("vectorsScanned", 0) > 0,
                "comparedIds": [row["id"] for row in kept if row["id"] in self.adapter.last_search.get("comparedIds", [])],
                "truth": "not_assessed", "network": "not_used"}

    def _visible_records(self, records):
        candidates = []
        refs_by_id = {}
        for record in records:
            refs = self._sources_of(record)
            if refs is not None:
                refs_by_id[record["id"]] = refs
                candidates.append({"id": record["id"], "sources": refs})
        visible = self.adapter.wire.request("visible", {"candidates": candidates}) if candidates else []
        if type(visible) is not list or any(type(value) is not str for value in visible):
            raise ValueError("visibility_reply_invalid")
        return {key: refs_by_id[key] for key in visible if key in refs_by_id}

    def _title(self, conversation):
        from kbza_core.conversation_import import Importer
        with self.journal._connection() as db:
            row = None if db is None or not Importer._tables(db) else db.execute(
                "SELECT title FROM conversation_session_meta WHERE session_id=?", (conversation,)).fetchone()
        return (row["title"] if row else None) or "Conversation sans titre"

    def conversations(self, args):
        from kbza_core.conversation_import import Importer
        if set(args) - {"query", "after", "limit"}:
            raise ValueError("invalid_conversations_query")
        query = text(args.get("query", ""), 200, empty=True)
        page = Importer(self.journal, self.adapter.home).sessions(limit=min(50, max(1, args.get("limit", 30))),
            before=args.get("after"), query=query or None)
        items = []
        for row in page["sessions"]:
            with self.journal._connection() as db:
                if db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_deleted_conversations'").fetchone() and db.execute(
                        "SELECT 1 FROM glpi_deleted_conversations WHERE session_id=?", (row["session_id"],)).fetchone():
                    continue
            items.append({"id": row["session_id"], "title": row["title"] or "Conversation sans titre",
                "startedAt": row["started_at"], "updatedAt": row["ended_at"], "messages": row["counts"]["events"],
                "retained": True, "learning": "per_message"})
        return {"sessions": items, "after": page["next_before"], "hasMore": page["next_before"] is not None}

    def conversation_read(self, args):
        if set(args) - {"conversation", "after", "limit"}:
            raise ValueError("invalid_conversation_read")
        conversation = identifier(args.get("conversation"))
        cursor = {}
        if args.get("after"):
            encoded = text(args["after"], 2000)
            cursor = json.loads(base64.urlsafe_b64decode(encoded.encode()).decode())
            if type(cursor) is not dict or set(cursor) != {"scope", "conversation", "after", "offset", "event"}:
                raise ValueError("invalid_conversation_cursor")
            if cursor["scope"] != self.adapter.scope() or cursor["conversation"] != conversation:
                raise ValueError("conversation_cursor_wrong_scope")
        page = self.journal.read(conversation, after=cursor.get("after", 0), content_offset=cursor.get("offset", 0),
            content_event_id=cursor.get("event"), limit=min(40, max(1, args.get("limit", 40))), max_chars=64000)
        records = [self.journal.read_record("event", item["event_id"], item["revision"], item["sha256"]) for item in page["events"]]
        visible = self._visible_records(records)
        messages = []
        for item in page["events"]:
            yes = item["event_id"] in visible and item["content"] != "[oublié]"
            messages.append({"id": item["event_id"], "role": item["role"], "content": item["content"] if yes else "",
                "at": item["recorded_at"], "sources": visible.get(item["event_id"], []), "withheld": not yes,
                "complete": item["content_is_full_event"], "offset": item["content_offset"], "totalChars": item["content_chars"],
                "reference": {"record_type": "event", "id": item["event_id"], "revision": item["revision"], "sha256": item["sha256"]}})
        after = None
        if page["has_more"]:
            after = base64.urlsafe_b64encode(canonical({"scope": self.adapter.scope(), "conversation": conversation,
                "after": page["next_after"], "offset": page["next_content_offset"] or 0,
                "event": page["next_content_event_id"]}).encode()).decode()
        return {"id": conversation, "title": self._title(conversation), "messages": messages, "after": after,
            "hasMore": page["has_more"], "restorable": page["state"] == "found", "state": page["state"],
            "truth": "not_assessed", "ordering": "declared_sequence", "sequenceGaps": page["sequence_gaps"]}

    def conversation_search(self, args):
        if set(args) - {"query", "limit"}:
            raise ValueError("invalid_conversation_search")
        found = self.recall({"query": args.get("query")})
        limit = min(12, max(1, args.get("limit", 12)))
        matches, seen = [], set()
        for source in found["sources"]:
            record = self.journal.read_record(source["record_type"], source["id"], source["revision"], source["sha256"])
            events = [record] if record["record_type"] == "event" else [self.journal.read_record("event", ref["event_id"]) for ref in record["sources"]]
            for event in events:
                if event["id"] in seen:
                    continue
                seen.add(event["id"])
                matches.append({"conversation": event["session_id"], "title": self._title(event["session_id"]),
                    "message": event["id"], "role": event["role"], "at": event["recorded_at"],
                    "excerpt": event["text"][:2400], "complete": len(event["text"]) <= 2400,
                    "reference": {key: event[key] for key in ("record_type", "id", "revision", "sha256")},
                    "sources": self._sources_of(event) or [], "truth": "not_assessed",
                    "revisionGraph": found["revisionGraph"],
                    "correctionNotice": source.get("correctionNotice", "")})
                if len(matches) >= limit:
                    break
            if len(matches) >= limit:
                break
        return {"matches": matches, "backend": found["backend"], "withheld": found["withheld"],
            "hasMore": False, "coverage": "bounded", "truth": "not_assessed",
            "vectorComparison": found["vectorComparison"], "comparedIds": found["comparedIds"]}

    def conversation_window(self, args):
        if set(args) not in ({"event"}, {"conversation"}):
            raise ValueError("invalid_conversation_window")
        with self.journal._connection() as db:
            if db is None:
                rows = []
            elif "event" in args:
                anchor = self.journal.read_record("event", identifier(args["event"]))
                sequence = db.execute("SELECT sequence FROM events WHERE event_id=?", (anchor["id"],)).fetchone()[0]
                rows = db.execute("SELECT event_id FROM events WHERE session_id=? AND sequence>=? ORDER BY sequence LIMIT 8",
                    (anchor["session_id"], max(1, sequence - 3))).fetchall()
            else:
                rows = list(reversed(db.execute("SELECT event_id FROM events WHERE session_id=? ORDER BY sequence DESC LIMIT 8",
                    (identifier(args["conversation"]),)).fetchall()))
        records = [self.journal.read_record("event", row["event_id"]) for row in rows]
        visible = self._visible_records(records)
        revision_graph = self._revision_graph()
        matches = [{"conversation": record["session_id"], "title": self._title(record["session_id"]),
            "message": record["id"], "role": record["role"], "at": record["recorded_at"],
            "excerpt": record["text"][:2400], "complete": len(record["text"]) <= 2400,
            "reference": {key: record[key] for key in ("record_type", "id", "revision", "sha256")},
            "sources": visible[record["id"]], "truth": "not_assessed", "revisionGraph": revision_graph}
            for record in records if record["id"] in visible and record["text"] != "[oublié]"]
        return {"matches": matches, "coverage": "window_around_exact_event", "hasMore": True,
            "withheld": len(records) - len(matches), "truth": "not_assessed"}

    def conversation_current(self, args):
        refs = args.get("references")
        if set(args) != {"references"} or type(refs) is not list or len(refs) > 40:
            raise ValueError("invalid_conversation_references")
        records = []
        try:
            for ref in refs:
                if type(ref) is not dict or set(ref) != {"conversation", "id", "revision", "sha256", "graph"}:
                    raise ValueError("invalid_conversation_reference")
                if ref["graph"] != self._revision_graph():
                    return {"current": False}
                record = self.journal.read_record("event", ref["id"], ref["revision"], ref["sha256"])
                if record["session_id"] != ref["conversation"] or record["text"] == "[oublié]":
                    return {"current": False}
                records.append(record)
        except ValueError:
            return {"current": False}
        visible = self._visible_records(records)
        return {"current": all(record["id"] in visible for record in records)}

    def conversation_rename(self, args):
        from kbza_core.secret_filter import has_secret
        if set(args) != {"conversation", "title"}:
            raise ValueError("invalid_conversation_rename")
        conversation, title = identifier(args["conversation"]), " ".join(text(args["title"], 500).split())
        if has_secret(title):
            raise ValueError("request_contains_secret")
        with self.journal._connection(write=True) as db:
            row = db.execute("SELECT details FROM conversation_session_meta WHERE session_id=?", (conversation,)).fetchone()
            if row is None:
                raise ValueError("conversation_absent")
            details = json.loads(row["details"])
            details["title_source"] = "glpi_user"
            db.execute("UPDATE conversation_session_meta SET title=?,details=? WHERE session_id=?", (title, canonical(details), conversation))
        return {"id": conversation, "title": title}

    def conversation_delete(self, args):
        if set(args) != {"conversation", "mode"} or args["mode"] != "all":
            raise ValueError("invalid_conversation_delete")
        conversation = identifier(args["conversation"])
        with self.journal._connection() as db:
            rows = [] if db is None else db.execute("SELECT event_id,revision FROM events WHERE session_id=? ORDER BY sequence", (conversation,)).fetchall()
        if not rows:
            raise ValueError("conversation_absent")
        payload = {"id": "glpi-delete:" + digest(conversation + canonical([dict(row) for row in rows])),
            "targets": [{"record_type": "event", "id": row["event_id"]} for row in rows[:50]], "mode": "record",
            "actor": "glpi-user", "reason": "Suppression complète de cette conversation GLPI"}
        plan = self.forgetting("forget-plan", {"payload": payload}, whole_session=conversation)
        if plan["state"] == "blocked":
            return {"deleted": False, "id": conversation, "state": "blocked", "blocking": plan.get("blocking", []),
                "message": "Des liens KBZA protègent encore ces passages. Examinez la consolidation ou les corrections avant l’oubli."}
        result = self.forgetting("forget-apply", {"payload": payload, "revision": plan["revision"]}, whole_session=conversation)
        with self.journal._connection(write=True) as db:
            db.execute("CREATE TABLE IF NOT EXISTS glpi_deleted_conversations(session_id TEXT PRIMARY KEY)")
            db.execute("INSERT OR IGNORE INTO glpi_deleted_conversations VALUES (?)", (conversation,))
            db.execute("UPDATE conversation_session_meta SET origin='excluded',title='Conversation oubliée' WHERE session_id=?", (conversation,))
        return {"deleted": True, "id": conversation, "events": len(rows),
            "derived": sum(row["record_type"] == "learning" for row in result["records"]),
            "nativePurged": result["native_purge"]["state"] == "done"}

    def consolidation_draft(self, args):
        """Prepare real KBZA cards from exact user text; no model or factual verdict."""
        from kbza_core.conversation_workflows import ConversationWorkflows
        if set(args) - {"conversation", "events", "id", "kind"}:
            raise ValueError("invalid_consolidation_draft")
        conversation, operation = identifier(args.get("conversation")), identifier(args.get("id"))
        events = args.get("events")
        if type(events) is not list or not 1 <= len(events) <= 20:
            raise ValueError("invalid_consolidation_events")
        kind = args.get("kind", "episode")
        if kind not in {"episode", "knowledge", "preference", "decision", "procedure", "error", "open_question"}:
            raise ValueError("consolidation_requires_explicit_typed_metadata")
        records = [self.journal.read_record("event", identifier(event)) for event in events]
        visible = self._visible_records(records)
        if any(record["session_id"] != conversation or record["id"] not in visible for record in records):
            raise ValueError("consolidation_source_unavailable")
        if any(record["role"] != "user" or len(record["text"].encode()) > 7900 for record in records):
            raise ValueError("consolidation_requires_bounded_user_messages")
        workflow = ConversationWorkflows(self.journal)
        plan = workflow.consolidation_plan({"id": operation, "session_id": conversation, "event_ids": events})
        cards = [{"id": "quote-" + str(index), "kind": kind, "actor": "glpi-user-declaration",
            "text": record["text"], "sources": [{"event_id": record["id"], "sha256": record["sha256"],
                "start": 0, "end": len(record["text"]), "quote": record["text"]}]} for index, record in enumerate(records)]
        return {"plan": plan, "items": cards, "truth": "not_assessed", "model_invoked": False,
            "cancel": "leave_plan_unapplied", "message": "Citations exactes de vos déclarations. Aucun fait validé automatiquement."}

    def rebuild(self, args):
        operation = identifier(args.get("id"))
        if set(args) != {"id"}:
            raise ValueError("invalid_rebuild")
        self.configure()
        engine = self._engine()
        purge = engine.purge_native()
        receipt = engine.run(operation)
        return {"purge": purge, "projection": receipt, "engine": engine.status(), "originals_preserved": True,
            "continuation": "engine-run", "complete": receipt.get("pending", 1) == 0, "conversation_model_required": False}

    def purge_derived(self, args):
        """Purge only this scope's derived index and managed backup copies.

        A backup predating an explicit forget must not provide a resurrection
        path. External exports/copies are outside this adapter's ownership.
        """
        if args:
            raise ValueError("invalid_derived_purge")
        from kbza_core.conversation_recovery import _private
        store = self.adapter.conversation_recovery(self.journal)
        folder = store._scope_dir()
        removed = 0
        if folder is not None:
            with store._exclusive(folder):
                for child in folder.iterdir():
                    if not re.fullmatch(r"(?:\.pending-)?[0-9a-f]{32}", child.name):
                        continue
                    _private(child, True)
                    files = list(child.iterdir())
                    if any(item.name not in {"journal.sqlite3", "manifest.json"} for item in files):
                        raise ValueError("backup_purge_unexpected_file")
                    for item in files:
                        _private(item, False)
                    for item in files:
                        item.unlink()
                    child.rmdir()
                    removed += 1
        connector = self.adapter.conversation_connector(self.journal)
        connector("purge", {"scope": self.journal.scope, "machine": self.journal.machine})
        with self.journal._connection(write=True) as db:
            if db is not None and db.execute("SELECT 1 FROM sqlite_master WHERE name='conversation_projection_receipts'").fetchone():
                db.execute("DELETE FROM conversation_projection_receipts WHERE backend='local_native'")
        return {"state": "done", "managed_backups_removed": removed, "native_index": "purged",
            "originals_preserved": True, "external_copies": "not_modified"}

    def forgetting(self, action, args, *, whole_session=None):
        from kbza_core.conversation_forget import Forgetting

        class GlpiForgetting(Forgetting):
            def _affected(self, db, payload):
                original = super()._affected(db, payload)
                if whole_session is not None:
                    session = identifier(whole_session)
                    additional = db.execute("SELECT event_id FROM events WHERE session_id=? ORDER BY sequence LIMIT 1001", (session,)).fetchall()
                    if len(additional) > 1000:
                        raise ValueError("forget_conversation_size_exceeds_atomic_limit")
                    known = {(row["record_type"], row["id"]) for row in original}
                    additional = [row["event_id"] for row in additional if ("event", row["event_id"]) not in known]
                    for start in range(0, len(additional), 50):
                        more = {**payload, "targets": [{"record_type": "event", "id": key} for key in additional[start:start + 50]]}
                        for row in super()._affected(db, more):
                            key = (row["record_type"], row["id"])
                            if key not in known:
                                original.append(row)
                                known.add(key)
                events = [row["id"] for row in original if row["record_type"] == "event"]
                if not events or not db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_conversation_links'").fetchone():
                    return original
                seeds = ",".join("(?)" for _ in events)
                descendants = db.execute("WITH RECURSIVE linked(id) AS (VALUES " + seeds
                    + " UNION SELECT l.event_id FROM glpi_conversation_links l JOIN linked p ON l.parent_event=p.id) SELECT id FROM linked LIMIT 1001", events).fetchall()
                if len(descendants) > 1000:
                    raise ValueError("forget_conversation_derivatives_budget_exceeded")
                seen = {(row["record_type"], row["id"]) for row in original}
                extra = [row["id"] for row in descendants if ("event", row["id"]) not in seen]
                for start in range(0, len(extra), 50):
                    cascade = {**payload, "mode": "record", "targets": [{"record_type": "event", "id": key} for key in extra[start:start + 50]]}
                    cascade.pop("passages", None)
                    for row in super()._affected(db, cascade):
                        key = (row["record_type"], row["id"])
                        if key not in seen:
                            row["cascade"] = True
                            original.append(row)
                            seen.add(key)
                return original

            def _blocking(self, db, order):
                # This adapter-owned table contains ticket/document references,
                # never original conversation text. Its entries are removed
                # below. All canonical KBZA relationship guards stay in force.
                return [item for item in super()._blocking(db, order) if item["table"] not in {"glpi_source_receipts", "glpi_capture_policy", "glpi_conversation_links"}]

        store = GlpiForgetting(self.journal)
        if action != "forget-apply":
            result = getattr(store, action[7:])(**args)
            if action == "forget-plan":
                recovery = self.adapter.conversation_recovery(self.journal).status()
                result["managed_backups_affected"] = len(recovery["backups"]) + recovery["pending_entries"]
            return result
        result = store.apply(**args)
        with self.journal._connection(write=True) as db:
            db.execute("PRAGMA secure_delete=ON")
            for record in result["records"]:
                if record["record_type"] != "event":
                    continue
                event = db.execute("SELECT session_id FROM events WHERE event_id=?", (record["id"],)).fetchone()
                db.execute("DELETE FROM glpi_source_receipts WHERE event_id=?", (record["id"],))
                if db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_capture_policy'").fetchone():
                    db.execute("DELETE FROM glpi_capture_policy WHERE event_id=?", (record["id"],))
                if db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_conversation_links'").fetchone():
                    db.execute("DELETE FROM glpi_conversation_links WHERE event_id=? OR parent_event=?", (record["id"], record["id"]))
                if event is not None:
                    # Session titles are projections of a first question and
                    # must not preserve a phrase that was just forgotten.
                    row = db.execute("SELECT content FROM events WHERE session_id=? AND role='user' AND content!='[oublié]' ORDER BY sequence LIMIT 1",
                                     (event["session_id"],)).fetchone()
                    title = " ".join(row["content"].split())[:180] if row else "Conversation oubliée"
                    db.execute("UPDATE conversation_session_meta SET title=? WHERE session_id=?", (title, event["session_id"]))
        self.journal._compact()
        # Purge the derived BGE vectors even if BGE is currently unavailable and
        # this request runs lexically. No embedding inference is required.
        try:
            purge = self.purge_derived({})
        except (ValueError, OSError):
            purge = {"state": "failed"}
        store.native_purged(args["payload"]["id"], purge["state"])
        return {**result, "native_purge": purge}

    def correct(self, args):
        from kbza_core.conversation_revisions import ConversationRevisions, reference
        if set(args) != {"id", "target", "text"}:
            raise ValueError("invalid_correction")
        operation = identifier(args["id"])
        target = args["target"]
        if type(target) is not dict or set(target) != {"record_type", "id", "revision", "sha256"}:
            raise ValueError("invalid_correction_target")
        record = self.journal.read_record(target["record_type"], target["id"], target["revision"], target["sha256"])
        sources = self._sources_of(record)
        if sources is None:
            raise ValueError("correction_provenance_unavailable")
        conversation = record.get("session_id") or "correction:" + digest(operation)
        self.capture({"conversation": conversation, "turn": operation, "question": text(args["text"], MAX_TURN),
                      "answer": "", "model": "human", "sources": sources})
        new_id = "glpi:" + digest(conversation + "\n" + operation) + ":user"
        source = self.journal.read_record("event", new_id)
        relations = ConversationRevisions(self.journal)
        payload = {"id": operation, "relation": "replaces", "target": target,
                   "source": reference(source), "actor": "glpi-user"}
        plan = relations.plan(payload)
        return relations.apply(payload, plan["revision"])

    def operate(self, request):
        if type(request) is not dict or set(request) != {"action", "arguments"}:
            raise ValueError("invalid_bridge_request")
        action, args = request["action"], request["arguments"]
        if type(action) is not str or type(args) is not dict:
            raise ValueError("invalid_bridge_request")
        if action == "glpi-status":
            return self.status()
        if action == "glpi-capture":
            return self.capture(args)
        if action == "glpi-recall":
            return self.recall(args)
        if action == "glpi-correct":
            return self.correct(args)
        custom = {"glpi-conversations": self.conversations, "glpi-conversation-read": self.conversation_read,
            "glpi-conversation-search": self.conversation_search, "glpi-conversation-rename": self.conversation_rename,
            "glpi-conversation-delete": self.conversation_delete, "glpi-consolidation-draft": self.consolidation_draft,
            "glpi-rebuild": self.rebuild, "glpi-purge-derived": self.purge_derived, "glpi-conversation-window": self.conversation_window,
            "glpi-conversation-current": self.conversation_current}
        if action in custom:
            return custom[action](args)
        if not self.allowed(action):
            raise ValueError("external_capability_not_configured")
        if action in {"append", "propose"}:
            # Only captured turns may claim GLPI provenance. Explicit source
            # corrections and learning review use their dedicated KBZA APIs.
            raise ValueError("use_glpi_capture_for_conversation_events")
        from kbza_core.secret_filter import has_secret
        if has_secret(canonical(args)):
            raise ValueError("request_contains_secret")
        if "execution_budget" in args or "search_budget" in args:
            if sys.platform not in ("linux", "darwin"):
                raise ValueError("bounded_search_platform_unqualified")
        if action.startswith("learn-") and action in {"learn-run", "learn-review", "learn-status"}:
            return getattr(self._learner(), action[6:])(**args)
        if action.startswith("forget-"):
            return self.forgetting(action, args)
        if action == "consolidation-apply":
            # Keep chat latency bounded: the host schedules the native vector
            # projection after the durable core transaction, not in this call.
            from kbza_core.conversation_workflows import ConversationWorkflows
            result = ConversationWorkflows(self.journal).consolidation_apply(**args)
            return {**result, "projection": {"state": "pending" if self.adapter.embeddings else "lexical"}}
        return self.api.request(self.adapter, request)


def main():
    parser = argparse.ArgumentParser(description="GLPI Pilot local KBZA bridge")
    parser.add_argument("--upstream", required=True)
    parser.add_argument("--home", required=True)
    parser.add_argument("--scope", required=True)
    parser.add_argument("--embeddings", action="store_true")
    args = parser.parse_args()
    wire = Wire()
    try:
        # All automatic external activity is absent. Product modules only open
        # explicit local sources; this adapter supplies no remote capability.
        api = load_upstream(args.upstream)
        adapter = GlpiAdapter(args.home, args.scope, wire, args.embeddings)
        result = Bridge(adapter, api).operate(wire.read())
        wire.write({"schema": SCHEMA, "kind": "result", "ok": True, "result": result})
        return 0
    except Exception as error:
        # Exception messages can contain a source or pathname. Fixed codes only.
        code = str(error) if isinstance(error, ValueError) and re.fullmatch(r"[a-z][a-z0-9_]{0,100}", str(error)) else type(error).__name__
        wire.write({"schema": SCHEMA, "kind": "result", "ok": False, "error": code})
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
