"""One prepared component and one initialized process, shared by the KBZA checks.

GLPI_KBZA_SOURCE names the pinned sources, or GLPI_KBZA_COMPONENT a component that is
already built. On Windows windows/qualify.py runs these checks in a private folder, with
the delivered Python: it has no network module, so nothing here may import asyncio.
"""
import atexit
from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

import glpi_bridge as bridge

_state = {}


def component():
    if "component" not in _state:
        _state["begin"] = bridge.prepare_process(tempfile.gettempdir())
        if os.environ.get("GLPI_KBZA_COMPONENT"):
            _state["component"] = Path(os.environ["GLPI_KBZA_COMPONENT"])
            return _state["component"]
        if not os.environ.get("GLPI_KBZA_SOURCE"):
            raise RuntimeError("GLPI_KBZA_SOURCE is required; do not report skipped KBZA checks as passing.")
        folder = Path(tempfile.mkdtemp(prefix="kbza-checks-"))
        atexit.register(shutil.rmtree, folder, True)
        import prepare
        terms = folder / "private-terms.txt"
        terms.write_text("example\tNom-Inventé-Pour-Cet-Essai\n", encoding="utf-8")
        prepare.build(os.environ["GLPI_KBZA_SOURCE"], folder / "component", terms)
        _state["component"] = folder / "component"
    return _state["component"]


def api():
    if "api" not in _state:
        _state["api"] = bridge.load_upstream(component() / "upstream")
    return _state["api"]


def whole(path):
    """The folder as the application names it on Windows: a form without any length limit."""
    return Path("\\\\?\\" + os.path.realpath(path)) if sys.platform == "win32" else path


@contextmanager
def replaced(target, name, value):
    original = getattr(target, name)
    setattr(target, name, value)
    try:
        yield
    finally:
        setattr(target, name, original)


class Service:
    """The real resident process, spoken to as the application does."""

    def __init__(self, home, pack=None):
        pack = pack or component()
        self.process = subprocess.Popen([sys.executable, "-I", "-B", str(pack / "glpi_bridge.py"), "--upstream",
            str(pack / "upstream"), "--home", str(whole(home))], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.wire = bridge.Wire(self.process.stdout, self.process.stdin)
        self.number, self.callbacks = 0, []

    def send(self, action, arguments, scope="1" * 64, **fields):
        self.number += 1
        self.wire.write({"schema": bridge.SCHEMA, "id": self.number, "scope": scope, "embeddings": False, "rerank": False,
                         "action": action, "arguments": arguments, **fields})

    def receive(self):
        while True:
            frame = self.wire.read()
            if frame["kind"] == "result":
                return frame
            self.callbacks.append(frame["id"])
            self.wire.write({"schema": bridge.SCHEMA, "id": frame["id"], "ok": True,
                             "result": [row["id"] for row in frame["arguments"]["candidates"]]})

    def ask(self, action, arguments, **fields):
        self.send(action, arguments, **fields)
        return self.receive()

    def result(self, action, arguments, **fields):
        reply = self.ask(action, arguments, **fields)
        if not reply["ok"]:
            raise AssertionError(action + ": " + reply["error"])
        return reply["result"]

    def capture(self, conversation, question, turn="t1", **fields):
        return self.ask("glpi-capture", {"conversation": conversation, "turn": turn, "question": question,
            "answer": "Réponse d’essai.", "model": "sans-modele", "sources": [], "learn": False}, **fields)

    def close(self):
        self.process.stdin.close()
        self.process.stdout.close()
        return self.process.wait(30)
