"""La même machine, le même pack, les mêmes demandes : seuls le programme et les pages changent d'une version à l'autre."""
import json, os, pathlib, shutil, subprocess, sys, time, urllib.request, zipfile
from playwright.sync_api import sync_playwright
import faux_glpi

tmp = pathlib.Path(os.environ["RUNNER_TEMP"]); pack = tmp / "pack"; out = tmp / "preuves"; out.mkdir(exist_ok=True)
exe = pack / "GLPI-Pilot.exe"; state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"
QUESTIONS = [("Le VPN coupe toutes les dix minutes en télétravail. Que faire ?", "42"), ("Mon imprimante est bloquée, rien ne sort.", "77"),
             ("Le badge est refusé au portillon nord depuis ce matin.", "58"), ("Rédige un message de deux phrases pour prévenir un collègue que son imprimante est réparée.", "")]
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
print("INFO processeur :", subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).Name"], capture_output=True, text=True).stdout.strip(), flush=True)
for model in (pack / "models").glob("*.gguf"):   # read once, so that no version pays for a cold disk
    with open(model, "rb") as f:
        while f.read(1 << 24): pass
faux_glpi.start(18999)
CALL = "async name=>{const {api}=await import('/js/bridge.js');return await api.call(name)}"

def close(process):
    subprocess.run(["taskkill", "/PID", str(process.pid)], capture_output=True)
    try: process.wait(60)
    except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True)
    for name in ("llama-server.exe", "opencode.exe", "llama-completion.exe"): subprocess.run(["taskkill", "/F", "/IM", name], capture_output=True)
    time.sleep(6)

def version(number):
    with zipfile.ZipFile(next((tmp / "correctifs").glob(f"*vers-{number}_*.zip"))) as z: z.extractall(pack)
    shutil.rmtree(state, ignore_errors=True); state.mkdir(parents=True, exist_ok=True)
    (state / "settings.json").write_text(json.dumps({"PortalUrl": "http://127.0.0.1:18999/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
        "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
    p = subprocess.Popen([str(exe)], cwd=pack)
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
            page.wait_for_selector("body[data-ready=true]", timeout=60000)
            print(f"INFO {number} : l'application annonce", page.evaluate(CALL, "app.bootstrap")["version"], flush=True)
            for _ in range(60):
                if next((m for m in page.evaluate(CALL, "relais.agent.status")["models"] if m["id"] == "qwen3.8-4b-distill"), {}).get("installed"): break
                time.sleep(1)
            page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
            root = page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(20)
            for index, (question, ticket) in enumerate(QUESTIONS, 1):
                fresh = root.get_by_role("button", name="Nouvelle conversation")
                if index > 1 and fresh.count(): fresh.first.click(); time.sleep(2)
                before = root.locator(".assistant-bubble").count(); t = time.time(); started = False
                root.locator("textarea").first.fill(question); root.get_by_role("button", name="Envoyer").first.click(timeout=15000)
                while time.time() - t < 420:
                    time.sleep(2)
                    if p.poll() is not None: print(f"RESULTAT {number} | {index} | application arrêtée ({p.returncode})", flush=True); return
                    pending = root.get_by_role("button", name="Arrêter", exact=True).count() > 0; started |= pending
                    if started and not pending or not pending and time.time() - t > 40: break
                seconds = time.time() - t; bubble = root.locator(".assistant-bubble").last
                bubble.evaluate("b=>b.querySelectorAll('details').forEach(d=>d.open=true)"); time.sleep(1); text = bubble.inner_text()
                (out / f"{number}-{index}.txt").write_text(text, "utf-8"); page.screenshot(path=str(out / f"{number}-{index}.png"))
                written = "SYNTHÈSE DU MODÈLE LOCAL" in text.upper() and "ne dispose pas" not in text
                print(f"RESULTAT {number} | {index} | {seconds:.0f} s | rédigé {'oui' if written else 'non'} | ticket attendu {'vu' if ticket and '#' + ticket in text else 'absent' if ticket else 'sans objet'}", flush=True)
                print("TEXTE", number, index, " / ".join(l.strip() for l in text.splitlines() if l.strip())[:1500], flush=True)
    except Exception as e: print(f"RESULTAT {number} | essai interrompu : {e!r}"[:600], flush=True)
    finally: close(p)

for number in sys.argv[1:]: version(number)
