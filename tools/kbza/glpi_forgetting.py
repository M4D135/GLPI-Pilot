"""Forget a conversation together with everything that was consolidated from it.

A derived class only: no upstream line is changed. Upstream refuses to forget a
message that a consolidated card quotes, which left "erase the whole space" as the
only way out. The preview announces the cards; they leave in the same transaction.
"""
import json

from kbza_core.conversation_forget import Forgetting

PLANS, CARDS = "conversation_consolidation_plans", "conversation_consolidation_cards"
WINDOWS, HELD = "glpi_learning_windows", "glpi_learning_held"


def present(db, table):
    return db is not None and db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table,)).fetchone() is not None


class CascadeForgetting(Forgetting):
    _removing = False

    @staticmethod
    def _plans(db, order):
        if not present(db, PLANS):
            return []
        events = {row["id"] for row in order if row["record_type"] == "event"}
        cards = {row["id"] for row in order if row["record_type"] == "learning"}
        found = {row["id"] for row in db.execute("SELECT id,request FROM " + PLANS) if events & set(json.loads(row["request"])["event_ids"])}
        found.update(row["plan_id"] for row in db.execute("SELECT plan_id,learning_id FROM " + CARDS) if row["learning_id"] in cards)
        return sorted(found)

    def _affected(self, db, payload):
        order = super()._affected(db, payload)
        known = {row["id"] for row in order if row["record_type"] == "learning"}
        more = [row["learning_id"] for plan in self._plans(db, order) for row in db.execute(
            "SELECT learning_id FROM " + CARDS + " WHERE plan_id=?", (plan,)) if row["learning_id"] not in known]
        for start in range(0, len(more), 50):
            cascade = {**payload, "mode": "record", "targets": [{"record_type": "learning", "id": key} for key in more[start:start + 50]]}
            cascade.pop("passages", None)
            order.extend(dict(row, cascade=True) for row in super()._affected(db, cascade))
        return order

    def _blocking(self, db, order):
        if self._removing:
            db.execute("PRAGMA secure_delete=ON")
            plans, events = self._plans(db, order), {row["id"] for row in order if row["record_type"] == "event"}
            for plan in plans:
                db.execute("DELETE FROM " + CARDS + " WHERE plan_id=?", (plan,))
                db.execute("DELETE FROM " + PLANS + " WHERE id=?", (plan,))
            if present(db, HELD):
                for row in db.execute("SELECT id,entry FROM " + HELD).fetchall():
                    entry = json.loads(row["entry"])
                    if entry["window_id"] in plans or events & {source["event_id"] for source in entry["sources"]}:
                        db.execute("DELETE FROM " + HELD + " WHERE id=?", (row["id"],))
        return [row for row in super()._blocking(db, order) if row["table"] not in {PLANS, CARDS, WINDOWS, HELD}]

    def apply(self, payload, revision):
        self._removing = True
        try:
            return super().apply(payload, revision)
        finally:
            self._removing = False
