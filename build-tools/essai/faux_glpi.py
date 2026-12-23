"""Petit GLPI 9.5 fictif sur 127.0.0.1, repris de tests/RelaisLiveChecks/HarnessJourney.cs : une liste, trois tickets clos, rien d'autre."""
import html, re, threading, urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

TICKETS = [("42", "VPN coupé en télétravail", "Le VPN coupe toutes les dix minutes.", "Le client VPN a été relancé puis réinstallé en version 7."),
           ("77", "Imprimante bloquée", "Rien ne sort.", "Le bac a été vidé."),
           ("58", "Badge refusé au portillon nord", "Le badge est refusé depuis ce matin.", "Réencodage du badge depuis le poste d’accueil.")]
HEADER = "<div id='header_top'>Profil Technicien · Entité Nord</div><a href='logout.php'>Déconnexion</a>"
seen = []
h = html.escape

def select(name, selected, options):
    return f"<select name='{h(name)}'>" + "".join(f"<option value='{h(k)}' {'selected' if k == selected else ''}>{h(v)}</option>" for k, v in options) + "</select>"

def entry(kind, text):
    return f"<div class='h_item'><div class='h_content {kind}'><div class='rich_text_container'>{h(text)}</div></div></div>"

def page(target):
    url = urllib.parse.urlsplit(target); query = dict(urllib.parse.parse_qsl(url.query, keep_blank_values=True))
    if url.path.endswith("/front/ticket.form.php"):
        found = [t for t in TICKETS if t[0] == query.get("id")]
        if not found: return 404, "Introuvable"
        number, title, problem, solution = found[0]
        return 200, (f"<!doctype html><meta charset=utf-8><title>Ticket {number}</title>{HEADER}<div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id={number}'>"
            f"<input type=hidden name=id value='{number}'><label for=name>Titre</label><input id=name name=name value='{h(title)}'></form>"
            f"<div class='timeline_history'>{entry('ITILContent', problem)}{entry('ITILFollowup', 'Suivi du technicien.')}{entry('ITILSolution', solution)}</div></div>")
    if not url.path.endswith("/front/ticket.php"): return 404, "Introuvable"
    part = lambda i, name: query.get(f"criteria[{i}][{name}]", "")
    count = max([1] + [int(m.group(1)) + 1 for m in (re.fullmatch(r"criteria\[(\d+)\]\[field\]", k) for k in query) if m])
    controls, rows = "", TICKETS
    for i in range(count):
        prefix, field, value = f"criteria[{i}]", part(i, "field"), part(i, "value")
        if not field: field, value = "12", "notold"
        controls += select(prefix + "[field]", field, [("1", "Titre"), ("2", "ID"), ("12", "Statut")])
        if i: controls += select(prefix + "[link]", part(i, "link"), [("AND", "Et")])
        controls += select(prefix + "[searchtype]", part(i, "searchtype") or "equals", {"1": [("contains", "contient")], "2": [("contains", "est")]}.get(field, [("equals", "est")]))
        controls += (select(prefix + "[value]", value, [("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("5", "Résolu"), ("6", "Clos")]) if field == "12"
            else f"<input name='{prefix}[value]' value='{h(value)}'>")
        if field == "1": rows = [t for t in rows if value.lower() in t[1].lower()]
        if field == "2": rows = [t for t in rows if t[0] == value]
        if field == "12" and value in ("notold", "5"): rows = []
    return 200, (f"<!doctype html><meta charset=utf-8><title>Tickets</title>{HEADER}<form name=searchformticket method=get action='ticket.php'>{controls}"
        "<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"
        f"<form data-search-itemtype=Ticket data-start=0 data-limit=30 data-count={len(rows)}><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th></tr></thead><tbody>"
        + "".join(f"<tr><td><a href='ticket.form.php?id={t[0]}'>{h(t[1])}</a></td><td>Clos</td></tr>" for t in rows) + "</tbody></table></form>")

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        seen.append(self.path); status, body = page(self.path); data = body.encode("utf-8")
        self.send_response(status); self.send_header("Content-Type", "text/html; charset=utf-8"); self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data)
    def do_POST(self): seen.append("POST " + self.path); self.send_response(405); self.end_headers()
    def log_message(self, *args): pass

def start(port):
    server = ThreadingHTTPServer(("127.0.0.1", port), Handler); threading.Thread(target=server.serve_forever, daemon=True).start(); return server
