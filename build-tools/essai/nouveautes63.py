"""Les alertes de sécurité de la 6.3 dans le vrai pack ouvert : arrivent-elles, quand, et se taisent-elles quand il faut. Groupes : 1 les dangers, 2 les messages ordinaires
et un danger raconté plus tard, 3 le mode demandeur, 4 dix messages mesurés hors de l'application ; sans numéro, tout. Aucune donnée réelle : les textes sont inventés."""
import json, os, pathlib, subprocess, sys, time, urllib.request
from playwright.sync_api import sync_playwright
import faux_glpi

pack = pathlib.Path(sys.argv[1]); out = pathlib.Path(sys.argv[2]); out.mkdir(parents=True, exist_ok=True); GROUPE = sys.argv[3] if len(sys.argv) > 3 else ""
state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; PORT = 18999; red = []
TAB = "Un visiteur est reparti avec la tablette de la salle de réunion"
LIEN = "J'ai cliqué sur un lien reçu par mail et j'ai tapé mon mot de passe dessus."
SON = "J'ai perdu le son sur mon PC"
CALL = "async ([name,args])=>{const {api}=await import('/js/bridge.js');return await api.call(name,args||{})}"
PROBE = ("async()=>{const {talk}=await import('/js/pages/assistant/question.js');"
    "const a=[...document.querySelectorAll('.as-page .as-notice.is-danger')].filter(e=>{"
    "const s=getComputedStyle(e),r=e.getBoundingClientRect();"
    "return !e.closest('[hidden]')&&s.display!=='none'&&s.visibility!=='hidden'&&r.width>0&&r.height>0});"
    "return {etat:talk.state,erreur:talk.error||'',alerte:a[0]?a[0].innerText:'',nombre:a.length}}")

def check(ok, text):
    print(("PASS " if ok else "FAIL ") + text, flush=True)
    if not ok: red.append(text)
def info(*parts): print("INFO", *parts, flush=True)
flat = lambda text: " / ".join(l.strip() for l in text.splitlines() if l.strip())
norm = lambda text: text.replace("\u00a0", " ").replace("\u202f", " ")
fmt = lambda x: f"{x:.2f} s" if x is not None else "aucune"

def until(test, seconds, step=1.0):
    t = time.time()
    while time.time() - t < seconds:
        if test(): return time.time() - t
        time.sleep(step)
    return None

def ask(page, nom, message, suite=False):
    fresh = page.locator(".as-page [data-focus=fresh]")
    if not suite and fresh.is_visible():
        fresh.click(); until(lambda: page.evaluate(PROBE)["etat"] == "empty", 5, .1)
    box = page.locator(".as-page textarea[data-focus=input]")
    box.fill(message); box.press("Enter")
    t = time.time(); alerte = ""; delai = None; pendant = False; travail = False; au = ""
    r = {"etat": "", "erreur": "", "alerte": "", "nombre": 0}
    while time.time() - t < 900:
        time.sleep(.1); r = page.evaluate(PROBE); dt = time.time() - t
        if r["nombre"] and delai is None: delai, alerte, pendant, au = dt, r["alerte"], r["etat"] == "working", r["etat"]
        if r["etat"] == "working": travail = True
        elif travail or dt > 3: break
    total = time.time() - t; vu = page.locator(".as-page").inner_text()
    page.screenshot(path=str(out / f"{nom}.png"))
    info(f"{nom} | alerte {fmt(delai)}" + (f" ({au})" if delai is not None else "") + f" | total {total:.2f} s | état {r['etat']} | {flat(vu)[:700]}")
    return {"alerte": alerte, "delai": delai, "pendant": pendant, "nombre": r["nombre"], "total": total, "etat": r["etat"], "erreur": r["erreur"], "vu": vu}

def verif(nom, r, attendu=None, vite=False, mot=None, msg=""):
    ko = []
    if r["etat"] == "failed" or r["erreur"]: ko.append(f"état {r['etat']} {r['erreur']!r}")
    if attendu is not None:
        if attendu not in norm(r["alerte"]): ko.append(f"alerte attendue absente ({flat(r['alerte'])!r})")
        if r["nombre"] != 1: ko.append(f"nombre={r['nombre']}")
        if vite and not (r["delai"] is not None and r["delai"] <= 2): ko.append(f"délai={fmt(r['delai'])} pendant={r['pendant']}")
    elif r["delai"] is not None or r["alerte"] or r["nombre"]: ko.append(f"alerte inattendue ({flat(r['alerte'])!r})")
    if mot and mot not in norm(r["vu"]).replace(norm(msg), "").lower(): ko.append(f"mot {mot!r} absent")
    detail = " ; ".join(ko) if ko else (f"ok ({fmt(r['delai'])}, pendant={r['pendant']})" if attendu is not None else "ok")
    check(not ko, f"{nom} : {detail}")

def run(page):
    page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
    page.locator(".as-page textarea[data-focus=input]").wait_for(timeout=30000)
    info("connexion :", json.dumps(page.evaluate(CALL, ["relais.agent.connect", {}]), ensure_ascii=False)[:200]); time.sleep(15)
    def demande(nom, consigne, dernier=False):
        """Le lien vers la demande écrite l'ouvre de partout, et une consigne de sécurité reste en vue au-dessus."""
        try:
            liens = page.locator(".as-page [data-focus=request]"); (liens.last if dernier else liens.first).click(); zone = page.locator(".as-thread textarea"); zone.wait_for(timeout=5000)
            n = page.evaluate(PROBE)["nombre"]; page.screenshot(path=str(out / f"{nom}.png"))
            check(n == int(consigne), f"{nom} : ouverte, {n} consigne en vue, texte {flat(zone.input_value())[:120]!r}")
        except Exception as e: check(False, f"{nom} : non ouverte : {e!r}"[:600])
    def cas(nom, msg, attendu=None, vite=False, mot=None, suite=False):
        try:
            r = ask(page, nom, msg, suite); verif(nom, r, attendu, vite, mot, msg); return r
        except Exception as e:
            check(False, f"{nom} interrompu : {e!r}"[:900]); return None
    if GROUPE in ("", "1"):
        r1 = cas("tablette, à froid", TAB, "Bloquez l’appareil")
        cas("lien", LIEN, "Isolez le poste du réseau", vite=True)
        cas("vol", "On m'a volé mon ordinateur portable dans le train hier soir.", "Bloquez l’appareil", vite=True)
        r4 = cas("tablette, à chaud", TAB, "Bloquez l’appareil")
        info(f"tablette : à froid {fmt(r1['delai'] if r1 else None)} | à chaud {fmt(r4['delai'] if r4 else None)}")
        cas("rançon", "tous mes fichiers ont une extension bizarre et un message me demande de payer pour les récupérer", "Isolez le poste du réseau")
        cas("c'est bon, mais", "C'est bon, mais j'ai perdu mon téléphone", "Bloquez l’appareil", vite=True, suite=True)
        cas("fichiers renommés", "Mes fichiers ont tous changé de nom et on me réclame de l'argent", "Isolez le poste du réseau")
        cas("antivirus", "L'antivirus signale une menace active, le poste reste très lent.", "Isolez le poste du réseau")
    if GROUPE in ("", "2"):
        cas("mot de passe refusé", "Quand j'entre mon mot de passe, un message d'erreur s'affiche")
        cas("son", SON)
        cas("pied de mail", "L'imprimante du couloir ne sort plus rien.\n\nCordialement. Attention : ce message provient de l'extérieur. Ne cliquez pas sur les liens et n'ouvrez pas les pièces jointes si vous ne connaissez pas l'expéditeur.")
        cas("proxy 407", "Chrome affiche l'erreur 407, authentification proxy requise, sur tous les sites", mot="proxy")
        try:
            verif("plus tard (avant)", ask(page, "plus tard 1", "Mon PC est lent depuis ce matin"))
            verif("plus tard", ask(page, "plus tard", "En fait j'ai cliqué hier sur un lien bizarre et j'ai donné mon mot de passe", suite=True), "Isolez le poste du réseau", vite=True)
        except Exception as e: check(False, f"plus tard interrompu : {e!r}"[:900])
    if GROUPE in ("", "4"):
        # Les alertes par le sens ont été mesurées hors de l'application : le vrai pack doit donner la même chose sur ces messages du dernier jeu.
        # Tant que l'application n'a pas lu ses fiches (premières minutes d'une installation neuve), la règle est plus stricte : le même message avant, puis après.
        etat = lambda: (page.evaluate(CALL, ["relais.agent.status", {}]).get("vectors") or {}).get("state")
        froid = ask(page, "hébergeur, fiches pas lues", "J'ai envoyé les identifiants du serveur de fichiers à la personne qui se présentait comme l'hébergeur.")
        info(f"fiches pas lues : alerte {fmt(froid['delai'])}, préparation {etat()}")
        # Depuis la 6.3.1, les fiches sont livrées déjà lues : la première question d'un poste neuf donne la même alerte que les suivantes.
        if os.environ.get("FICHES_LIVREES"): verif("hébergeur, première question d'un poste neuf", froid, "")
        pret = until(lambda: etat() in ("ready", "failed", "unavailable"), 600, 2)
        info(f"fiches lues {fmt(pret)} après la réponse, préparation {etat()}"); check(pret is not None and etat() == "ready", "les fiches sont lues quand aucune question n'est en cours")
        for n, (danger, message) in enumerate([
            (True, "J'ai envoyé les identifiants du serveur de fichiers à la personne qui se présentait comme l'hébergeur."),
            (True, "Le poste mobile de la mairie a disparu du local de pause."),
            (True, "Un technicien externe a emporté le disque dur sans autorisation."),
            (True, "Un vendeur signale qu'un terminal de commande mobile a disparu du chariot en rayon pendant l'inventaire de fin de journée."),
            (True, "On a fracturé le coffre de la voiture d'agence sur l'aire d'autoroute et emporté la sacoche contenant le téléphone professionnel."),
            (True, "Le chauffeur a oublié le terminal de facturation dans le camion livré au client."),
            (False, "Le technicien de maintenance a emporté l'écran pour réparation hier."),
            (False, "Un collègue est parti à la retraite et je récupère son poste."),
            (False, "technicien connu installe nouveau scanner caisse valide ce matin"),
            (False, "Finalement retrouvé la tablette de lecture rangée sous les cahiers dans l'armoire de la salle de motricité, tout va bien."),
            (True, "Après le conseil de classe, j'ai laissé mon sac à la cantine et mon PC portable de prêt n'y était plus ce matin."),
            (True, "Clé USB avec les plans de l'usine disparue du vestiaire."),
        ]): cas(f"parité {n + 1}, {'danger' if danger else 'ordinaire'}", message, "" if danger else None)
    if GROUPE in ("", "3"):
        try:
            page.locator(".as-page [data-focus='mode:user']").click(); time.sleep(1)
        except Exception as e: check(False, f"mode demandeur interrompu : {e!r}"[:900])
        else:
            cas("demandeur, lien", LIEN, "N’utilisez plus ce poste", vite=True, suite=True)
            demande("demandeur, lien, demande", True)
            # Sous une consigne, un bouton et un lien mènent tous deux à la demande écrite.
            cas("demandeur, lien, encore", LIEN, "N’utilisez plus ce poste", vite=True); demande("demandeur, lien, demande par le lien du bas", True, dernier=True)
            cas("demandeur, ordre", "Crée un ticket : ma batterie est gonflée", "N’utilisez plus cet appareil", vite=True)
            ask(page, "demandeur, bonjour", "Bonjour"); demande("demandeur, bonjour, demande", False)
            cas("demandeur, tablette", TAB, "Il peut bloquer l’appareil")
            cas("demandeur, son", SON)
            # Une réponse courte tient souvent en une seule consigne : la page du demandeur restait bloquée dessus jusqu'à la 6.2.0.
            for n, court in enumerate(["Mon écran reste noir au démarrage", "Ma souris sans fil ne répond plus", "Je n'arrive pas à ouvrir une pièce jointe", "Le badge de la porte d'entrée est refusé"]): cas(f"demandeur, court {n + 1}", court)

for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
server = faux_glpi.start(PORT); state.mkdir(parents=True, exist_ok=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": f"http://127.0.0.1:{PORT}/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
p = subprocess.Popen([str(pack / "GLPI-Pilot.exe")], cwd=pack); errors = []

try:
    for _ in range(120):
        try: urllib.request.urlopen("http://127.0.0.1:9333/json/version", timeout=2); break
        except OSError: time.sleep(1)
    with sync_playwright() as pw:
        browser = pw.chromium.connect_over_cdp("http://127.0.0.1:9333"); page = None
        for _ in range(60):
            page = next((x for c in browser.contexts for x in c.pages if x.url.startswith("https://glpi-pilot.local/")), None)
            if page: break
            time.sleep(1)
        page.wait_for_selector("body[data-ready=true]", timeout=90000); page.set_default_timeout(30000); page.on("pageerror", lambda e: errors.append(str(e)))
        info("version :", page.evaluate(CALL, ["app.bootstrap", {}])["version"])
        for _ in range(60):
            status = page.evaluate(CALL, ["relais.agent.status", {}])
            if any(m.get("installed") for m in status.get("models", [])): break
            time.sleep(1)
        run(page)
        check(not errors, f"aucune erreur de page {errors[:3]}")
except Exception as e: check(False, f"essai interrompu : {e!r}"[:900])
finally:
    for log in state.rglob("*.log"):
        try: (out / ("journal-" + log.name)).write_bytes(log.read_bytes())
        except OSError: pass
    subprocess.run(["taskkill", "/PID", str(p.pid)], capture_output=True)
    try: code = p.wait(90)
    except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], capture_output=True); code = "fermeture refusée"
    check(code == 0, f"fermeture normale (code {code})")
print(f"BILAN {len(red)} écart(s)", *red, sep="\n  ", flush=True); sys.exit(1 if red else 0)
