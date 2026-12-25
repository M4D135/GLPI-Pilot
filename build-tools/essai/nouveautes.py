"""Les nouveautés de la 6.2 dans le vrai pack : une image posée dans le presse-papiers de Windows et collée par Ctrl + V, une fausse alerte lue dans une image,
une réponse arrêtée en cours, et un GLPI qui tombe pendant l'usage puis revient. Aucune donnée réelle : les textes sont inventés."""
import base64, json, os, pathlib, re, subprocess, sys, time, urllib.request
from playwright.sync_api import sync_playwright
import faux_glpi

pack = pathlib.Path(sys.argv[1]); out = pathlib.Path(sys.argv[2]); out.mkdir(parents=True, exist_ok=True)
state = pathlib.Path(os.environ["LOCALAPPDATA"]) / "GLPI-Pilot"; PORT = 18999; red = []
SHARE = ["Windows ne peut pas accéder à \\\\srv-exemple\\commun", "Vérifiez l’orthographe du nom. Sinon, il existe peut-être un problème avec", "votre réseau. Code d’erreur : 0x80070035", "Le chemin réseau n’a pas été trouvé."]
SCAM = ["Votre ordinateur est bloqué", "Un virus a été détecté. N’éteignez pas votre PC.", "Appelez le support Microsoft : 01 99 00 12 34"]
VPN = "Le VPN coupe toutes les dix minutes en télétravail. Que faire ?"
DRAW = """
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
$lines = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{lines}')) -split "`n"
$image = New-Object Drawing.Bitmap {w}, {h}, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
$paint = [Drawing.Graphics]::FromImage($image); $paint.Clear([Drawing.Color]::{back}); $paint.TextRenderingHint = 'ClearTypeGridFit'
$paint.FillRectangle([Drawing.Brushes]::White, {x}, {y}, 560, 36 + {step} * $lines.Count)
$font = New-Object Drawing.Font 'Segoe UI', {size}, ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
for ($n = 0; $n -lt $lines.Count; $n++) {{ $paint.DrawString($lines[$n], $font, [Drawing.Brushes]::Black, [single]({x} + 16), [single]({y} + 16 + {step} * $n), [Drawing.StringFormat]::GenericTypographic) }}
$image.Save('{png}')
[Windows.Forms.Clipboard]::SetImage($image)
'image ' + [Windows.Forms.Clipboard]::ContainsImage()
"""

def check(ok, text):
    print(("PASS " if ok else "FAIL ") + text, flush=True)
    if not ok: red.append(text)
def info(*parts): print("INFO", *parts, flush=True)
flat = lambda text: " / ".join(l.strip() for l in text.splitlines() if l.strip())

def copied(lines, name, whole=False, size=12):
    """L'image va dans le presse-papiers de Windows, comme après Windows + Maj + S ou Impr. écran."""
    w, h, x, y, back = (1920, 1080, 700, 420, "SteelBlue") if whole else (592, 60 + 20 * len(lines), 0, 0, "White")
    text = DRAW.format(lines=base64.b64encode("\n".join(lines).encode()).decode(), w=w, h=h, x=x, y=y, back=back, size=size, step=20, png=out / f"{name}.png")
    script = out / "image.ps1"; script.write_text(text, "utf-8-sig")
    said = subprocess.run(["powershell", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", str(script)], capture_output=True, text=True); script.unlink()
    info(name, ": presse-papiers,", said.stdout.strip(), said.stderr.strip()[:300]); return "True" in said.stdout

for hive in ("HKLM", "HKCU"):
    subprocess.run(["reg", "add", hive + r"\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments", "/v", "GLPI-Pilot.exe", "/t", "REG_SZ",
        "/d", "--remote-debugging-address=127.0.0.1 --remote-debugging-port=9333", "/f"], capture_output=True)
server = faux_glpi.start(PORT); state.mkdir(parents=True, exist_ok=True)
(state / "settings.json").write_text(json.dumps({"PortalUrl": f"http://127.0.0.1:{PORT}/glpi/front/ticket.php", "Interface": {"OnboardingCompleted": True},
    "Automation": {"CollectOnStartup": False, "ScheduledExtraction": False, "ResumeAfterReconnect": False}, "History": {"RestoreLastOnStartup": False}}), "utf-8")
CALL = "async ([name,args])=>{const {api}=await import('/js/bridge.js');return await api.call(name,args||{})}"
TALK = "async()=>{const {talk}=await import('/js/pages/assistant/question.js');return JSON.parse(JSON.stringify({state:talk.state,view:talk.view||null,letter:talk.letter||null,message:talk.message||'',notice:talk.notice||'',error:talk.error||''}))}"
p = subprocess.Popen([str(pack / "GLPI-Pilot.exe")], cwd=pack); errors = []

def until(test, seconds, step=1.0):
    t = time.time()
    while time.time() - t < seconds:
        if test(): return time.time() - t
        time.sleep(step)
    return None

def assistant(page):
    page.locator("nav [data-page=assistant], [data-page=assistant]:not(.page-content)").first.click(timeout=15000)
    box = page.locator(".as-page textarea[data-focus=input]"); box.wait_for(timeout=30000); note = page.locator(".as-hint.is-note")
    info("connexion :", json.dumps(page.evaluate(CALL, ["relais.agent.connect", {}]), ensure_ascii=False)[:200]); time.sleep(15)
    def paste(lines, name, whole=False):
        box.fill(""); check(copied(lines, name, whole), f"{name} : l'image est dans le presse-papiers de Windows"); page.bring_to_front(); box.click(); page.keyboard.press("Control+v")
        took = until(lambda: note.count() and note.first.is_visible() and "Je lis" not in note.first.inner_text() and note.first.inner_text().strip(), 150, .3)
        said, read = note.first.inner_text() if note.count() else "", box.input_value(); page.screenshot(path=str(out / f"{name}-lue.png"))
        info(f"{name} : lue en {took and round(took, 1)} s : {flat(read)!r} | {said}"); check(took is not None and "Texte lu dans l’image" in said, f"{name} : la page dit que le texte vient de l'image"); return read
    def answer(name):
        box.press("Enter"); t = time.time(); talk = {}
        while time.time() - t < 900:
            time.sleep(1); talk = page.evaluate(TALK)
            if talk["state"] != "working" and time.time() - t > 3: break
        page.screenshot(path=str(out / f"{name}-reponse.png")); info(f"{name}, {time.time() - t:.0f} s :", talk["state"], "| message :", flat(talk["message"])[:600], "| avis :", talk["notice"], "| erreur :", talk["error"])
        return talk, page.locator(".as-page").inner_text()
    read = paste(SHARE, "partage"); check("0x80070035" in read, "partage : le code d'erreur est juste"); info("partage : le chemin du dossier est", "lu" if "srv-exemple" in read else "absent du texte lu, limite écrite dans les notes")
    talk, _ = answer("partage"); check(talk["state"] == "answer" and not talk["error"], "partage : la question collée reçoit une réponse")
    page.locator(".as-page [data-focus=fresh]").click(); time.sleep(1)
    read = paste(SHARE, "ecran-entier", True); check("0x80070035" in read, "écran entier : le code d'erreur est juste")
    read = paste(SCAM, "arnaque"); check("01 99 00 12 34" in read, "arnaque : le numéro affiché est lu")
    talk, seen = answer("arnaque"); check("Fausse alerte probable, l’arnaque au faux support" in seen and "Personne ne doit l’appeler" in seen, "arnaque : un technicien lit la consigne")
    info("arnaque, vu :", flat(seen)[:900])
    page.locator(".as-page [data-focus='mode:user']").click(); time.sleep(1); box.fill(" ".join(SCAM)); talk, seen = answer("arnaque-demandeur")
    check("très probablement une arnaque" in seen and "N’appelez pas" in seen, "arnaque : un demandeur lit la consigne écrite pour lui"); info("arnaque, vu par un demandeur :", flat(seen)[:900])
    page.locator(".as-page [data-focus=leave]").click(); time.sleep(1)

def atelier(page):
    global server
    page.locator("nav [data-page=relais], [data-page=relais]:not(.page-content)").first.click(timeout=15000)
    root = page.locator(".page-content[data-page=relais]"); root.wait_for(timeout=30000); time.sleep(20)
    box, head = root.locator("textarea").first, root.locator(".assistant-state"); again = head.get_by_role("button", name="Réessayer", exact=True); stop = root.get_by_role("button", name="Arrêter", exact=True)
    info("atelier, au départ :", flat(head.inner_text())); check("Session GLPI ouverte" in head.inner_text(), "atelier : la session est ouverte")
    check(copied(SHARE, "atelier-partage"), "atelier : l'image est dans le presse-papiers"); page.bring_to_front(); box.click(); page.keyboard.press("Control+v")
    until(lambda: "0x80070035" in box.input_value(), 60, .3); info("atelier, texte collé :", repr(flat(box.input_value()))); check("0x80070035" in box.input_value(), "atelier : la case accepte la capture"); box.fill("")
    # En direct, la page montre d'abord un nombre de résultats, puis lit un ticket. Arrêter à ce moment : le nombre est retiré, l'extrait lu se revoit.
    said = lambda selector: page.evaluate("s=>{const all=[...document.querySelectorAll('.page-content[data-page=relais] '+s)];return all.length?all.at(-1).innerText:''}", selector)
    box.fill(VPN); root.get_by_role("button", name="Envoyer").first.click(timeout=15000); told = []; t = time.time()
    while time.time() - t < 300:
        now = flat(said(".assistant-early"))
        if now and now not in told: told.append(now); info(f"atelier, premiers éléments après {time.time() - t:.0f} s :", now[:400]); page.screenshot(path=str(out / "atelier-premiers.png"))
        if re.search(r"[1-9]\d* fiches? relues?", said(".assistant-bubble")) or not stop.count() and time.time() - t > 5: break
        time.sleep(.3)
    check(bool(told), "atelier : les premiers éléments s'affichent pendant la recherche"); running = stop.count() and stop.first.is_visible(); info("atelier, avant l'arrêt :", flat(said(".assistant-bubble"))[:600]); check(running, "atelier : un ticket est lu avant la fin de la réponse")
    if running:
        stop.first.click(); until(lambda: "Réponse arrêtée" in said(".assistant-bubble"), 60, .3); time.sleep(4); text = said(".assistant-bubble"); page.screenshot(path=str(out / "atelier-arret.png")); info("atelier, après l'arrêt :", flat(text)[:900])
        check("Réponse arrêtée" in text and "Première recherche GLPI" not in text, "atelier : la réponse est dite arrêtée, le nombre provisoire est retiré")
        review = root.get_by_role("button", name="Revoir", exact=False); check(review.count() > 0, "atelier : l'extrait lu avant l'arrêt est proposé")
        if review.count():
            # L'extrait relu reste replié : il peut contenir des données personnelles.
            review.last.click(); unfold = root.get_by_text("Lire l’extrait", exact=True); until(lambda: unfold.count() or "Aucun extrait" in said(".assistant-bubble"), 120, .5)
            if unfold.count(): unfold.last.click(); time.sleep(1)
            page.screenshot(path=str(out / "atelier-extrait.png"))
            info("atelier, extrait revu :", flat(said(".assistant-bubble"))[:900]); check("réinstallé en version 7" in said(".assistant-bubble"), "atelier : l'extrait revu montre la solution du ticket")
    # GLPI tombe pendant l'usage.
    server.shutdown(); server.server_close(); info("GLPI est coupé"); t = time.time()
    box.fill("Le badge est refusé au portillon nord depuis ce matin."); root.get_by_role("button", name="Envoyer").first.click(timeout=15000)
    until(lambda: "n’a pas répondu" in head.inner_text() and not stop.count(), 900); time.sleep(2); page.screenshot(path=str(out / "atelier-panne.png"))
    info(f"atelier, GLPI coupé, {time.time() - t:.0f} s :", flat(head.inner_text()), "|", flat(root.locator(".assistant-bubble").last.inner_text())[:700])
    check("GLPI n’a pas répondu" in head.inner_text() and "Session GLPI ouverte" not in head.inner_text(), "atelier : il dit que GLPI n'a pas répondu"); check(again.is_visible(), "atelier : « Réessayer » est proposé")
    check(VPN in root.inner_text(), "atelier : la conversation est toujours là")
    again.click(); until(lambda: "interrogé" not in head.inner_text(), 120); time.sleep(1); info("atelier, réessayé trop tôt :", flat(head.inner_text())); check("GLPI ne répond toujours pas" in root.inner_text(), "atelier : « Réessayer » dit que GLPI ne répond toujours pas")
    server = faux_glpi.start(PORT); info("GLPI est revenu"); again.click(); until(lambda: "Session GLPI ouverte" in head.inner_text(), 120); time.sleep(1); page.screenshot(path=str(out / "atelier-retour.png"))
    info("atelier, GLPI revenu :", flat(head.inner_text())); check("Session GLPI ouverte" in head.inner_text() and not again.is_visible(), "atelier : GLPI revenu, la session est dite ouverte")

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
        for part in [part for part in (assistant, atelier) if os.environ.get("SEULEMENT", part.__name__) == part.__name__]:
            try: part(page)
            except Exception as e:
                check(False, f"{part.__name__} interrompu : {e!r}"[:900])
                try: page.screenshot(path=str(out / f"panne-{part.__name__}.png"))
                except Exception: pass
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
