"""La mémoire KBZA d'un poste, d'une version à l'autre et retour. La vraie 5.9.22 garde un échange ; la 6.0 du brouillon doit le relire ; l'ancien
dossier est rouvert tel quel, puis après avoir rendu aux fichiers des droits que les deux moteurs acceptent ; la 6.0 est enfin rouverte."""
import hashlib, json, os, pathlib, shutil, subprocess, sys, time, urllib.request, zipfile
from playwright.sync_api import sync_playwright
import faux_glpi

old, patch, out = (pathlib.Path(a) for a in sys.argv[1:4]); out.mkdir(parents=True, exist_ok=True)
NEW = os.environ["GLPI_VERSION"]; new = old.parent / f"GLPI-Pilot {NEW}"; state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; failed = []
NOTE, VISIT = "Relire le portillon nord lundi", "Passage au portillon nord"
RULE = "Ne jamais proposer un passage sur site avant dix heures"
BADGE, VPN, PRINTER = "Le badge est refusé au portillon nord depuis ce matin.", "Le VPN coupe toutes les dix minutes en télétravail. Que faire ?", "Mon imprimante est bloquée, rien ne sort."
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
        # La 5.9.22 garde sa fenêtre ouverte quand la page confirme les brouillons après quinze secondes, et demande de réessayer : une personne ferme alors une seconde fois.
        if self.version == "5.9.22":
            try: self.p.wait(40)
            except subprocess.TimeoutExpired:
                print(f"INFO {self.name} : fenêtre restée ouverte après 40 s, seconde demande de fermeture", flush=True)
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
    s.shot(name); info(f"{s.name}, {time.time() - t:.0f} s :", " / ".join(l.strip() for l in text.splitlines() if l.strip())[:900]); return text

def talks(s): return json.dumps(s.call("relais.kbza.operation", source="live", action="glpi-conversations", arguments={}), ensure_ascii=False)

# Trois échanges, chacun reconnu dans la liste par un mot : un titre long y est coupé.
KEPT, AGAIN = "Retiens que la salle Mercure ferme à dix-huit heures le vendredi", "Retiens que la salle Vénus ouvre à sept heures le lundi"
memory = state / "kbza"
def rights(step):
    """Propriétaire et droits de chaque entrée de la mémoire, pour comprendre un refus."""
    script = f"Get-ChildItem -LiteralPath '{memory}' -Recurse -Force | ForEach-Object {{ $a = Get-Acl -LiteralPath $_.FullName; '{{0}} | {{1}} | {{2}}' -f $_.FullName.Substring({len(str(memory))}), $_.Length, $a.Sddl }}"
    text = subprocess.run(["pwsh", "-NoProfile", "-Command", script], capture_output=True, text=True, encoding="utf-8", errors="replace"); lines = (text.stdout or text.stderr).splitlines()
    (out / f"droits-{step}.txt").write_text("\n".join(lines), "utf-8"); info(f"droits, {step} : {len(lines)} entrées")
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
def tell(s, text, word, name):
    """Une consigne dictée dans la conversation de la version 5 : une carte à confirmer, sans modèle, gardée dans l'historique."""
    s.page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
    root = s.page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(5)
    root.locator("textarea").first.fill(text); root.get_by_role("button", name="Envoyer").first.click(timeout=15000); found = said = ""
    for _ in range(60):
        time.sleep(2); found, said = heard(s)
        if word in found or said: break
    bubbles = root.locator(".assistant-bubble"); s.shot(name)
    info(f"{s.name} :", " / ".join(l.strip() for l in (bubbles.last.inner_text() if bubbles.count() else "").splitlines() if l.strip())[:500], "| refus :", said)
    return found
def reread(s, text):
    """Le contenu complet d'une conversation, comme la fenêtre « Questions précédentes » le demande."""
    for row in json.loads(heard(s)[0] or "{}").get("sessions", []):
        try: page = json.dumps(s.call("relais.kbza.operation", source="live", action="glpi-conversation-read", arguments={"conversation": row["id"], "limit": 20}), ensure_ascii=False)
        except Exception as error: info("lecture refusée :", str(error)[:200]); continue
        if text in page: return True
    return False
REPAIR = """$ErrorActionPreference = 'Stop'; $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
Get-ChildItem -LiteralPath '%s' -Recurse -Force -File | ForEach-Object {
  $acl = [Security.AccessControl.FileSecurity]::new(); $acl.SetOwner($sid); $acl.SetAccessRuleProtection($true, $false)
  $rights = [Security.AccessControl.FileSystemRights]([int][Security.AccessControl.FileSystemRights]::FullControl -band -bnot [int][Security.AccessControl.FileSystemRights]::ExecuteFile)
  $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid, $rights, 'Allow')); [IO.FileSystemAclExtensions]::SetAccessControl($_, $acl); $_.Name }""" % memory

PORTAL = "http://127.0.0.1:18999/glpi/front/ticket.php"
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
faux_glpi.start(18999); check(not state.exists(), "profil Windows vierge"); state.mkdir(parents=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": PORTAL, "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")

with Session(old, "5.9.22", "5.9.22 d'avant") as s:
    t = time.time(); found, said = heard(s); info(f"moteur de mémoire prêt en {time.time() - t:.0f} s", said)
    check("Mercure" in tell(s, KEPT, "Mercure", "1-avant"), "5.9.22 d'avant : l'échange est gardé"); check(reread(s, KEPT), "5.9.22 d'avant : il se rouvre")
rights("1-ecrits-par-la-5.9.22")

shutil.copytree(old, new)
with zipfile.ZipFile(patch) as z: z.extractall(new)
with Session(new, NEW, "version neuve à jour") as s:
    found, said = heard(s); check("Mercure" in found, f"version neuve à jour : l'échange de la 5.9.22 est dans la liste {said}"); check(reread(s, KEPT), "version neuve à jour : il se rouvre en entier")
    page = s.page; page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
    box = page.locator(".as-page textarea[data-focus=input]"); box.wait_for(timeout=30000); s.call("relais.agent.connect"); time.sleep(10); t = time.time(); box.fill(VPN); box.press("Enter")
    while True:
        time.sleep(5)
        if "VPN" in heard(s)[0] or time.time() - t > 600: break
    info(f"version neuve à jour : question gardée après {time.time() - t:.0f} s"); check("VPN" in heard(s)[0], "version neuve à jour : la nouvelle question est gardée")
    page.locator(".as-page [data-focus=menu]").click(); page.get_by_role("menuitem", name="Questions précédentes", exact=True).click(); time.sleep(5)
    shown = page.locator("dialog[open] .as-history").inner_text(); s.shot("2-questions-precedentes"); check("Mercure" in shown and "VPN" in shown, "version neuve à jour : « Questions précédentes » montre les deux : " + " / ".join(l.strip() for l in shown.splitlines() if l.strip())[:400])
rights("2-apres-la-version-neuve")

# Avec un pack corrigé, la 6.0 laisse elle-même des droits que la 5.9.22 accepte : rien n'est réparé entre les deux.
fixed = os.environ.get("CORRIGE") == "1"; back = "5.9.22 rouverte" + ("" if fixed else ", droits rendus")
if not fixed:
    with Session(old, "5.9.22", "5.9.22 rouverte telle quelle") as s:
        found, said = heard(s); info("5.9.22 rouverte telle quelle :", "historique lu" if "Mercure" in found else "historique refusé", "|", said)
    rights("3-apres-le-refus")
    done = subprocess.run(["pwsh", "-NoProfile", "-Command", REPAIR], capture_output=True, text=True, encoding="utf-8", errors="replace"); info("droits rendus :", done.stdout.split(), done.stderr[:600])
    rights("4-rendus")

with Session(old, "5.9.22", back) as s:
    found, said = heard(s); check("Mercure" in found, f"{back} : l'ancien échange est relu {said}"); check("VPN" in found, f"{back} : la question posée dans la version neuve aussi")
    check(reread(s, KEPT) and reread(s, VPN), f"{back} : les deux se rouvrent"); check("Vénus" in tell(s, AGAIN, "Vénus", "3-retour"), f"{back} : un nouvel échange est gardé")
rights("5-apres-le-retour")

with Session(new, NEW, "version neuve rouverte") as s:
    found, said = heard(s); check(all(x in found for x in ("Mercure", "VPN", "Vénus")), f"version neuve rouverte : les trois échanges sont là {said}"); check(reread(s, AGAIN), "version neuve rouverte : le dernier se rouvre")
rights("6-apres-la-version-neuve-rouverte")
print(f"BILAN {len(failed)} écart(s)", *failed, sep="\n  ", flush=True); sys.exit(1 if failed else 0)
