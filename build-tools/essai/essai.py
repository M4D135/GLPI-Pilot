import hashlib, json, os, pathlib, subprocess, time, urllib.request, zipfile
from playwright.sync_api import sync_playwright

tmp = pathlib.Path(os.environ["RUNNER_TEMP"]); pack = tmp / "pack"; out = tmp / "preuves"; out.mkdir(exist_ok=True)
exe = pack / "GLPI-Pilot.exe"
failed = []
def check(ok, text):
    print(("PASS " if ok else "FAIL ") + text, flush=True)
    if not ok: failed.append(text)
def sha(path):
    with open(path, "rb") as f: return hashlib.file_digest(f, "sha256").hexdigest()
def grab(name):
    subprocess.run(["powershell", "-NoProfile", "-Command",
        "Add-Type -AssemblyName System.Windows.Forms,System.Drawing;$b=[Windows.Forms.SystemInformation]::VirtualScreen;"
        "$i=New-Object Drawing.Bitmap $b.Width,$b.Height;[Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location,[Drawing.Point]::Empty,$b.Size);"
        f"$i.Save('{out / name}')"])
def close(process):
    subprocess.run(["taskkill", "/PID", str(process.pid)], capture_output=True)
    try: return process.wait(40)
    except subprocess.TimeoutExpired:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True); return "fermeture refusée"

inventory = dict(reversed(l.split("  ", 1)) for l in (pack / "wad/SHA256SUMS.txt").read_text("utf-8").splitlines())
bad = [n for n, h in inventory.items() if not (pack / n).is_file() or sha(pack / n) != h]
check(not bad, f"inventaire du pack extrait : {len(inventory)} fichiers conformes {bad[:5]}")
for line in (pack / "models/SHA256SUMS.txt").read_text().splitlines():
    value, name = line.split("  ", 1); check(sha(pack / "models" / name) == value, f"modèle {name}")
with zipfile.ZipFile(next((tmp / "brouillon").glob("*vers*.zip"))) as z:
    other = [n for n in z.namelist() if (pack / n).read_bytes() != z.read(n)]
check(not other, f"le correctif donne les mêmes fichiers que le pack complet {other}")
meta = json.loads((pack / "wad/version.json").read_text("utf-8")); check(meta["version"] == "5.9.22", "version.json en 5.9.22")

# 1. Normal start, exactly as on a new workstation: no test mode, empty profile.
root = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; log = root / "Logs/demarrage-dernier.log"
check(not root.exists(), "profil vierge avant le premier démarrage")
t = time.time(); p = subprocess.Popen([str(exe)], cwd=pack); ready = False
while time.time() - t < 150 and p.poll() is None and not ready:
    time.sleep(1); ready = log.is_file() and "[PRÊT]" in log.read_text("utf-8", "replace")
check(ready, f"démarrage normal prêt en {time.time() - t:.0f} s (code {p.poll()})")
time.sleep(4); grab("demarrage-normal.png")
title = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-Process -Id {p.pid}).MainWindowTitle"], capture_output=True, text=True).stdout.strip()
check(bool(title), f"fenêtre visible : {title!r}")
check((code := close(p)) == 0, f"fermeture normale (code {code})")
if log.is_file(): (out / "demarrage-normal.log").write_bytes(log.read_bytes())
time.sleep(8)

# 2. Guarded test start: read the page inside the delivered WebView.
state = tmp / "GLPI-Pilot-Checks-Essai"; state.mkdir()
(state / "settings.json").write_text(json.dumps({"PortalUrl": "https://glpi.example.invalid/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
env = os.environ | {"GLPI_PILOT_TEST_MODE": "1", "GLPI_PILOT_TEST_ROOT": str(state)}
p = subprocess.Popen([str(exe), "--test-port", "9333"], cwd=pack, env=env)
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
        errors = []; page.on("pageerror", lambda e: errors.append(str(e)))
        page.wait_for_selector("body[data-ready=true]", timeout=60000)
        call = "async name=>{const {api}=await import('/js/bridge.js');return await api.call(name)}"
        version = page.evaluate(call, "app.bootstrap")["version"]
        check(version == "5.9.22", f"l'application annonce {version}")
        for route in ("home", "relais", "settings"):
            if not page.locator(f".page-content[data-page={route}]").count():
                page.locator(f"nav [data-page={route}], [data-page={route}]:not(.page-content)").first.click(timeout=15000)
                page.wait_for_selector(f".page-content[data-page={route}]", timeout=30000)
            time.sleep(4)
            check(page.locator(f".page-content[data-page={route}]").count() == 1, f"page {route} affichée")
            page.screenshot(path=str(out / f"page-{route}.png"))
        for name in ("relais.harness.status", "relais.agent.status"):
            try: value = page.evaluate(call, name)
            except Exception as e: value = {"erreur": str(e)[:300]}
            (out / f"{name}.json").write_text(json.dumps(value, ensure_ascii=False, indent=1), "utf-8"); print("INFO", name, json.dumps(value, ensure_ascii=False)[:1500], flush=True)
        check(not errors, f"aucune erreur JavaScript {errors[:3]}")
except Exception as e:
    check(False, f"parcours interrompu : {e!r}"[:900]); grab("echec.png")
check((code := close(p)) == 0, f"fermeture après le parcours (code {code})")
raise SystemExit(bool(failed))
