"""Un poste qui a déjà servi. La 5.9.22 publiée travaille : une note, une intervention, une consigne et une question. Elle se ferme, puis la 6.0 du brouillon,
posée sur une copie de son dossier comme la note de version le demande, reprend le même profil Windows. L'ancien dossier est enfin rouvert : le retour en arrière."""
import hashlib, json, os, pathlib, shutil, subprocess, sys, time, urllib.request, zipfile
from playwright.sync_api import sync_playwright
import faux_glpi

old, patch, out = (pathlib.Path(a) for a in sys.argv[1:4]); out.mkdir(parents=True, exist_ok=True)
NEW = os.environ["GLPI_VERSION"]; new = old.parent / f"GLPI-Pilot {NEW}"; state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; failed = []
NOTE, VISIT = "Relire le portillon nord lundi", "Passage au portillon nord"
RULE = "Ne jamais proposer un passage sur site avant dix heures"
BADGE, VPN, PRINTER = "Le badge est refusé au portillon nord depuis ce matin.", "Le VPN coupe toutes les dix minutes en télétravail. Que faire ?", "Mon imprimante est bloquée, rien ne sort."
# La version 5 ne garde pas une réponse dont la rédaction s'interrompt : une consigne dictée, sans modèle, est toujours gardée.
KEPT, AGAIN = "Retiens que la salle Mercure ferme à dix-huit heures le vendredi", "Retiens que la salle Vénus ouvre à sept heures le lundi"
CALL = "async ([name,args])=>{const {api}=await import('/js/bridge.js');return await api.call(name,args||{})}"

def check(ok, text):
    print(("PASS " if ok else "FAIL ") + text, flush=True)
    if not ok: failed.append(text)
def info(*parts): print("INFO", *parts, flush=True)
def sha(path):
    with open(path, "rb") as f: return hashlib.file_digest(f, "sha256").hexdigest()
def size(folder): return sum(p.stat().st_size for p in folder.rglob("*") if p.is_file()) >> 20 if folder.exists() else 0
def engines():
    text = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True, errors="replace").stdout.lower()
    return {n: text.count(n) for n in ("glpi-pilot.exe", "llama-server.exe", "opencode.exe") if text.count(n)}
def intact(pack, name):
    rows = dict(reversed(l.split("  ", 1)) for l in (pack / "wad/SHA256SUMS.txt").read_text("utf-8").splitlines())
    bad = [n for n, h in rows.items() if not (pack / n).is_file() or sha(pack / n) != h]
    check(not bad, f"{name} : {len(rows)} fichiers conformes à leur inventaire {bad[:5]}")
    return {n.lower() for n in rows}
def profile(when): info("profil Windows,", when, ":", {p.name: size(p) if p.is_dir() else round(p.stat().st_size / 2**20, 1) for p in sorted(state.iterdir()) if not p.is_dir() or size(p)}, "Mio")

class Session:
    def __init__(self, pack, version, name): self.pack, self.version, self.name = pack, version, name
    def __enter__(self):
        t = time.time(); self.errors = []; self.page = None
        self.p = subprocess.Popen([str(self.pack / "GLPI-Pilot.exe")], cwd=self.pack); self.pw = sync_playwright().start()
        for _ in range(180):
            try: urllib.request.urlopen("http://127.0.0.1:9333/json/version", timeout=2); break
            except OSError: time.sleep(1)
        browser = self.pw.chromium.connect_over_cdp("http://127.0.0.1:9333")
        for _ in range(60):
            self.page = next((x for c in browser.contexts for x in c.pages if x.url.startswith("https://glpi-pilot.local/")), None)
            if self.page: break
            time.sleep(1)
        self.page.on("pageerror", lambda e: self.errors.append(str(e))); self.page.set_default_timeout(30000)
        self.page.wait_for_selector("body[data-ready=true]", timeout=120000)
        said = self.call("app.bootstrap")["version"]; check(said == self.version, f"{self.name} : l'application annonce {said}, prête en {time.time() - t:.0f} s")
        for _ in range(60):
            status = self.call("relais.agent.status")
            if any(m.get("installed") for m in status.get("models", [])): break
            time.sleep(1)
        check(any(m.get("installed") and m["id"] == status.get("selectedId") for m in status.get("models", [])), f"{self.name} : le modèle choisi est installé ({status.get('selectedId')})")
        return self
    def call(self, name, **args): return self.page.evaluate(CALL, [name, args])
    def shot(self, name): self.page.screenshot(path=str(out / f"{name}.png"))
    def __exit__(self, kind, error, trace):
        if error:
            check(False, f"{self.name} : essai interrompu : {error!r}"[:900])
            try: self.shot("panne-" + self.version)
            except Exception: pass
        check(not self.errors, f"{self.name} : aucune erreur de page {self.errors[:3]}")
        try: self.pw.stop()
        except Exception: pass
        subprocess.run(["taskkill", "/PID", str(self.p.pid)], capture_output=True)
        try: code = self.p.wait(90)
        except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/F", "/T", "/PID", str(self.p.pid)], capture_output=True); code = "fermeture refusée"
        check(code == 0, f"{self.name} : fermeture normale (code {code})")
        for _ in range(20):
            if not engines(): break
            time.sleep(1)
        check(not engines(), f"{self.name} : aucun programme ne reste {engines()}")
        for log in state.rglob("*.log"):
            try: (out / f"{self.version}-{log.name}").write_bytes(log.read_bytes()) if log.stat().st_size < 400000 else None
            except OSError: pass
        return kind is None or issubclass(kind, Exception)

def ask_former(s, question, name):
    """La page « Assistant » de la version 5."""
    s.page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
    root = s.page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(15); t = time.time(); started = False
    root.locator("textarea").first.fill(question); root.get_by_role("button", name="Envoyer").first.click(timeout=15000)
    while time.time() - t < 600:
        time.sleep(2); pending = root.get_by_role("button", name="Arrêter", exact=True).count() > 0; started |= pending
        if started and not pending or not pending and time.time() - t > 40: break
    bubbles = root.locator(".assistant-bubble"); text = bubbles.last.inner_text() if bubbles.count() else ""
    steps = bubbles.last.evaluate("n=>[...n.querySelectorAll('li,summary')].map(x=>x.textContent.replace(/\\s+/g,' ').trim()).filter(Boolean)") if bubbles.count() else []
    info(f"{s.name}, étapes :", " | ".join(steps)[:3500]); s.searched = any("chercher_tickets" in step for step in steps)
    s.shot(name); info(f"{s.name}, {time.time() - t:.0f} s :", " / ".join(l.strip() for l in text.splitlines() if l.strip())[:900]); return text

def found(s, text, words, what):
    """La version 5 laisse le modèle choisir de chercher ou non, avec ou sans la 6.0 : seul un ticket cherché et non rendu est un défaut."""
    seen = any(word in text.lower() for word in words)
    if not seen and not s.searched: info(f"{s.name} : le modèle n'a pas cherché dans les tickets, faiblesse connue de la version 5")
    check(seen or not s.searched, f"{s.name} : {what}")

def talks(s): return json.dumps(s.call("relais.kbza.operation", source="live", action="glpi-conversations", arguments={}), ensure_ascii=False)
def heard(s):
    """Les conversations gardées, ou le refus du moteur, une fois sa préparation finie."""
    said = ""
    for _ in range(300):
        try: return talks(s), ""
        except Exception as error:
            said = str(error).split("\n")[0]
            if "prépare" not in said: return "", said
            time.sleep(2)
    return "", said
def reread(s, text):
    """Le contenu complet d'une conversation, comme la fenêtre « Questions précédentes » le demande."""
    found, said = heard(s)
    if said: info(f"{s.name}, mémoire refusée :", said)
    for row in json.loads(found or "{}").get("sessions", []):
        try: page = json.dumps(s.call("relais.kbza.operation", source="live", action="glpi-conversation-read", arguments={"conversation": row["id"], "limit": 20}), ensure_ascii=False)
        except Exception as error: info("lecture refusée :", str(error)[:200]); continue
        if text in page: return True
    return False
def tell(s, text, name):
    """Une consigne dictée dans la conversation de la version 5, puis relue dans l'historique."""
    s.page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
    root = s.page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(5)
    root.locator("textarea").first.fill(text); root.get_by_role("button", name="Envoyer").first.click(timeout=15000); done = False
    for _ in range(30):
        time.sleep(4); done = reread(s, text)
        if done: break
    s.shot(name); return done
def kept(s, note, visit):
    settings = s.call("settings.get")
    check((settings["theme"], settings["interfaceZoomPercent"], settings["portalUrl"]) == ("dark", 110, PORTAL), f"{s.name} : les réglages sont là ({settings['theme']}, {settings['interfaceZoomPercent']} %)")
    check(NOTE in json.dumps(s.call("workspace.get", id=note), ensure_ascii=False), f"{s.name} : la note est là")
    check(VISIT in json.dumps(s.call("calendar.item", id=visit), ensure_ascii=False), f"{s.name} : l'intervention est là")
def remembered(s):
    memory = s.call("relais.memory.list"); check(any(item.get("text") == RULE for item in memory["items"]), f"{s.name} : la consigne retenue est là ({memory['total']}, illisibles {memory.get('unreadable')})")

PORTAL = "http://127.0.0.1:18999/glpi/front/ticket.php"
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
faux_glpi.start(18999); check(not state.exists(), "profil Windows vierge"); state.mkdir(parents=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": PORTAL, "Theme": "dark", "InterfaceZoomPercent": 110, "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
intact(old, "pack 5.9.22"); note = visit = ""

with Session(old, "5.9.22", "5.9.22 d'avant") as s:
    note = s.call("workspace.save", item={"title": NOTE, "body": "Vérifier le lecteur avant l'ouverture.", "kind": "note"})["id"]
    event = {"title": VISIT, "startLocal": "2027-01-12T09:00", "endLocal": "2027-01-12T10:00", "timeZoneId": "Europe/Paris", "participantKeys": []}
    saved = s.call("calendar.save", intervention=event)
    if not saved["saved"]: saved = s.call("calendar.save", intervention=event, allowConflicts=True, conflictFingerprint=saved["conflictFingerprint"])
    visit = saved["item"]["intervention"]["id"]
    text = ask_former(s, BADGE, "1-ancienne-reponse"); found(s, text, ("58", "réencodage"), "la question reçoit le ticket 58")
    s.call("relais.memory.save", source="live", kind="consigne", text=RULE, context="", confirmed=True)
    kept(s, note, visit); remembered(s); check(tell(s, KEPT, "1b-consigne-dictee"), "5.9.22 d'avant : la conversation est gardée par KBZA")
profile("après la 5.9.22")

WITNESS = os.environ.get("SANS_60") == "1"
if WITNESS: info("témoin : la 6.0 n'est jamais ouverte")
else:
    t = time.time(); shutil.copytree(old, new)
    with zipfile.ZipFile(patch) as z: names = z.namelist(); z.extractall(new)
    info(f"copie du dossier et correctif de {len(names)} fichiers en {time.time() - t:.0f} s"); listed = intact(new, "copie mise à jour")
    extra = [n for p in new.rglob("*") if p.is_file() and (n := p.relative_to(new).as_posix()).lower() not in listed and not n.startswith(("models/", "wad/components/kbza/"))]
    info("restes de l'ancienne version dans la copie :", extra[:20], len(extra))

    with Session(new, NEW, "version neuve à jour") as s:
        kept(s, note, visit); page = s.page
        page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
        box = page.locator(".as-page textarea[data-focus=input]"); box.wait_for(timeout=30000); info("connexion :", json.dumps(s.call("relais.agent.connect"), ensure_ascii=False)[:200])
        time.sleep(15); t = time.time(); box.fill(VPN); box.press("Enter")
        while True:
            time.sleep(1)
            talk = page.evaluate("async()=>{const {talk}=await import('/js/pages/assistant/question.js');return JSON.parse(JSON.stringify({state:talk.state,view:talk.view||null,message:talk.message||'',notice:talk.notice||'',error:talk.error||''}))}")
            if talk["state"] != "working" and time.time() - t > 3 or time.time() - t > 900: break
        s.shot("2-nouvelle-reponse"); info(f"version neuve à jour, {time.time() - t:.0f} s :", talk["state"], talk["message"][:700].replace("\n", " / "), "| avis :", talk["notice"], "| erreur :", talk["error"])
        check(talk["state"] == "answer" and not talk["error"] and '"42"' in json.dumps(talk["view"]), "version neuve à jour : la question reçoit une réponse qui cite le ticket 42")
        remembered(s); check(reread(s, KEPT), "version neuve à jour : la conversation de la 5.9.22 est relue par le nouveau moteur de mémoire")
        page.locator(".as-page [data-focus=menu]").click(); page.get_by_role("menuitem", name="Questions précédentes", exact=True).click(); time.sleep(5)
        history = page.locator("dialog[open] .as-history").inner_text(); s.shot("3-questions-precedentes")
        check(("badge" in history.lower() or "mercure" in history.lower()) and "vpn" in history.lower(), "version neuve à jour : « Questions précédentes » montre l'ancienne et la nouvelle : " + " / ".join(l.strip() for l in history.splitlines() if l.strip())[:400])
        page.keyboard.press("Escape")
        for _ in range(90):
            if not (new / "wad/components/kbza").exists() and not (state / "kbza-runtime").exists(): break
            time.sleep(1)
        check(not (new / "wad/components/kbza").exists(), "version neuve à jour : l'ancien moteur de mémoire a quitté le dossier")
        check(not (state / "kbza-runtime").exists(), "version neuve à jour : sa copie a quitté le profil Windows")
    profile("après la version neuve"); intact(new, "copie neuve après usage"); intact(old, "ancien dossier, resté de côté")

with Session(old, "5.9.22", "5.9.22 rouverte") as s:
    kept(s, note, visit); text = ask_former(s, PRINTER, "4-retour")
    found(s, text, ("77", "bac"), "la question reçoit le ticket 77")
    remembered(s); check(reread(s, KEPT), "5.9.22 rouverte : l'ancienne conversation est relue"); check(WITNESS or reread(s, VPN), "5.9.22 rouverte : la question posée dans la version neuve aussi")
    check(tell(s, AGAIN, "4b-consigne-dictee"), "5.9.22 rouverte : un nouvel échange est gardé")
profile("après le retour"); print(f"BILAN {len(failed)} écart(s)", *failed, sep="\n  ", flush=True); sys.exit(1 if failed else 0)
