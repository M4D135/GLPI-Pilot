"""Synthétise les relevés du banc de composants et du parcours de bibliothèque."""

import argparse
from pathlib import Path
import json
import re
import subprocess
import sys

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("dossier", type=Path)
parser.add_argument("--banc", type=Path, help="version du comparateur strict à utiliser")
parser.add_argument(
    "--reference-9b",
    type=Path,
    help="rapports comparables de la première campagne pour rejouer les mêmes cas du 9B",
)
parser.add_argument("--commit", help="révision Git complète du binaire qui a produit ces relevés")
args = parser.parse_args()
if args.commit and not re.fullmatch(r"[a-f0-9]{40}", args.commit):
    parser.error("--commit exige les 40 chiffres hexadécimaux de la révision mesurée")
w = args.dossier.resolve()
repo = Path(__file__).resolve().parents[5]
bench = args.banc or repo / "build-tools/relais_bench.py"
fixture = json.loads(
    (repo / "tests/TicketResolutionChecks/fixtures/bibliotheque.json").read_text()
)
tickets = {t["id"]: t for t in fixture["tickets"]}
questions = {q["id"]: q for q in fixture["questions"]}


def get(p):
    return json.loads(p.read_text())


def save(p, obj):
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n")


def norm(t):
    return " ".join(t.replace("’", "'").split())


def export(file, title, setting, complete, rows, model, reasoning):
    save(
        file,
        dict(
            format="glpi-aipilot-banc/1",
            application=title,
            **({"commit": args.commit} if args.commit else {}),
            modele=model,
            raisonnement=reasoning,
            reglageMoteur=setting,
            complet=complete,
            questions=rows,
        ),
    )


def compare(a, b, out):
    r = subprocess.run(
        [sys.executable, str(bench), "compare", "--strict", str(a), str(b)],
        capture_output=True,
        text=True,
    )
    out.write_text(r.stdout + r.stderr + "\nCode de sortie " + str(r.returncode) + "\n")
    return r.returncode


def generation(g):
    return dict(
        moteur="résident" if g["resident"] else "processus court",
        chargementPaye=g["loaded"],
        chargementMs=g["loadMs"],
        tokensRepris=g["reusedTokens"],
        tokensPrompt=g["promptTokens"],
        lecturePromptMs=g["promptMs"],
        tokensGeneres=g["generatedTokens"],
        generationMs=g["generationMs"],
        premiereSortieMs=g["firstOutputMs"],
        totalMs=g["totalMs"],
    )


def criteria(name, expected, actual, success):
    return dict(nom=name, attendu=expected, obtenu=actual, ok=success)


def make_row(row, cs):
    error = row.get("error")
    return dict(
        id=row["id"],
        question=row["question"],
        criteres=cs,
        dureeS=row["totalMs"] / 1000,
        verdict="erreur"
        if error
        else "observee"
        if not cs
        else "reussie"
        if all(c["ok"] for c in cs)
        else "echouee",
        erreur={"message": error} if error else None,
        generations=[
            generation(g) for g in row.get("gens", row.get("generations", []))
        ],
    )


def parcours():
    folder = w / "parcours"
    out = {}
    for suffix in ["sans", "avec"]:
        p = folder / ("parcours-" + suffix + ".json")
        if not p.exists():
            continue
        j = get(p)
        rows = []
        for row in j["rows"]:
            q = questions[row["id"]]
            cs = []
            if q["attendus"] and not row.get("error"):
                # Controlled fixture with verbatim stored solutions. The displayed quote must also match its own ticket.
                hits = []
                inaccurate = []
                for point in row["points"]:
                    ident = point["sourceKey"].rsplit(":", 1)[-1]
                    source = tickets.get(ident, {}).get("solution", "")
                    quoted = norm(point["quote"])
                    valid = len(quoted) >= 8 and quoted in norm(source)
                    if not valid:
                        inaccurate.append(ident)
                    if ident in q["attendus"] and valid:
                        hits.append(ident)
                cs = [
                    criteria(
                        "citation exacte d’un ticket attendu",
                        ",".join(q["attendus"]),
                        ",".join(hits) or "absente",
                        bool(hits),
                    ),
                    criteria(
                        "chaque citation appartient à sa source",
                        "toutes",
                        ",".join(inaccurate) if inaccurate else "toutes",
                        not inaccurate and bool(row["points"]),
                    ),
                ]
            elif q["id"] == "hors-1" and not row.get("error"):
                msg = row["message"].strip()
                # These are explicit product messages from RelaisPrompts and RelaisChatPolicy.
                # An empty reply or an answer that merely mentions missing evidence cannot pass.
                explicit = (
                    "Je n’ai trouvé ni ticket résolu ni fiche sur ce sujet, et je préfère ne pas inventer.",
                    "Je ne dispose pas d’une source vérifiée suffisante pour répondre à cette question.",
                )
                ok = (
                    not row["points"]
                    and not row["sources"]
                    and msg.startswith(explicit)
                )
                cs = [
                    criteria(
                        "abstention explicite sans citation",
                        "oui",
                        "oui" if ok else "non",
                        ok,
                    )
                ]
            # The shipped follow-up has no expected solution, so it remains observed even when successfully delivered.
            outrow = make_row(row, cs)
            if row.get("passagesMs") is not None:
                outrow["parcours"] = {"passagesMs": row["passagesMs"]}
            rows.append(outrow)
        out[suffix] = folder / ("parcours-" + suffix + "-strict.json")
        export(
            out[suffix],
            "Cœur TicketLibraryRelaisAssistant, macOS CPU, cas synthétiques",
            suffix,
            j["complete"],
            rows,
            j["modelId"],
            "fast",
        )
    if len(out) == 2:
        compare(out["sans"], out["avec"], folder / "comparaison-stricte.txt")


def model():
    data = w / "generation-9b.json"
    if not data.exists():
        return
    j = get(data)
    for mode in j["modes"]:
        rows = []
        for row in j["results"]:
            if row["mode"] != mode or row["pass"] != "mesure":
                continue
            quality = row["quality"]
            cs = [
                criteria(
                    "GenerationSweep.Assess",
                    "conforme",
                    "conforme" if quality["passed"] else quality["reason"],
                    quality["passed"],
                )
            ]
            rows.append(make_row(row, cs))
        export(
            w / ("generation-9b-" + mode + "-strict.json"),
            "Composant de génération, macOS CPU",
            mode,
            j["complete"] and len(rows) == len(j["caseIds"]),
            rows,
            j["id"],
            mode,
        )
        if args.reference_9b:
            names = {"fast": "rapide", "balanced": "equilibre", "deep": "approfondi"}
            original = get(args.reference_9b / ("neuf-" + names[mode] + ".json"))
            previous = {row["id"]: row for row in original["questions"]}
            original["questions"] = [previous[key] for key in j["caseIds"]]
            source = w / ("reference-" + mode + ".json")
            save(source, original)
            compare(
                source,
                w / ("generation-9b-" + mode + "-strict.json"),
                w / ("compare-reference-" + mode + ".txt"),
            )
    for a, b in zip(j["modes"], j["modes"][1:]):
        compare(
            w / ("generation-9b-" + a + "-strict.json"),
            w / ("generation-9b-" + b + "-strict.json"),
            w / ("compare-9b-" + a + "-" + b + ".txt"),
        )


def dense(stem="recherche", inverse=False):
    source = w / (stem + ".json")
    if not source.exists():
        return
    trial = get(source)
    reports = []
    for order, label, clock in [
        ("before", "désactivé", "searchMs"),
        ("after", "activé", "combinedMs"),
    ]:
        rows = []
        for row in trial["results"]:
            best = row[order][0]["Id"]
            correct = best == row["expected"]
            rows.append(
                dict(
                    id=row["id"],
                    question=row["question"],
                    dureeS=row[clock] / 1000,
                    verdict="reussie" if correct else "echouee",
                    criteres=[
                        criteria("premier passage", row["expected"], best, correct)
                    ],
                )
            )
        report = w / (stem + "-" + order + ".json")
        export(
            report,
            "Mesure des composants BGE sur corpus synthétique, macOS arm64",
            label,
            True,
            rows,
            "bge-m3",
            "sans objet",
        )
        reports.append(report)
    if inverse:
        reports.reverse()
    compare(*reports, w / (stem + "-compare.txt"))


def mini():
    source = w / "generation-4b.json"
    if not source.exists():
        return
    trial = get(source)
    prompts = get(w / "questions-generation.json")
    reports = []
    for variant in ["official", "source-focused"]:
        rows = []
        for row in trial["results"]:
            if row["variant"] != variant:
                continue
            quality = row["quality"]
            observed = dict(
                row,
                id=row["case"] + "-" + row["cache"],
                question=prompts[row["case"]],
            )
            rows.append(
                make_row(
                    observed,
                    [
                        criteria(
                            "Verdict GenerationSweep.Assess",
                            "conforme",
                            quality["reason"] or "conforme",
                            quality["passed"],
                        )
                    ],
                )
            )
        report = w / ("generation-4b-" + variant + "-strict.json")
        export(
            report,
            "Composant de génération / GenerationSweep",
            variant,
            trial["complete"],
            rows,
            trial["modelId"],
            "off",
        )
        reports.append(report)
    compare(*reports, w / "generation-4b-compare.txt")


dense()
dense("recherche-inverse", inverse=True)
mini()
parcours()
model()
