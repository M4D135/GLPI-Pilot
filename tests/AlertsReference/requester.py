"""Exercise the published requester module in a real DOM, with an inert host."""
from base64 import b64encode
from pathlib import Path
import os
import subprocess
import tempfile

from compare import git, PIN, ROOT, HERE


def module(source):
    return "data:text/javascript;base64," + b64encode(source.encode()).decode()


def source(name):
    return git("show", PIN + ":web/js/" + name + ".js").decode()


def main():
    ui = module(source("ui"))
    words = module(source("pages/assistant/mots").replace("../../ui.js", ui))
    host = module("""
        export const talk = {}, activeKey = () => 'one', sessionScope = s => s.scope;
        export const citedSources = () => [], withoutTickets = text => text;
        export const stoppedText = () => 'arrêt', notice = text => {
          const p = document.createElement('p'); p.textContent = text; return p;
        };
        export function ticketDraftEditor() { throw Error('unexpected ticket write'); }
    """)
    page = source("pages/assistant/demandeur")
    for path in ["../relais-ticket-draft.js", "./question.js", "./reponse.js", "./carnet.js"]:
        page = page.replace("'" + path + "'", "'" + host + "'")
    page = module(page.replace("../../ui.js", ui).replace("./mots.js", words))
    run = (HERE / "requester.mjs").read_text(encoding="utf-8")
    run = run.replace("@guide@", page).replace("@state@", host)
    html = """<!doctype html><meta charset="utf-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' data:">
    <body><script type=module>""" + run + "</script>"
    out = ROOT / "rust/target"
    out.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="requester-", dir=out) as folder:
        doc = Path(folder) / "index.html"
        doc.write_text(html, encoding="utf-8")
        result = subprocess.run([os.environ["GLPI_TEST_CHROMIUM"], "--headless", "--no-first-run",
            "--disable-extensions", "--disable-background-networking", "--disable-sync",
            "--disable-component-update", "--dump-dom", "--user-data-dir=" + str(Path(folder) / "profile"),
            doc.as_uri()], capture_output=True, check=True)
        if b"<body>REQUESTER PASS</body>" not in result.stdout:
            raise RuntimeError("Published requester failed: " + result.stdout[-130:].decode(errors="replace"))
    print("REQUESTER PASS", PIN, "• single step, four draft paths, warning retained")


if __name__ == "__main__":
    main()
