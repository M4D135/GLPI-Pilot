import hashlib, json, os, pathlib, subprocess, time, urllib.request
from playwright.sync_api import sync_playwright
import faux_glpi

tmp = pathlib.Path(os.environ["RUNNER_TEMP"]); pack = tmp / "pack"; out = tmp / "preuves"; out.mkdir(exist_ok=True)
exe = pack / "GLPI-Pilot.exe"; failed = []
def check(ok, text):
    print(("PASS " if ok else "FAIL ") + text, flush=True)
    if not ok: failed.append(text)
def sha(path):
    with open(path, "rb") as f: return hashlib.file_digest(f, "sha256").hexdigest()
def close(process):
    subprocess.run(["taskkill", "/PID", str(process.pid)], capture_output=True)
    try: return process.wait(60)
    except subprocess.TimeoutExpired:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True); return "fermeture refusée"
def engines():
    text = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True).stdout.lower()
    return {n: text.count(n) for n in ("llama-server.exe", "opencode.exe")}

inventory = dict(reversed(l.split("  ", 1)) for l in (pack / "wad/SHA256SUMS.txt").read_text("utf-8").splitlines())
bad = [n for n, h in inventory.items() if not (pack / n).is_file() or sha(pack / n) != h]
check(not bad, f"après le correctif, {len(inventory)} fichiers conformes à la 5.9.22 {bad[:5]}")
known = {n.lower() for n in inventory}
extra = [p.relative_to(pack).as_posix() for p in pack.rglob("*") if p.is_file() and p.relative_to(pack).as_posix().lower() not in known]
print("INFO fichiers en plus :", [n for n in extra if not n.startswith("models/")][:12], flush=True)
print("INFO processeur :", subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).Name"], capture_output=True, text=True).stdout.strip(), flush=True)

# Start as a person does: no test mode, which ignores the models folder of the pack. The profile is the one of this throwaway machine.
state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; check(not state.exists(), "profil vierge"); state.mkdir()
(state / "settings.json").write_text(json.dumps({"PortalUrl": "http://127.0.0.1:18999/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
env = dict(os.environ)
# The application clears the environment that would let another program drive it. On this throwaway machine only, the administration setting of WebView2 opens its page to the check.
for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
faux_glpi.start(18999)
p = subprocess.Popen([str(exe)], cwd=pack, env=env)
QUESTIONS = ["Le VPN coupe toutes les dix minutes en télétravail. Que faire ?",
             "Rédige un message de deux phrases pour prévenir un collègue que son imprimante est réparée."]
page = None
try:
    for _ in range(120):
        try: urllib.request.urlopen("http://127.0.0.1:9333/json/version", timeout=2); break
        except OSError: time.sleep(1)
    else: raise RuntimeError("la page de l'application n'est pas joignable en usage normal")
    with sync_playwright() as pw:
        browser = pw.chromium.connect_over_cdp("http://127.0.0.1:9333")
        for _ in range(60):
            page = next((x for c in browser.contexts for x in c.pages if x.url.startswith("https://glpi-pilot.local/")), None)
            if page: break
            time.sleep(1)
        errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
        page.wait_for_selector("body[data-ready=true]", timeout=60000)
        call = "async name=>{const {api}=await import('/js/bridge.js');return await api.call(name)}"
        version = page.evaluate(call, "app.bootstrap")["version"]; check(version == "5.9.22", f"l'application annonce {version}")
        def models(): return page.evaluate(call, "relais.agent.status")
        for _ in range(60):
            status = models(); mine = next((m for m in status["models"] if m["id"] == "qwen3.8-4b-distill"), {})
            if mine.get("installed"): break
            time.sleep(1)
        print("INFO modèle :", {"choisi": status.get("selectedId"), "installé": mine.get("installed"), "remarque": status.get("selectionNotice")}, flush=True)
        check(mine.get("installed") is True and status.get("selectedId") == "qwen3.8-4b-distill", "l'application reconnaît et choisit le modèle livré")
        page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
        root = page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(4)
        def ask(number, question):
            before = root.locator(".assistant-bubble").count(); t = time.time()
            root.locator("textarea").first.fill(question); root.get_by_role("button", name="Envoyer").first.click(timeout=15000)
            started = False
            while time.time() - t < 900:
                time.sleep(2)
                if p.poll() is not None: check(False, f"question {number} : l'application s'est arrêtée (code {p.returncode})"); return ""
                pending = root.get_by_role("button", name="Arrêter", exact=True).count() > 0
                started |= pending
                if started and not pending or not pending and time.time() - t > 40: break
            bubbles = root.locator(".assistant-bubble"); text = bubbles.last.inner_text() if bubbles.count() > before else ""
            (out / f"reponse-{number}.txt").write_text(text, "utf-8"); page.screenshot(path=str(out / f"reponse-{number}.png"))
            print(f"INFO question {number} : {time.time() - t:.0f} s, moteurs {engines()}, réponse {text[:900]!r}", flush=True)
            return text
        first = ask(1, QUESTIONS[0]); check("version 7" in first and "indisponible" not in first, "la panne reçoit une réponse rédigée, avec la solution du ticket clos 42")
        print("INFO demandes reçues par le faux GLPI :", len(faux_glpi.seen), "dont écritures", sum(x.startswith("POST") for x in faux_glpi.seen), flush=True)
        root.get_by_role("button", name="Tout décharger").first.click(timeout=15000); time.sleep(2)
        dialog = page.locator("dialog[open] button", has_text="Tout décharger")
        if dialog.count(): dialog.last.click()
        for _ in range(60):
            if not any(engines().values()): break
            time.sleep(1)
        page.screenshot(path=str(out / "decharge.png"))
        check(p.poll() is None and engines()["llama-server.exe"] == 0, f"« Tout décharger » arrête les moteurs, l'application reste ouverte {engines()}")
        back = root.get_by_role("button", name="Réactiver l’IA")
        if back.count(): back.first.click(); time.sleep(3)
        second = ask(2, QUESTIONS[1]); check("imprimante" in second.lower() and "indisponible" not in second and len(second) > 60, "après le déchargement, une seconde réponse est rédigée")
        check(not errors, f"aucune erreur JavaScript {errors[:3]}")
except Exception as e:
    check(False, f"parcours interrompu : {e!r}"[:900])
    try: page.screenshot(path=str(out / "echec.png"))
    except Exception: pass
check((code := close(p)) == 0, f"fermeture normale (code {code})"); time.sleep(5)
check(not any(engines().values()), f"aucun moteur ne reste après la fermeture {engines()}")
for log in state.rglob("*.log"):
    if log.stat().st_size < 400000: (out / log.name).write_bytes(log.read_bytes())
raise SystemExit(bool(failed))
