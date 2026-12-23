"""Le vrai pack 6.0, ouvert comme une personne : profil neuf, modèle du pack, petit GLPI fictif. L'Assistant puis l'Atelier, avec des demandes de tous les jours."""
import json, os, pathlib, subprocess, sys, time, urllib.request
from playwright.sync_api import sync_playwright
import faux_glpi

pack = pathlib.Path(sys.argv[1]); out = pathlib.Path(sys.argv[2]); out.mkdir(parents=True, exist_ok=True); part = sys.argv[3]
exe = pack / "GLPI-Pilot.exe"; state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"
ASSISTANT = ["Rédige un message de deux phrases pour prévenir un collègue que son imprimante est réparée.",
    "Traduis en anglais : votre ordinateur est prêt, vous pouvez venir le chercher à l'accueil.",
    "C'est quoi un VLAN ?", "Quelle commande pour vider le cache DNS de Windows ?",
    "Écris un mail aux utilisateurs : le serveur de fichiers sera coupé demain de 12 h à 14 h.",
    "Le VPN coupe toutes les dix minutes en télétravail. Que faire ?", "Explique-moi la différence entre un switch et un routeur."]
ATELIER = ["Rédige un message de deux phrases pour prévenir un collègue que son imprimante est réparée.", "Le VPN coupe toutes les dix minutes en télétravail. Que faire ?",
    "Résume le ticket 42", "Le badge est refusé au portillon nord depuis ce matin."]
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
print("INFO processeur :", subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).Name"], capture_output=True, text=True).stdout.strip(), flush=True)
faux_glpi.start(18999); state.mkdir(parents=True, exist_ok=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": "http://127.0.0.1:18999/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
CALL = "async ([name,args])=>{const {api}=await import('/js/bridge.js');return await api.call(name,args||{})}"
p = subprocess.Popen([str(exe)], cwd=pack); red = 0

def assistant(page):
    page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
    page.locator(".as-page textarea[data-focus=input]").wait_for(timeout=30000)
    try: print("INFO connexion :", json.dumps(page.evaluate(CALL, ["relais.agent.connect", {}]), ensure_ascii=False)[:300], flush=True)
    except Exception as e: print("INFO connexion refusée :", str(e)[:300], flush=True)
    time.sleep(15)
    for index, question in enumerate(ASSISTANT, 1):
        if index > 1: page.locator(".as-page [data-focus=fresh]").click(); time.sleep(1)
        box = page.locator(".as-page textarea[data-focus=input]"); box.fill(question); t = time.time(); box.press("Enter")
        while True:
            time.sleep(1)
            talk = page.evaluate("async()=>{const {talk}=await import('/js/pages/assistant/question.js');return JSON.parse(JSON.stringify({state:talk.state,view:talk.view||null,message:talk.message||'',notice:talk.notice||'',error:talk.error||''}))}")
            if talk["state"] != "working" and time.time() - t > 3 or time.time() - t > 600: break
        text = page.locator(".as-page").inner_text(); page.screenshot(path=str(out / f"assistant-{index}.png")); (out / f"assistant-{index}.txt").write_text(text, "utf-8")
        view = talk["view"] or {}
        print(f"RESULTAT assistant {index} | {time.time() - t:.0f} s | {talk['state']} | {question}", flush=True)
        print("   gestes :", " / ".join(s for g in view.get("gestures", []) for s in g["steps"])[:700], "| conseils :", json.dumps(view.get("advice", []), ensure_ascii=False)[:900], "| question :", view.get("question"), flush=True)
        print("   message :", (talk["message"] or "")[:900].replace("\n", " / "), "| avis :", talk["notice"], "| erreur :", talk["error"], flush=True)

def atelier(page):
    global red
    page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
    root = page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(20)
    for index, question in enumerate(ATELIER, 1):
        fresh = root.get_by_role("button", name="Nouvelle conversation")
        if index > 1 and fresh.count(): fresh.first.click(); time.sleep(2)
        t = time.time(); started = False
        root.locator("textarea").first.fill(question); root.get_by_role("button", name="Envoyer").first.click(timeout=15000)
        while time.time() - t < 900:
            time.sleep(2)
            if p.poll() is not None: print("RESULTAT application arrêtée", p.returncode, flush=True); red += 1; return
            pending = root.get_by_role("button", name="Arrêter", exact=True).count() > 0; started |= pending
            if started and not pending or not pending and time.time() - t > 40: break
        page.screenshot(path=str(out / f"atelier-{index}.png")); bubbles = root.locator(".assistant-bubble")
        text = bubbles.last.inner_text() if bubbles.count() else root.inner_text(); (out / f"atelier-{index}.txt").write_text(text, "utf-8")
        cut = "temps prévu est dépassé" in text; red += cut
        print(f"RESULTAT atelier {index} | {time.time() - t:.0f} s | {'COUPÉ PAR LE TEMPS' if cut else 'pas de coupure'} | {question}", flush=True)
        print("   " + " / ".join(l.strip() for l in text.splitlines() if l.strip())[:1300], flush=True)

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
        page.wait_for_selector("body[data-ready=true]", timeout=90000); page.set_default_timeout(30000)
        print("INFO version :", page.evaluate(CALL, ["app.bootstrap", {}])["version"], flush=True)
        for _ in range(60):
            status = page.evaluate(CALL, ["relais.agent.status", {}])
            if any(m.get("installed") for m in status.get("models", [])): break
            time.sleep(1)
        print("INFO modèle :", status.get("selectedId"), [m["id"] for m in status.get("models", []) if m.get("installed")], flush=True)
        (assistant if part == "general" else atelier)(page)
except Exception as e: print("RESULTAT essai interrompu :", repr(e)[:900], flush=True); red += 1
finally:
    for log in state.rglob("*.log"):
        try: (out / ("journal-" + log.name)).write_bytes(log.read_bytes())
        except OSError: pass
    subprocess.run(["taskkill", "/PID", str(p.pid)], capture_output=True)
    try: p.wait(60)
    except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], capture_output=True)
sys.exit(1 if red else 0)
