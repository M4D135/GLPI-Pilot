"""Learn from past conversations with the local model, inside the journal of the same space.

A derived class only: no upstream line is changed. The state, the attempts and the
cards waiting for the person live in the journal of the same space, so one file is
backed up, forgotten or erased. Nothing here starts by itself.
"""
import json

import spark_learning
from glpi_forgetting import HELD, WINDOWS, present
from kbza_core.conversation_forget import MARKER
from kbza_core.conversation_workflows import ConversationWorkflows

ATTEMPTS = 3
_TABLES = ("CREATE TABLE IF NOT EXISTS " + WINDOWS + "(id TEXT PRIMARY KEY,session_id TEXT NOT NULL,state TEXT NOT NULL,"
           "attempts INTEGER NOT NULL,entry TEXT NOT NULL)",
           "CREATE TABLE IF NOT EXISTS " + HELD + "(id TEXT PRIMARY KEY,session_id TEXT NOT NULL,entry TEXT NOT NULL,decision TEXT)")
# The upstream sizes are those of a server; a window must fit the context of a local model on a laptop.
spark_learning.WINDOW_EVENTS, spark_learning.WINDOW_BYTES, spark_learning.REST_SECONDS = 12, 9000, 2 * 3600


def _encoded(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True)


class LocalShelf:
    """Keeping a held card stores it in the journal of the same space; nothing is published."""
    name = "local_journal"

    def __init__(self, journal):
        self.journal = journal

    def publish(self, card, window):
        workflows, plan_id = ConversationWorkflows(self.journal), "kept:" + card["id"]
        plan = workflows.consolidation_plan({"id": plan_id, "session_id": window["session_id"],
                                             "event_ids": sorted({source["event_id"] for source in card["sources"]})})
        workflows.consolidation_apply(plan_id, plan["revision"], [spark_learning._local(card)])
        return {"state": "published", "note_id": plan_id, "supersedes": None, "detail": None}


class GlpiLearner(spark_learning.SparkLearner):
    def __init__(self, journal, ask=None, now=None):
        super().__init__(journal, ask, "glpi-local-model" if ask else "glpi-user", "journal", now=now, quarantine_path="journal")
        if ask is None:  # The person decides; a pass of the model never keeps a held card.
            self.publisher = LocalShelf(journal)

    def _load_state(self):
        with self.journal._connection() as db:
            if not present(db, WINDOWS):
                return {}
            state = {row["id"]: json.loads(row["entry"]) for row in db.execute("SELECT id,entry FROM " + WINDOWS)}
            state[spark_learning.REVIEW_KEY] = {row["id"]: json.loads(row["decision"]) for row in db.execute(
                "SELECT id,decision FROM " + HELD + " WHERE decision IS NOT NULL")}
            return state

    def _save_state(self, state):
        with self.journal._connection(write=True) as db:
            for statement in _TABLES:
                db.execute(statement)
            for key, entry in self._done(state).items():
                old = db.execute("SELECT entry,attempts FROM " + WINDOWS + " WHERE id=?", (key,)).fetchone()
                if old is None or old["entry"] != _encoded(entry):
                    db.execute("INSERT OR REPLACE INTO " + WINDOWS + " VALUES (?,?,?,?,?)", (key, entry["session_id"],
                               entry["state"], (old["attempts"] if old else 0) + 1, _encoded(entry)))
            for key, decision in (state.get(spark_learning.REVIEW_KEY) or {}).items():
                db.execute("UPDATE " + HELD + " SET decision=? WHERE id=?", (_encoded(decision), key))

    def _entries(self):
        with self.journal._connection() as db:
            return [json.loads(row["entry"]) for row in db.execute("SELECT entry FROM " + HELD + " ORDER BY rowid")] if present(db, HELD) else []

    def _quarantine(self, window, card, reason, detail=None):
        entry = {"id": spark_learning.quarantine_id(window["window_id"], card["text"]), "window_id": window["window_id"],
                 "session_id": window["session_id"], "reason": reason, "detail": detail, "at": self.now().isoformat(),
                 "project": None, "project_method": None,
                 **{key: card.get(key) for key in ("kind", "topic", "text", "sources", "valid_from", "supersedes_text", "actor")}}
        with self.journal._connection(write=True) as db:
            for statement in _TABLES:
                db.execute(statement)
            return db.execute("INSERT OR IGNORE INTO " + HELD + " VALUES (?,?,?,NULL)",
                              (entry["id"], entry["session_id"], _encoded(entry))).rowcount

    def _refused(self):
        with self.journal._connection() as db:
            return {row["id"]: row["attempts"] for row in db.execute(
                "SELECT id,attempts FROM " + WINDOWS + " WHERE state='refused'")} if present(db, WINDOWS) else {}

    def _pending(self, done=None):
        """An unreadable reply is asked again, three times at most, before it is shown as unread."""
        done = self._done(self._load_state()) if done is None else done
        again = {key for key, attempts in self._refused().items() if attempts < ATTEMPTS}
        windows = super()._pending({key: value for key, value in done.items() if key not in again})
        # One window of a conversation at a time: a later one would mark the refused one as read.
        first = {}
        for window in windows:
            first.setdefault(window["session_id"], window)
        return list(first.values())

    def _rows(self):
        """Turns the person excluded from learning, or forgot, are never shown to the model."""
        rows = super()._rows()
        with self.journal._connection() as db:
            excluded = {row["event_id"] for row in db.execute("SELECT event_id FROM glpi_capture_policy WHERE learn=0")} if present(db, "glpi_capture_policy") else set()
        return [row for row in rows if row["event_id"] not in excluded and row["content"] != MARKER]

    def _cards(self, items, events, masked=None):
        """A card must rest on the person's own words; an answer of the assistant proves nothing."""
        cards, dropped = super()._cards(items, events, masked)
        said = {event["event_id"] for event in events if event["role"] == "user"}
        kept = [card for card in cards if any(source["event_id"] in said for source in card["sources"])]
        return kept, dropped + len(cards) - len(kept)

    def review(self, limit=20):
        return {**super().review(limit), "windows_unread": sum(count >= ATTEMPTS for count in self._refused().values())}
