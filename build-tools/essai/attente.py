"""L'attente après une pause, dans le vrai pack : une première question, une deuxième tout de suite, puis cinq minutes et demie sans rien demander, une
question écrite au clavier à la vitesse d'une personne, et le temps jusqu'à la réponse. Aucune donnée réelle : les textes sont inventés."""
import json, os, pathlib, subprocess, sys, time, urllib.request
from playwright.sync_api import sync_playwright
import faux_glpi

pack = pathlib.Path(sys.argv[1]); out = pathlib.Path(sys.argv[2]); out.mkdir(parents=True, exist_ok=True); PAUSE = int(sys.argv[3]) if len(sys.argv) > 3 else 330
state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"
QUESTIONS = ["Le VPN coupe toutes les dix minutes en télétravail. Que faire ?", "Le badge est refusé au portillon nord depuis ce matin.",
    "Plus de son dans Teams depuis la mise à jour, le casque marche ailleurs.", "Outlook demande le mot de passe en boucle sur un portable."]
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
faux_glpi.start(18999); state.mkdir(parents=True, exist_ok=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": "http://127.0.0.1:18999/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
CALL = "async ([name,args])=>{const {api}=await import('/js/bridge.js');return await api.call(name,args||{})}"
TALK = "async()=>{const {talk}=await import('/js/pages/assistant/question.js');return JSON.parse(JSON.stringify({state:talk.state,view:talk.view||null,error:talk.error||''}))}"
MACHINE = ("$o = Get-CimInstance Win32_OperatingSystem; 'libre {0:0.0} Gio' -f ($o.FreePhysicalMemory / 1MB); Get-Process GLPI-Pilot, llama* -ErrorAction SilentlyContinue |"
    " Sort-Object WorkingSet64 -Descending | Select-Object -First 4 | ForEach-Object { '{0} {1:0.0} Gio' -f $_.Id, ($_.WorkingSet64 / 1GB) }")
def machine(): return " | ".join(subprocess.run(["powershell", "-NoProfile", "-Command", MACHINE], capture_output=True, text=True).stdout.split("\n")).strip(" |")
p = subprocess.Popen([str(pack / "GLPI-Pilot.exe")], cwd=pack); red = 0

def ask(page, name, question, typed=0.0):
    """Le temps part de la touche Entrée : ce que l'application prépare pendant la frappe ne se voit pas."""
    page.locator(".as-page [data-focus=fresh]").click() if name != "première" else None
    box = page.locator(".as-page textarea[data-focus=input]"); box.click()
    if typed: box.press_sequentially(question, delay=1000 * typed / len(question))
    else: box.fill(question)
    before = machine(); box.press("Enter"); t = time.time(); first = None
    while True:
        time.sleep(.5); talk = page.evaluate(TALK); view = talk["view"] or {}
        if first is None and view: first = time.time() - t
        if talk["state"] != "working" and time.time() - t > 2 or time.time() - t > 900: break
    total = time.time() - t; work = view.get("work") or {}
    print(f"RESULTAT {name} | réponse {total:.1f} s | premier affichage {first or 0:.1f} s | état {talk['state']} {view.get('state')} | modèle {work.get('model')} | {question}", flush=True)
    print("   avant :", before, "\n   après :", machine(), flush=True)
    return talk["state"] != "working" and not talk["error"]

try:
    with sync_playwright() as pw:
        for _ in range(120):
            try: urllib.request.urlopen("http://127.0.0.1:9333/json/version", timeout=2); break
            except Exception: time.sleep(1)
        browser = pw.chromium.connect_over_cdp("http://127.0.0.1:9333"); page = None
        for _ in range(60):
            page = next((x for c in browser.contexts for x in c.pages if x.url.startswith("https://glpi-pilot.local/")), None)
            if page: break
            time.sleep(1)
        page.wait_for_selector("body[data-ready=true]", timeout=90000); page.set_default_timeout(60000)
        print("INFO version :", page.evaluate(CALL, ["app.bootstrap", {}])["version"], "|", machine(), flush=True)
        for _ in range(60):
            if any(m.get("installed") for m in page.evaluate(CALL, ["relais.agent.status", {}]).get("models", [])): break
            time.sleep(1)
        page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
        page.locator(".as-page textarea[data-focus=input]").wait_for(timeout=30000)
        try: page.evaluate(CALL, ["relais.agent.connect", {}])
        except Exception as e: print("INFO connexion refusée :", str(e)[:300], flush=True)
        time.sleep(15)
        ok = ask(page, "première", QUESTIONS[0]); ok &= ask(page, "à la suite", QUESTIONS[1])
        t = time.time()
        while time.time() - t < PAUSE: time.sleep(30); print(f"   pause {time.time() - t:.0f} s :", machine(), flush=True)
        ok &= ask(page, "après la pause, écrite en 20 s", QUESTIONS[2], typed=20); ok &= ask(page, "à la suite encore", QUESTIONS[3])
        red += not ok
except Exception as e: print("RESULTAT essai interrompu :", repr(e)[:900], flush=True); red += 1
finally:
    for log in state.rglob("*.log"):
        try: (out / ("journal-" + log.name)).write_bytes(log.read_bytes())
        except OSError: pass
    subprocess.run(["taskkill", "/PID", str(p.pid)], capture_output=True)
    try: p.wait(60)
    except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], capture_output=True)
sys.exit(1 if red else 0)
