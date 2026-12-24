"""Learning rules checked with a scripted model and invented sentences; no real model runs."""
from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import tempfile
import unittest

import fixture
import glpi_bridge as bridge


class Host:
    """Shows every source and answers `generate` as the test decided."""
    def __init__(self):
        self.readable, self.verdict, self.role, self.shown = True, "supported", "user", []

    def request(self, action, args):
        if action == "visible":
            return [row["id"] for row in args["candidates"]]
        from spark_learning import INSTRUCTION, VERIFICATION
        prompt = args["prompt"]
        if prompt.startswith(VERIFICATION):
            cards = json.loads(prompt[len(VERIFICATION):])
            return {"text": json.dumps({"verdicts": [{"card": card["card"], "verdict": self.verdict} for card in cards]})}
        if not self.readable:
            return {"text": "Voici mes notes : tout va bien."}
        events = json.loads(prompt[len(INSTRUCTION):])["events"]
        self.shown.extend(event["content"] for event in events)
        source = next(event for event in events if event["role"] == self.role)
        return {"text": json.dumps({"items": [{"kind": "procedure", "text": "Fiche : " + source["content"][:40],
            "sources": [{"event_id": source["event_id"], "quote": source["content"][:60]}]}]})}


class Learning(unittest.TestCase):
    def setUp(self):
        api = fixture.api()
        import glpi_learning
        rested = glpi_learning.GlpiLearner.__init__
        self.addCleanup(setattr, glpi_learning.GlpiLearner, "__init__", rested)
        # The conversations of these checks are already at rest.
        glpi_learning.GlpiLearner.__init__ = lambda learner, journal, ask=None: rested(
            learner, journal, ask, lambda: datetime.now(timezone.utc) + timedelta(days=1))
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.model = Host()
        self.host = bridge.Bridge(bridge.GlpiAdapter(self.temp.name, "1" * 64, self.model), api)

    def ask(self, action, **arguments):
        return self.host.operate({"action": action, "arguments": arguments})

    def capture(self, conversation, question, turn="t1", learn=True):
        self.ask("glpi-capture", conversation=conversation, turn=turn, question=question, answer="Réponse de l’assistant, assez longue.",
                 model="sans-modele", sources=[], learn=learn)

    def learn(self, number=1):
        return self.ask("glpi-learn-run", id="pass-%d" % number, limit=5)

    def cards(self):
        return [card["text"] for card in self.ask("memory-views", view="procedure")["cards"]]

    def leftovers(self, word):
        return [path.name for path in Path(self.temp.name).rglob("*") if path.is_file() and word.encode() in path.read_bytes()]

    def test_a_first_start_holds_nothing_to_review(self):
        self.assertEqual(self.ask("glpi-learn-held", limit=20)["pending_total"], 0)
        self.assertEqual(self.learn()["windows_processed"], 0)

    def test_an_unreadable_reply_is_asked_again_and_a_later_window_does_not_hide_it(self):
        for turn in range(8):  # Two windows of twelve events.
            self.capture("c1", "Étape %d : vérifier le bac du copieur." % turn, "t%d" % turn)
        self.model.readable = False
        self.assertEqual(self.learn(1)["windows_refused"], 1)
        self.model.readable = True
        self.assertEqual(self.learn(2)["cards_applied"], 1)
        self.assertEqual(self.learn(3)["cards_applied"], 1)
        self.assertEqual(self.learn(4)["windows_processed"], 0)
        self.assertEqual(len(self.cards()), 2)

    def test_three_unreadable_replies_stop_and_stay_visible(self):
        self.capture("c1", "Une phrase inventée à apprendre.")
        self.model.readable = False
        self.assertEqual([self.learn(number)["windows_processed"] for number in range(5)], [1, 1, 1, 0, 0])
        self.assertEqual(self.ask("glpi-learn-held", limit=20)["windows_unread"], 1)

    def test_an_answer_of_the_assistant_alone_teaches_nothing(self):
        self.capture("c1", "Le badge du site d’essai ne marche plus, une idée ?")
        self.model.role = "assistant"
        result = self.learn()
        self.assertEqual((result["cards_applied"], result["cards_dropped"]), (0, 1))

    def test_excluded_and_forgotten_turns_are_never_shown_to_the_model(self):
        self.capture("c1", "Ceci ne doit pas être appris.", learn=False)
        self.capture("c2", "Ceci sera oublié avant la lecture.")
        self.forget("c2")
        self.assertEqual(self.learn()["windows_processed"], 0)
        self.assertEqual(self.model.shown, [])

    def forget(self, conversation):
        plan = self.ask("glpi-conversation-delete-plan", conversation=conversation, mode="all")
        self.assertTrue(self.ask("glpi-conversation-delete", conversation=conversation, mode="all", revision=plan["revision"])["deleted"])
        return plan["impact"]

    def test_forgetting_a_conversation_takes_its_cards_and_leaves_the_others(self):
        self.capture("c1", "Pour vider la file, redémarrer LILASPOULE en premier.")
        self.capture("c2", "Pour le copieur du hall, vider le bac deux.")
        self.assertEqual(self.learn()["cards_applied"], 2)
        self.assertEqual(self.forget("c1")["summaries"], 1)
        self.assertEqual(self.leftovers("LILASPOULE"), [])
        self.assertEqual(self.cards(), ["Fiche : Pour le copieur du hall, vider le bac de"])

    def test_a_held_card_is_kept_refused_or_forgotten_with_its_conversation(self):
        self.model.verdict = "unsupported"
        for name, word in (("c1", "ROSEGARDE"), ("c2", "ROSEREFUS"), ("c3", "ROSEOUBLI")):
            self.capture(name, "Le code %s sert à cet essai inventé." % word)
        self.assertEqual(self.learn()["cards_quarantined"], 3)
        held = {card["session_id"]: card["id"] for card in self.ask("glpi-learn-held", limit=20)["pending"]}
        self.assertEqual(set(held), {"c1", "c2", "c3"})
        self.assertEqual(self.cards(), [])
        self.assertEqual(self.ask("glpi-learn-keep", id=held["c1"])["state"], "approved")
        self.assertEqual(self.ask("glpi-learn-refuse", id=held["c2"])["state"], "rejected")
        self.forget("c3")
        self.assertEqual(self.ask("glpi-learn-held", limit=20)["pending_total"], 0)
        self.assertEqual(len(self.cards()), 1)
        self.assertEqual(self.leftovers("ROSEOUBLI"), [])
        self.forget("c1")
        self.assertEqual((self.cards(), self.leftovers("ROSEGARDE")), ([], []))


if __name__ == "__main__":
    unittest.main()
