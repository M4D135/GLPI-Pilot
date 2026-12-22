"""GLPI Pilot host adapter for the pinned, unmodified KBZA product and vector core.

Only the selected GLPI scope is opened. No transcript discovery, external model,
network, hook installation or shared knowledge publication occurs here. The
upstream sources and the Python runtime are supplied by the pack.

One process serves one data folder until its input closes. It answers one request at
a time, and a request names its own space, checked again each time.
"""
from __future__ import annotations

import argparse
import base64
from collections import Counter, deque
from contextlib import contextmanager
import hashlib
import json
import math
import os
from pathlib import Path
import re
import sys
import time
import uuid

SCHEMA = "glpi-kbza/1"
UPSTREAM = "1b553e8c8ede001b24e7371fd9442e1df656a889"
SOURCE_MANIFEST_SHA256 = "7ca523672d1ffd9aba4878b878363b64bf465c55681a69c78ab9a12494987ed6"
VECTOR_PROFILE = "glpi-bge-m3-q4_k_m-int8-normalized/1"
# The reranker GLPI serves beside BGE. Its scores only order one answer and are never stored.
RERANK_PROFILE = "glpi-bge-reranker-v2-m3/1"
MAX_WIRE = 2 * 1024 * 1024
MAX_TURN = 128 * 1024
_SHA = re.compile(r"[0-9a-f]{64}\Z")
_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}\Z")


def prepare_process(home):
    """Before any upstream import: private files, and on Windows the calls the kernel expects.

    Returns the function that forgets the rights proven for the previous request.
    """
    os.umask(0o077)
    # The embedded Python never adds the folder of its program by itself.
    sys.path.append(str(Path(__file__).absolute().parent))
    if sys.platform != "win32":
        return lambda: None
    import windows_layer
    system = windows_layer.WindowsSystem(home)
    windows_layer.install(system)
    return system.begin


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
    if manifest.get("commit") != UPSTREAM or manifest.get("schema") != "glpi-kbza-source/2":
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


def _wire_object(pairs):
    value = dict(pairs)
    if len(value) != len(pairs):
        raise ValueError("wire_duplicate_field")
    return value


def _wire_number(value):
    parsed = float(value)
    if not math.isfinite(parsed):
        raise ValueError("wire_nonfinite")
    return parsed


class Wire:
    def __init__(self, source=None, target=None):
        self.source = source or sys.stdin.buffer
        self.target = target or sys.stdout.buffer
        self.next_id = 0
        self.broken = False  # The host and this process no longer agree on what comes next.

    def read(self):
        raw = self.source.readline(MAX_WIRE + 1)
        if not raw or len(raw) > MAX_WIRE or not raw.endswith(b"\n"):
            self.broken = True
            raise ValueError("wire_unavailable_or_oversize")
        return json.loads(raw.decode("utf-8"), object_pairs_hook=_wire_object,
                          parse_constant=_wire_number, parse_float=_wire_number)

    def write(self, payload):
        raw = (canonical(payload) + "\n").encode("utf-8")
        if len(raw) > MAX_WIRE:
            raise ValueError("wire_budget_exceeded")
        self.target.write(raw)
        self.target.flush()

    def request(self, action, arguments):
        self.write({"schema": SCHEMA, "kind": "request", "id": self.next_id + 1,
                    "action": action, "arguments": arguments})
        self.next_id += 1
        reply = self.read()
        if (type(reply) is not dict or type(reply.get("id")) is not int or reply["id"] != self.next_id
                or reply.get("schema") != SCHEMA):
            self.broken = True
            raise ValueError("host_callback_unconfirmed")
        if reply.get("ok") is not True:
            raise ValueError("host_callback_refused")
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
            if type(encoded) is not str:
                raise ValueError("embedding_encoding_invalid")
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


class HostReranker:
    """Relevance scores from the reranker of the GLPI process.

    KBZA already retrieved the passages; a score only chooses which of them come
    first. Any refusal, wrong count or non-finite score is a ValueError, which
    the unchanged KBZA connector answers with its own fusion order.
    """
    # The pool the connector reorders and the passage length upstream scores.
    CANDIDATES, MAX_PASSAGE_CHARS, MAX_QUERY_CHARS = 20, 1200, 4096

    def __init__(self, wire):
        self.wire = wire

    def availability(self):
        return {"ready": True, "disabled": False, "model_available": True, "model_id": RERANK_PROFILE,
                "model_revision": RERANK_PROFILE, "candidates": self.CANDIDATES, "fallback": "fusion_order"}

    def score(self, query, texts):
        if (type(query) is not str or type(texts) is not list or not 1 <= len(texts) <= 64
                or any(type(value) is not str for value in texts)):
            raise ValueError("rerank_request_invalid")
        reply = self.wire.request("rerank", {"query": query[:self.MAX_QUERY_CHARS], "profile": RERANK_PROFILE,
                                             "texts": [value[:self.MAX_PASSAGE_CHARS] for value in texts]})
        if type(reply) is not dict or reply.get("profile") != RERANK_PROFILE:
            raise ValueError("rerank_profile_changed")
        scores = reply.get("scores")
        if type(scores) is not list or len(scores) != len(texts):
            raise ValueError("rerank_count_mismatch")
        if any(type(value) not in (int, float) for value in scores):
            raise ValueError("rerank_score_invalid")
        try:
            values = [float(value) for value in scores]
        except OverflowError:
            raise ValueError("rerank_score_invalid") from None
        if not all(map(math.isfinite, values)):
            raise ValueError("rerank_score_invalid")
        return values


def bge_connector(journal, home, encoder, audit=None, reranker=None):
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
                    "rerank": result.get("rerank", {}).get("state", ""),
                    "comparedIds": [row["id"] for row in result.get("results", []) if "e5" in row.get("channel", "")]})
            return result

    return GlpiBgeConnector(journal, home=home, encoder=encoder, reranker=reranker or NoReranker(), embedding="bge-m3")


class GlpiAdapter:
    """A selected GLPI memory space; no implicit home, workspace or remote."""
    component = "glpi-pilot"
    machine = "glpi-pilot"

    def __init__(self, home, scope, wire, embeddings=False, rerank=False):
        if type(scope) is not str or not _SHA.fullmatch(scope):
            raise ValueError("invalid_glpi_scope")
        self.home = Path(home).absolute()
        self.repo = self.home
        self.private = self.home / ".kbza/workbench" / scope
        self._scope, self.wire, self.embeddings = scope, wire, embeddings
        self.encoder = HostEncoder(wire, embeddings)
        # Only a host that announced its reranker is ever asked for a score.
        self.rerank = rerank is True
        self.reranker = HostReranker(wire) if self.rerank else NoReranker()
        self.last_search = {}

    def scope(self):
        return self._scope

    def check_identity(self):
        # The host owns the authenticated identity. Scope is immutable for this
        # request and every journal row checks it again under its lock.
        if not _SHA.fullmatch(self._scope):
            raise ValueError("glpi_scope_changed")

    def conversation_connector(self, journal):
        return bge_connector(journal, self.home, self.encoder, lambda report: setattr(self, "last_search", report),
                             self.reranker)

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


def _matched_excerpt(value, query, aliases=(), limit=2400):
    """Keep the original contiguous text around the most distinct matching terms."""
    if len(value) <= limit:
        return value
    words = re.compile(r"[^\W_]+")
    terms = {token.casefold() for part in (query, *aliases) for token in words.findall(part)
             if len(token) >= 3 or token.isdecimal() or token.isupper()}
    counts, matches = Counter(), deque()
    best, start, end = (0, 0), 0, 0
    for hit in words.finditer(value):
        term = hit.group().casefold()
        if term not in terms or hit.end() - hit.start() > limit:
            continue
        matches.append((hit.start(), term))
        counts[term] += 1
        # Discard stale and redundant leading tokens. A repeated word cannot
        # outrank a passage that mentions several different query terms.
        while hit.end() - matches[0][0] > limit or counts[matches[0][1]] > 1:
            _, old = matches.popleft()
            counts[old] -= 1
            if counts[old] == 0:
                del counts[old]
        score = (len(counts), matches[0][0] - hit.end())
        if score > best:
            best, start, end = score, matches[0][0], hit.end()
    offset = min(len(value) - limit, max(0, (start + end - limit) // 2))
    return value[offset:offset + limit]


class Bridge:
    def __init__(self, adapter, api):
        self.adapter, self.api = adapter, api
        self.journal = api.journal_for(adapter)

    @property
    def _space_control(self):
        return self.adapter.home / ".kbza/glpi-space-control"

    @contextmanager
    def _space_lock(self, exclusive=False):
        """All host operations share a private process lock outside erased data.

        The canonical journal, vectors and backups have independent locks. The
        host lock prevents a projection or capture from recreating cleared data
        between their transactions. It never relaxes any canonical guard.
        """
        import fcntl
        from kbza_core.conversation_journal import _private
        guard = type(self.journal)(self._space_control, self.journal.scope, self.journal.machine,
                                   check_identity=self.adapter.check_identity)
        with guard._directory(create=True) as directory:
            descriptor = os.open(self.adapter.scope() + ".lock", os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW,
                                 0o600, dir_fd=directory)
            try:
                _private(os.fstat(descriptor), directory=False)
                end = time.monotonic() + 3
                while True:
                    try:
                        fcntl.flock(descriptor, (fcntl.LOCK_EX if exclusive else fcntl.LOCK_SH) | fcntl.LOCK_NB)
                        break
                    except BlockingIOError:
                        if time.monotonic() >= end:
                            raise ValueError("glpi_space_busy") from None
                        time.sleep(0.05)
                yield
            finally:
                os.close(descriptor)

    def _space_state(self):
        from kbza_core.conversation_recovery import _private
        path = self._space_control / (self.adapter.scope() + ".json")
        if not os.path.lexists(path):
            return {"schema": "glpi-kbza-space/1", "scope": self.adapter.scope(),
                    "epoch": "initial", "deletedConversations": [], "pending": None}
        _private(self._space_control, True)
        info = _private(path, False)
        if info.st_size > 16 * 1024 * 1024:
            raise ValueError("glpi_space_receipt_invalid")
        value = json.loads(path.read_bytes())
        if (type(value) is not dict or set(value) != {"schema", "scope", "epoch", "deletedConversations", "pending"}
                or value["schema"] != "glpi-kbza-space/1" or value["scope"] != self.adapter.scope()
                or type(value["epoch"]) is not str or type(value["deletedConversations"]) is not list
                or any(type(item) is not str or not _SHA.fullmatch(item) for item in value["deletedConversations"])
                or value["pending"] is not None and type(value["pending"]) is not dict):
            raise ValueError("glpi_space_receipt_invalid")
        return value

    def _write_space_state(self, value):
        from kbza_core.conversation_recovery import _private
        _private(self._space_control, True)
        path = self._space_control / (self.adapter.scope() + ".json")
        if os.path.lexists(path):
            _private(path, False)
        temporary = self._space_control / (self.adapter.scope() + ".pending-" + uuid.uuid4().hex)
        try:
            descriptor = os.open(temporary, os.O_CREAT | os.O_EXCL | os.O_WRONLY | os.O_NOFOLLOW, 0o600)
            with os.fdopen(descriptor, "wb") as stream:
                stream.write(canonical(value).encode("utf-8")); stream.flush(); os.fsync(stream.fileno())
            os.replace(temporary, path)
            descriptor = os.open(self._space_control, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
            try:
                os.fsync(descriptor)
            finally:
                os.close(descriptor)
        finally:
            if os.path.lexists(temporary):
                _private(temporary, False); temporary.unlink()

    def _space_inventory(self):
        """Exact, private owned scope roots; no path comes from UI arguments."""
        from kbza_core.conversation_recovery import _private
        files, directories = [], []
        for name in ("conversations", "conversation-engine", "glpi-backups", "workbench"):
            root = self.adapter.home / ".kbza" / name / self.adapter.scope()
            guard = type(self.journal)(root, self.journal.scope, self.journal.machine,
                                       check_identity=self.adapter.check_identity)
            with guard._directory() as descriptor:
                if descriptor is None:
                    continue
            pending = [root]
            while pending:
                directory = pending.pop()
                info = _private(directory, True)
                directories.append((directory, info.st_dev, info.st_ino))
                for child in directory.iterdir():
                    if child.is_symlink():
                        raise ValueError("glpi_space_link_refused")
                    if child.is_dir():
                        pending.append(child)
                    else:
                        info = _private(child, False)
                        files.append((child, info.st_size, info.st_mtime_ns, info.st_dev, info.st_ino))
                if len(files) + len(directories) > 100000:
                    raise ValueError("glpi_space_inventory_budget_exceeded")
        return sorted(files), sorted(directories, key=lambda row: len(row[0].parts), reverse=True)

    def space_clear_plan(self, args):
        if args:
            raise ValueError("invalid_space_clear_plan")
        state = self._space_state()
        if state["pending"] is not None:
            return {**state["pending"], "state": "interrupted", "scopeWide": True}
        counts = {"conversations": 0, "messages": 0, "learnings": 0, "consolidations": 0, "corrections": 0, "backups": 0}
        with self.journal._connection() as db:
            if db is not None:
                tables = {row[0] for row in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
                for label, table in (("conversations", "sessions"), ("messages", "events"), ("learnings", "learnings"),
                                     ("consolidations", "conversation_consolidation_cards"), ("corrections", "conversation_revisions")):
                    if table in tables:
                        counts[label] = db.execute('SELECT COUNT(*) FROM "' + table + '"').fetchone()[0]
        recovery = self.adapter.conversation_recovery(self.journal).status()
        counts["backups"] = len(recovery["backups"]) + recovery["pending_entries"]
        files, directories = self._space_inventory()
        observed = [[path.relative_to(self.adapter.home).as_posix(), *values] for path, *values in files]
        observed.extend([[path.relative_to(self.adapter.home).as_posix(), device, inode] for path, device, inode in directories])
        revision = digest(canonical([self.adapter.scope(), state, counts, observed]))
        return {"state": "ready", "revision": revision, "scope": self.adapter.scope(), "counts": counts,
                "files": len(files), "bytes": sum(row[1] for row in files), "scopeWide": True,
                "outsideCopies": "not_owned_not_deleted", "conversationModelRequired": False}

    def _erase_space_files(self):
        from kbza_core.conversation_recovery import _private
        files, directories = self._space_inventory()
        for path, _, _, device, inode in files:
            info = _private(path, False)
            if (info.st_dev, info.st_ino) != (device, inode):
                raise ValueError("glpi_space_changed_during_erasure")
            path.unlink()
        for path, device, inode in directories:
            info = _private(path, True)
            if (info.st_dev, info.st_ino) != (device, inode):
                raise ValueError("glpi_space_changed_during_erasure")
            path.rmdir()

    def space_clear_apply(self, args):
        if (set(args) != {"revision", "acknowledge"} or not _SHA.fullmatch(str(args["revision"]))
                or args["acknowledge"] != "all-conversations-and-knowledge"):
            raise ValueError("space_clear_requires_scope_acknowledgement")
        state = self._space_state()
        plan = self.space_clear_plan({})
        if args["revision"] != plan["revision"]:
            raise ValueError("space_clear_plan_stale")
        if state["pending"] is None:
            deleted = set(state["deletedConversations"])
            with self.journal._connection() as db:
                if db is not None:
                    deleted.update(digest(row[0]) for row in db.execute("SELECT id FROM sessions"))
                    if db.execute("SELECT 1 FROM sqlite_master WHERE name='glpi_deleted_conversations'").fetchone():
                        deleted.update(digest(row[0]) for row in db.execute("SELECT session_id FROM glpi_deleted_conversations"))
            state = {**state, "deletedConversations": sorted(deleted), "pending": plan}
            # A durable fence precedes the first deletion. If interrupted, all
            # ordinary operations refuse this scope until explicit resumption.
            self._write_space_state(state)
        self._erase_space_files()
        self._write_space_state({**state, "epoch": uuid.uuid4().hex, "pending": None})
        return {**plan, "state": "cleared", "scopeWide": True, "noResurrection": True,
                "otherScopes": "preserved", "outsideCopies": "not_owned_not_deleted"}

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

    def learn_run(self, args):
        """Ask the local model, through the host, what a finished conversation teaches. Never automatic."""
        from glpi_learning import GlpiLearner
        if set(args) != {"id", "limit"}:
            raise ValueError("invalid_learning_pass")

        def ask(prompt, schema=None):
            reply = self.adapter.wire.request("generate", {"prompt": prompt, "schema": schema})
            if type(reply) is not dict or set(reply) != {"text"}:
                raise ValueError("generation_reply_invalid")
            return reply["text"]
        # The host stops the process to cancel; a person never waits on a time budget.
        return GlpiLearner(self.journal, ask).run(identifier(args["id"]), args["limit"], max_seconds=0)

    def learn_held(self, args):
        """Cards the model proposed and could not prove, for the person to keep or refuse."""
        from glpi_learning import GlpiLearner
        if set(args) != {"limit"}:
            raise ValueError("invalid_learning_review")
        return self._review_visibility("glpi-learn-held", GlpiLearner(self.journal).review(args["limit"]))

    def learn_decide(self, args, keep):
        from glpi_learning import GlpiLearner
        if set(args) != {"id"}:
            raise ValueError("invalid_learning_decision")
        learner = GlpiLearner(self.journal)
        entry = learner._entry(args["id"])
        self._require_visible_references(entry)
        return learner.approve(entry["id"]) if keep else learner.reject(entry["id"])

    def status(self):
        pending = self._space_state()["pending"]
        if pending is not None:
            return {"schema": SCHEMA, "state": "erasure_pending", "scope": self.adapter.scope(), "erasurePending": True,
                "nextAction": "glpi-space-clear-plan", "counts": pending["counts"],
                "message": "L’effacement confirmé de cet espace a été interrompu. Son rappel et sa conservation restent suspendus jusqu’à la reprise explicite de l’effacement.",
                "conversation_model_required": False}
        engine = self._engine().status()
        return {"schema": SCHEMA, "state": "ready", "upstream_commit": UPSTREAM,
                "journal": self.journal.status(), "learning": self._learner().status(), "engine": engine,
                "conversation_model_required": False, "network": "not_used", "private": True,
                "encryption": "not_provided_by_kbza", "scope": self.adapter.scope(),
                "capabilities": {"history": True, "lexicalRecall": True, "vectorRecall": self.adapter.embeddings,
                    "rerank": self.adapter.rerank,
                    "extraction": True, "consolidation": True, "correction": True, "forget": True,
                    "vectorMaintenance": True, "backup": True, "backupVerification": True,
                    "backupRestore": False, "appliedConsolidationUndo": False, "explicitSpaceErasure": True,
                    "boundedSearch": sys.platform in ("linux", "darwin"), "conversationModelRequired": False},
                "available_actions": sorted(action for action in self.api.ACTION_KEYS if self.allowed(action))}

    @staticmethod
    def allowed(action):
        return not action.startswith(EXTERNAL_PREFIXES) and action not in EXTERNAL_ACTIONS

    @staticmethod
    def _help_contains_secret(encoded):
        from kbza_core.secret_filter import has_secret
        pending = [encoded]
        try:
            pending.append(json.loads(encoded))
        except json.JSONDecodeError:
            pass  # It remains opaque to the adapter; the host admits its schema.
        except RecursionError:
            raise ValueError("invalid_capture_source") from None
        while pending:
            value = pending.pop()
            if type(value) is str and has_secret(value):
                return True
            if type(value) is dict:
                pending.extend(value.keys()); pending.extend(value.values())
            elif type(value) is list:
                pending.extend(value)
        return False

    def capture(self, args):
        from kbza_core.conversation_import import Importer
        from kbza_core.conversation_journal import _now
        from kbza_core.secret_filter import redact
        required = {"conversation", "turn", "question", "answer", "model", "sources"}
        if type(args) is not dict or set(args) - {"learn"} != required or type(args.get("learn", True)) is not bool:
            raise ValueError("invalid_capture")
        learn = args.get("learn", True)
        conversation, turn = identifier(args["conversation"]), identifier(args["turn"])
        state = self._space_state()
        if state["pending"] is not None:
            raise ValueError("scope_erasure_incomplete")
        if digest(conversation) in state["deletedConversations"]:
            raise ValueError("conversation_was_deleted")
        question, q_secrets = redact(text(args["question"], MAX_TURN))
        answer, a_secrets = redact(text(args["answer"], MAX_TURN, empty=True))
        model = text(args["model"], 400)
        sources = args["sources"]
        if type(sources) is not list or len(sources) > 40:
            raise ValueError("invalid_capture_sources")
        for source in sources:
            if (type(source) is not dict or not {"key", "ticket", "document"} <= set(source)
                    or set(source) - {"key", "ticket", "document", "conversation", "help"}
                    or any(type(value) is not str or len(value) > 3000 or "\0" in value for value in source.values())):
                raise ValueError("invalid_capture_source")
            # A receipt contains literal source text. Redacting it would break
            # its exact-passage proof, so refuse the complete capture before
            # appending events, source receipts or any learned proposal.
            if source.get("help") and self._help_contains_secret(source["help"]):
                raise ValueError("capture_source_contains_secret")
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

    @staticmethod
    def _public_sources(sources):
        # The host alone revalidates these opaque help receipts against the
        # current GLPI identity, publication and exact passage. Their private
        # lookup details must never leave the host callback through UI results.
        return [{key: value for key, value in source.items() if key != "help"} for source in sources]

    @staticmethod
    def _latest_correction(ids, relations, visible):
        """Follow registered replacement links only. The last human declaration wins over earlier versions."""
        targets = set(ids)
        latest = None
        visited = set()
        while targets:
            links = [link for link in relations if link["target"]["id"] in targets and link["relation"] == "replaces"]
            if not links:
                break
            latest = max(links, key=lambda link: link["sequence"])
            key = latest["source"]["id"]
            if key in visited or key not in visible or latest["target"]["id"] not in visible:
                return False
            visited.add(key)
            targets = {key}
        return latest

    @staticmethod
    def _correction_label(relation, replacement):
        return ("Correction déclarée le " + relation["recorded_at"][:10] + " · " + replacement["text"][:1200]
                + ("…" if len(replacement["text"]) > 1200 else "") + " · À vérifier dans le passage " + replacement["id"] + ".")

    def recall(self, args):
        self.configure()
        self.adapter.last_search = {}
        query = text(args.get("query"), 2000)
        from kbza_core.conversation_revisions import ConversationRevisions
        alternatives = args.get("aliases", [])
        if type(alternatives) is not list or len(alternatives) > 3:
            raise ValueError("invalid_local_vocabulary")
        engine = self._engine()
        packet = engine.context(query, max_chars=16000, limit=12)
        comparisons = set(self.adapter.last_search.get("comparedIds", []))
        compared = self.adapter.last_search.get("embeddingCompleted", False) and self.adapter.last_search.get("vectorsScanned", 0) > 0
        # FTS can require every query word. Search the validated alternative separately so the
        # original spelling is not mandatory in a passage that uses only the local abbreviation.
        results = list(packet.get("sources", []))
        for alias in dict.fromkeys(text(item, 80) for item in alternatives):
            if any(re.search(r"(?<!\w)" + re.escape(alias) + r"(?!\w)", source["text"], flags=re.IGNORECASE) for source in results):
                continue
            alternate = engine.context(alias, max_chars=6000, limit=4)
            if alternate["revision_graph"] != packet["revision_graph"]:
                raise ValueError("conversation_revision_graph_changed")
            results.extend(alternate.get("sources", []))
            comparisons.update(self.adapter.last_search.get("comparedIds", []))
            compared |= self.adapter.last_search.get("embeddingCompleted", False) and self.adapter.last_search.get("vectorsScanned", 0) > 0
        originals, records = {}, []
        for source in results:
            record = self.journal.read_record(source["record_type"], source["id"], source["revision"], source["sha256"])
            if record["id"] in originals:  # Same verified hit from a local abbreviation.
                continue
            originals[record["id"]] = record
            records.append(source)
        # Native GLPI capture gives the question and its answer the same turn prefix.
        # A neighbour from a different turn, even in the same session, is never attached as its answer.
        partners = {}
        for record in list(originals.values()):
            if record["record_type"] != "event" or not re.fullmatch(r"glpi:[a-f0-9]{64}:(?:user|assistant)", record["id"]):
                continue
            role = "assistant" if record["role"] == "user" else "user"
            other = record["id"].rsplit(":", 1)[0] + ":" + role
            try:
                peer = originals.get(other) or self.journal.read_record("event", other)
            except ValueError:
                continue
            if peer["session_id"] == record["session_id"] and peer["role"] == role and peer["text"] != "[oublié]":
                partners[record["id"]] = other
                originals[other] = peer
        context = ConversationRevisions(self.journal).context(list(originals.values()), limit=16)
        if context["revision"] != packet["revision_graph"]:
            raise ValueError("conversation_revision_graph_changed")
        allowed = self._visible_records(context["records"])
        kept = [source for source in records if source["id"] in allowed]
        notices = {}
        for relation in context["relations"]:
            target, replacement = relation["target"]["id"], relation["source"]["id"]
            if target not in allowed or replacement not in allowed:
                kept = [source for source in kept if source["id"] not in {target, replacement}]
                continue
            notices.setdefault(target, []).append("Déclaration " + ("remplacée" if relation["relation"] == "replaces" else "contestée")
                + " par le passage " + replacement + ". Ne pas la présenter comme actuelle sans cette correction.")
            notices.setdefault(replacement, []).append("Correction déclarée du passage " + target + ", sans validation automatique de vérité.")
        verified = {row["id"]: row for row in context["records"] if row["id"] in allowed}
        revised = []
        for source in kept:
            source["correctionNotice"] = " ".join(notices.get(source["id"], []))
            record = self.journal.read_record(source["record_type"], source["id"], source["revision"], source["sha256"])
            events = [record] if record["record_type"] == "event" else [self.journal.read_record("event", item["event_id"]) for item in record["sources"]]
            source["conversation"] = events[0]["session_id"] if events else ""
            targets = [source["id"], *(event["id"] for event in events)]
            peer = verified.get(partners.get(source["id"]))
            if peer:
                targets.append(peer["id"])
            latest = self._latest_correction(targets, context["relations"], verified)
            if latest is False or context["warnings"] or source.get("correction_links_complete") is False:
                continue
            if latest:
                ref = latest["source"]
                replacement = self.journal.read_record(ref["record_type"], ref["id"], ref["revision"], ref["sha256"])
                if replacement["record_type"] != "event" or replacement["role"] != "user":
                    continue
                source["currentCorrection"] = self._correction_label(latest, replacement)
                source["correctionNotice"] = "Conseil remplacé. " + source["currentCorrection"]
                source["correctedAt"] = latest["recorded_at"]
                events.append(replacement)
            elif peer and not source["correctionNotice"] and peer["id"] not in notices:
                source["turnPeer"] = {"role": peer["role"], "text": peer["text"][:600] + ("…" if len(peer["text"]) > 600 else "")}
                events.append(peer)
            revised.append(source)
            source["references"] = [{"conversation": event["session_id"], "id": event["id"], "revision": event["revision"],
                "sha256": event["sha256"], "graph": context["revision"]} for event in events]
        if context["revision"] != self._revision_graph():
            raise ValueError("conversation_revision_graph_changed")
        kept = sorted(revised, key=lambda source: not source.get("currentCorrection"))
        # Never pass the original packet text: it can contain a withheld source.
        return {"schema": SCHEMA, "sources": kept, "withheld": len(records) - len(kept),
                "backend": packet.get("backend"), "warnings": packet.get("warnings", []),
                "revisionGraph": context["revision"], "vectorComparison": bool(compared),
                "comparedIds": list(dict.fromkeys(row["id"] for row in kept if row["id"] in comparisons)),
                "rerank": self.adapter.last_search.get("rerank", ""),
                "truth": "not_assessed", "network": "not_used"}

    def _visible_records(self, records):
        candidates = []
        refs_by_id = {}
        for record in records:
            refs = self._sources_of(record)
            if refs is not None:
                refs_by_id[record["id"]] = refs
                candidates.append({"id": record["id"], "sources": refs})
        visible = []
        for start in range(0, len(candidates), 50):
            selected = self.adapter.wire.request("visible", {"candidates": candidates[start:start + 50]})
            if type(selected) is not list or any(type(value) is not str for value in selected):
                raise ValueError("visibility_reply_invalid")
            visible.extend(selected)
        return {key: refs_by_id[key] for key in visible if key in refs_by_id}

    def _history_visibility(self, records):
        from kbza_core.conversation_revisions import ConversationRevisions
        # A window can start at the assistant reply. Inspect its paired premise even then,
        # without disclosing any additional content to the caller.
        originals = {row["id"]: row for row in records}
        previous = {}
        for record in records:
            if not re.fullmatch(r"glpi:[a-f0-9]{64}:assistant", record["id"]):
                continue
            key = record["id"].rsplit(":", 1)[0] + ":user"
            try:
                parent = originals.get(key) or self.journal.read_record("event", key)
            except ValueError:
                continue
            if parent["session_id"] == record["session_id"] and parent["text"] != "[oublié]":
                previous[record["id"]] = key
                originals[key] = parent
        context = ConversationRevisions(self.journal).context(list(originals.values()), limit=16)
        visible = self._visible_records(context["records"])
        notices = {}
        for relation in context["relations"]:
            target, replacement = relation["target"]["id"], relation["source"]["id"]
            if target not in visible or replacement not in visible:
                visible.pop(target, None); visible.pop(replacement, None)
                continue
            notices.setdefault(target, []).append("Déclaration " + ("remplacée" if relation["relation"] == "replaces" else "contestée")
                + " par le passage " + replacement + ". Consulter cette correction avant de présenter la déclaration comme actuelle.")
            notices.setdefault(replacement, []).append("Correction déclarée du passage " + target + ", sans validation automatique de vérité.")
        by_id = {row["id"]: row for row in context["records"]}
        for record in records:
            latest = self._latest_correction([record["id"], previous.get(record["id"])], context["relations"], visible)
            if latest is False:
                visible.pop(record["id"], None)
            elif latest:
                replacement = by_id[latest["source"]["id"]]
                notices[record["id"]] = ["Conseil remplacé. " + self._correction_label(latest, replacement)]
        if context["warnings"]:
            for record in records:
                notices.setdefault(record["id"], []).append("Liens de correction partiellement examinés ; ne pas déduire l’état actuel du seul passage.")
        return visible, {key: " ".join(value) for key, value in notices.items()}, context["revision"]

    @staticmethod
    def _record_references(value):
        """References are structural fields, never identifiers guessed from prose."""
        found = set()
        pending = [value]
        while pending:
            item = pending.pop()
            if type(item) is list:
                pending.extend(item)
            elif type(item) is dict:
                if item.get("record_type") in {"event", "learning"} and type(item.get("id")) is str:
                    found.add((item["record_type"], item["id"]))
                for key, kind in (("event_id", "event"), ("learning_id", "learning")):
                    if type(item.get(key)) is str:
                        found.add((kind, item[key]))
                if type(item.get("event_ids")) is list:
                    found.update(("event", key) for key in item["event_ids"] if type(key) is str)
                pending.extend(item.values())
            if len(found) > 500:
                raise ValueError("source_visibility_budget_exceeded")
        return found

    def _visible_references(self, references):
        records = []
        for kind, key in references:
            try:
                record = self.journal.read_record(kind, key)
                if record["text"] != "[oublié]":
                    records.append(record)
            except ValueError:
                continue
        visible = self._visible_records(records)
        return {(record["record_type"], record["id"]) for record in records if record["id"] in visible}

    def _require_visible_references(self, value):
        references = self._record_references(value)
        if references and references != self._visible_references(references):
            raise ValueError("conversation_source_unavailable")

    def _review_visibility(self, action, value):
        field = {"learn-review": "items", "glpi-learn-held": "pending", "memory-views": "cards",
                 "consolidation-status": "plans"}.get(action)
        if field is None:
            self._require_visible_references(value)
            return value
        rows = value.get(field, [])
        references = [self._record_references(row) for row in rows]
        visible = self._visible_references(set().union(*references))
        kept = [row for row, refs in zip(rows, references) if refs and refs <= visible]
        if action in {"memory-views", "learn-review"} and kept:
            from kbza_core.conversation_revisions import ConversationRevisions
            revisions = ConversationRevisions(self.journal)
            if revisions.status()["relation_count"]:
                reviewed = []
                for item in kept:
                    refs = self._record_references(item)
                    originals = [self.journal.read_record(kind, key) for kind, key in refs]
                    context = revisions.context(originals, limit=16)
                    # Preserve the signed quote. Rebuild only its current display, with rights verified again.
                    if context["warnings"]:
                        continue
                    if context["relations"]:
                        permitted = self._visible_records(context["records"])
                        ids = {key for kind, key in refs}
                        ids.update(ref["event_id"] for row in originals if row["record_type"] == "learning" for ref in row["sources"])
                        latest = self._latest_correction(ids, context["relations"], permitted)
                        if latest is False:
                            continue
                        if latest:
                            replacement = next(row for row in context["records"] if row["id"] == latest["source"]["id"])
                            item = {**item, "correctionNotice": "Conseil remplacé. " + self._correction_label(latest, replacement)}
                    reviewed.append(item)
                kept = reviewed
        return {**value, field: kept, "withheld": len(rows) - len(kept), "visibility": "source_rights_revalidated"}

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
                "retained": True, "learning": "per_message", "deletePreview": True})
        return {"sessions": items, "after": page["next_before"], "hasMore": page["next_before"] is not None}

    def conversation_read(self, args):
        if set(args) - {"conversation", "after", "before", "anchor", "limit"} or sum(bool(args.get(name)) for name in ("after", "before", "anchor")) > 1:
            raise ValueError("invalid_conversation_read")
        conversation = identifier(args.get("conversation"))
        limit = min(40, max(1, args.get("limit", 40)))
        maximum = 64000
        cursor = {}
        direction = "before" if args.get("before") else "after"
        if args.get(direction):
            encoded = text(args[direction], 2000)
            cursor = json.loads(base64.urlsafe_b64decode(encoded.encode()).decode())
            if type(cursor) is not dict or set(cursor) != {"scope", "conversation", direction, "offset", "event"}:
                raise ValueError("invalid_conversation_cursor")
            if cursor["scope"] != self.adapter.scope() or cursor["conversation"] != conversation:
                raise ValueError("conversation_cursor_wrong_scope")
            if type(cursor[direction]) is not int or cursor[direction] < 0 or type(cursor["offset"]) is not int or cursor["offset"] < 0:
                raise ValueError("invalid_conversation_cursor")
        anchor = identifier(args["anchor"]) if args.get("anchor") else None
        anchor_sequence = None
        with self.journal._connection() as db:
            if anchor:
                target = None if db is None else db.execute("SELECT sequence FROM events WHERE session_id=? AND event_id=?", (conversation, anchor)).fetchone()
                if target is None:
                    raise ValueError("conversation_anchor_unavailable")
                anchor_sequence = target["sequence"]
                preceding = db.execute("SELECT sequence FROM events WHERE session_id=? AND sequence<? ORDER BY sequence DESC LIMIT ?",
                    (conversation, anchor_sequence, limit // 2)).fetchall()
                cursor["after"] = (preceding[-1]["sequence"] if preceding else anchor_sequence) - 1
            elif direction == "before":
                if db is None:
                    raise ValueError("conversation_cursor_changed")
                boundary = db.execute("SELECT sequence,length(content) AS chars FROM events WHERE session_id=? AND event_id=?", (conversation, cursor["event"])).fetchone()
                if boundary is None or boundary["sequence"] != cursor["before"] or cursor["offset"] > boundary["chars"]:
                    raise ValueError("conversation_cursor_changed")
                if cursor["offset"]:
                    end = cursor["offset"]
                    cursor["after"] = boundary["sequence"] - 1
                    cursor["offset"] = max(0, end - maximum)
                    maximum, limit = end - cursor["offset"], 1
                else:
                    previous = db.execute("SELECT sequence,event_id,length(content) AS chars FROM events WHERE session_id=? AND sequence<? ORDER BY sequence DESC LIMIT ?",
                        (conversation, boundary["sequence"], limit)).fetchall()
                    if not previous:
                        raise ValueError("conversation_cursor_changed")
                    remaining, selected, offset = maximum, [], 0
                    for row in previous:
                        selected.append(row)
                        if row["chars"] > remaining:
                            offset = row["chars"] - remaining
                            remaining = 0
                            break
                        remaining -= row["chars"]
                        if remaining == 0:
                            break
                    cursor.update(after=selected[-1]["sequence"] - 1, event=selected[-1]["event_id"], offset=offset)
                    maximum, limit = maximum - remaining, len(selected)
        page = self.journal.read(conversation, after=cursor.get("after", 0), content_offset=cursor.get("offset", 0),
            content_event_id=cursor.get("event"), limit=limit, max_chars=maximum)
        if anchor and not any(item["event_id"] == anchor for item in page["events"]):
            page = self.journal.read(conversation, after=anchor_sequence - 1, limit=limit, max_chars=maximum)
        records = [self.journal.read_record("event", item["event_id"], item["revision"], item["sha256"]) for item in page["events"]]
        visible, notices, revision_graph = self._history_visibility(records)
        messages = []
        for item in page["events"]:
            yes = item["event_id"] in visible and item["content"] != "[oublié]"
            messages.append({"id": item["event_id"], "sequence": item["sequence"], "role": item["role"], "content": item["content"] if yes else "",
                "at": item["recorded_at"], "sources": self._public_sources(visible.get(item["event_id"], [])), "withheld": not yes,
                "complete": item["content_is_full_event"], "offset": item["content_offset"], "totalChars": item["content_chars"],
                "correctionNotice": notices.get(item["event_id"], "") if yes else "", "revisionGraph": revision_graph,
                "reference": {"record_type": "event", "id": item["event_id"], "revision": item["revision"], "sha256": item["sha256"]}})
        after = None
        if page["has_more"]:
            after = base64.urlsafe_b64encode(canonical({"scope": self.adapter.scope(), "conversation": conversation,
                "after": page["next_after"], "offset": page["next_content_offset"] or 0,
                "event": page["next_content_event_id"]}).encode()).decode()
        before = None
        if page["events"]:
            first = page["events"][0]
            with self.journal._connection() as db:
                earlier = db.execute("SELECT 1 FROM events WHERE session_id=? AND sequence<? LIMIT 1", (conversation, first["sequence"])).fetchone()
            if earlier is not None or first["content_offset"]:
                before = base64.urlsafe_b64encode(canonical({"scope": self.adapter.scope(), "conversation": conversation,
                    "before": first["sequence"], "offset": first["content_offset"], "event": first["event_id"]}).encode()).decode()
        return {"id": conversation, "title": self._title(conversation), "messages": messages, "after": after,
            "hasMore": page["has_more"], "before": before, "hasBefore": before is not None, "anchor": anchor,
            "restorable": page["state"] == "found", "state": page["state"],
            "truth": "not_assessed", "ordering": "declared_sequence", "sequenceGaps": page["sequence_gaps"]}

    def conversation_search(self, args):
        if set(args) - {"query", "limit", "aliases"}:
            raise ValueError("invalid_conversation_search")
        found = self.recall({"query": args.get("query"), "aliases": args.get("aliases", [])})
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
                    "excerpt": _matched_excerpt(event["text"], args["query"], args.get("aliases", [])),
                    "complete": len(event["text"]) <= 2400,
                    "reference": {key: event[key] for key in ("record_type", "id", "revision", "sha256")},
                    "sources": self._public_sources(self._sources_of(event) or []), "truth": "not_assessed",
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
                # Verify the anchor in this existing snapshot. read_record()
                # would reopen the same journal while its transaction is held.
                anchor = self.journal._record(db, "event", identifier(args["event"]))
                sequence = db.execute("SELECT sequence FROM events WHERE event_id=?", (anchor["id"],)).fetchone()[0]
                rows = db.execute("SELECT event_id FROM events WHERE session_id=? AND sequence>=? ORDER BY sequence LIMIT 8",
                    (anchor["session_id"], max(1, sequence - 3))).fetchall()
            else:
                rows = list(reversed(db.execute("SELECT event_id FROM events WHERE session_id=? ORDER BY sequence DESC LIMIT 8",
                    (identifier(args["conversation"]),)).fetchall()))
        records = [self.journal.read_record("event", row["event_id"]) for row in rows]
        visible, notices, revision_graph = self._history_visibility(records)
        matches = [{"conversation": record["session_id"], "title": self._title(record["session_id"]),
            "message": record["id"], "role": record["role"], "at": record["recorded_at"],
            "excerpt": record["text"][:2400], "complete": len(record["text"]) <= 2400,
            "reference": {key: record[key] for key in ("record_type", "id", "revision", "sha256")},
            "sources": self._public_sources(visible[record["id"]]), "truth": "not_assessed", "revisionGraph": revision_graph,
            "correctionNotice": notices.get(record["id"], "")}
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

    def conversation_delete(self, args, preview=False):
        if set(args) - {"revision"} != {"conversation", "mode"} or args["mode"] != "all":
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
        if preview:
            return {"id": conversation, "revision": plan["revision"], "state": plan["state"],
                "impact": plan["impact"], "managed_backups_affected": plan["managed_backups_affected"]}
        if "revision" in args and args["revision"] != plan["revision"]:
            raise ValueError("conversation_deletion_preview_changed")
        if plan["state"] == "blocked":
            return {"deleted": False, "id": conversation, "state": "blocked", "blocking": plan.get("blocked", []),
                "nextAction": "glpi-space-clear-plan", "scopeWideActionRequiresSeparateConfirmation": True,
                "message": "Un passage de cette conversation est lié à une correction et ne peut pas être retiré seul. Aucun passage n’a été supprimé. Pour tout oublier, l’action distincte « Effacer tout cet espace » présente l’ensemble des conversations et connaissances concernées avant confirmation."}
        result = self.forgetting("forget-apply", {"payload": payload, "revision": plan["revision"]}, whole_session=conversation)
        with self.journal._connection(write=True) as db:
            db.execute("CREATE TABLE IF NOT EXISTS glpi_deleted_conversations(session_id TEXT PRIMARY KEY)")
            db.execute("INSERT OR IGNORE INTO glpi_deleted_conversations VALUES (?)", (conversation,))
            db.execute("UPDATE conversation_session_meta SET origin='excluded',title='Conversation oubliée' WHERE session_id=?", (conversation,))
        return {"deleted": True, "id": conversation, "events": len(rows), "impact": plan["impact"], "receipt": payload["id"],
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
            "continuation": "engine-run", "complete": receipt.get("remaining", 1) == 0, "conversation_model_required": False}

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
        from glpi_forgetting import CascadeForgetting

        class GlpiForgetting(CascadeForgetting):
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

            def _view(self, payload, order, blocked):
                view = super()._view(payload, order, blocked)
                # Same database snapshot as the forget plan. A consolidated card has exactly one learning id.
                events = [row for row in order if row["record_type"] == "event"]
                proposals = {row["id"] for row in order if row["record_type"] == "learning"}
                cards = self._summary_count
                sessions = {row["row"]["session_id"] for row in events}
                view["impact"] = {"messages": len(events), "conversations": len(sessions),
                    "derivedMessages": sum(bool(row["cascade"]) for row in events),
                    "proposals": len(proposals) - cards, "summaries": cards,
                    "corrections": sum(item["table"] == "conversation_revisions" for item in blocked),
                    "protected": bool(blocked)}
                return view

            def _blocking(self, db, order):
                # The KBZA view signature omits db. Count cards here on the same connection and transaction.
                proposals = {row["id"] for row in order if row["record_type"] == "learning"}
                self._summary_count = 0
                if proposals and db.execute("SELECT 1 FROM sqlite_master WHERE name='conversation_consolidation_cards'").fetchone():
                    self._summary_count = len(proposals.intersection(row[0] for row in db.execute("SELECT learning_id FROM conversation_consolidation_cards")))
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
        self._require_visible_references(args)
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
        if type(request) is not dict:
            raise ValueError("invalid_bridge_request")
        destructive = request.get("action") in {"glpi-space-clear-plan", "glpi-space-clear-apply", "forget-apply", "glpi-conversation-delete", "glpi-rebuild", "glpi-purge-derived"}
        with self._space_lock(exclusive=destructive):
            if self._space_state()["pending"] is not None and request.get("action") not in {"glpi-status", "glpi-space-clear-plan", "glpi-space-clear-apply"}:
                raise ValueError("scope_erasure_incomplete")
            return self._operate(request)

    def _operate(self, request):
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
            "glpi-conversation-delete": self.conversation_delete,
            "glpi-conversation-delete-plan": lambda value: self.conversation_delete(value, preview=True),
            "glpi-consolidation-draft": self.consolidation_draft,
            "glpi-rebuild": self.rebuild, "glpi-purge-derived": self.purge_derived, "glpi-conversation-window": self.conversation_window,
            "glpi-conversation-current": self.conversation_current,
            "glpi-learn-run": self.learn_run, "glpi-learn-held": self.learn_held,
            "glpi-learn-keep": lambda value: self.learn_decide(value, keep=True),
            "glpi-learn-refuse": lambda value: self.learn_decide(value, keep=False),
            "glpi-space-clear-plan": self.space_clear_plan, "glpi-space-clear-apply": self.space_clear_apply}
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
            return self._review_visibility(action, getattr(self._learner(), action[6:])(**args))
        if action.startswith("forget-"):
            return self.forgetting(action, args)
        if action == "consolidation-apply":
            # Keep chat latency bounded: the host schedules the native vector
            # projection after the durable core transaction, not in this call.
            from kbza_core.conversation_workflows import ConversationWorkflows
            self._require_visible_references(args)
            result = ConversationWorkflows(self.journal).consolidation_apply(**args)
            return {**result, "projection": {"state": "pending" if self.adapter.embeddings else "lexical"}}
        self._require_visible_references(args)
        return self._review_visibility(action, self.api.request(self.adapter, request))


def answer(api, home, wire, request):
    """One operation, in the space this very request names."""
    fields = {"schema", "id", "scope", "embeddings", "rerank", "action", "arguments"}
    if (type(request) is not dict or set(request) != fields or request["schema"] != SCHEMA
            or type(request["embeddings"]) is not bool or type(request["rerank"]) is not bool):
        raise ValueError("invalid_bridge_request")
    adapter = GlpiAdapter(home, request["scope"], wire, request["embeddings"], request["rerank"])
    operation = {"action": request["action"], "arguments": request["arguments"]}
    if request["action"] == "glpi-capture":
        # A second window may be creating the same journal: a turn sent again is stored once.
        for pause in (0.05, 0.3):
            try:
                return Bridge(adapter, api).operate(operation)
            except ValueError as error:
                if str(error) != "journal_storage_unavailable":
                    raise
                time.sleep(pause)
    return Bridge(adapter, api).operate(operation)


def failure(error):
    # Exception messages can contain a source or pathname. Fixed codes only.
    known = isinstance(error, ValueError) and re.fullmatch(r"[a-z][a-z0-9_]{0,100}", str(error))
    return str(error) if known else type(error).__name__


def main():
    parser = argparse.ArgumentParser(description="GLPI Pilot local KBZA bridge")
    parser.add_argument("--upstream", required=True)
    parser.add_argument("--home", required=True)
    args = parser.parse_args()
    api, unavailable = None, None
    try:
        # All automatic external activity is absent. Product modules only open
        # explicit local sources; this adapter supplies no remote capability.
        begin = prepare_process(args.home)
        api = load_upstream(args.upstream)
    except Exception as error:
        unavailable = failure(error)
    while True:
        wire = Wire()  # Callback numbers and their budget start again with each request.
        try:
            request = wire.read()
        except ValueError:
            return 0  # The host closed its side, or sent what cannot be a request.
        reply = {"schema": SCHEMA, "kind": "result", "id": request.get("id") if type(request) is dict else None}
        try:
            if unavailable:
                raise ValueError(unavailable)
            begin()
            wire.write({**reply, "ok": True, "result": answer(api, args.home, wire, request)})
        except Exception as error:
            if not wire.broken:
                wire.write({**reply, "ok": False, "error": failure(error)})
        if wire.broken or unavailable:
            return 2


if __name__ == "__main__":
    raise SystemExit(main())
