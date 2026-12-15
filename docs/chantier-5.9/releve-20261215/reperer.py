#!/usr/bin/env python3
"""Repérage local, sans écriture, des réponses de la campagne fictive B."""
import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import unicodedata

COMMITS = ("d70cdf0", "6ebb327", "32a964f")
MAX = 64 * 1024 * 1024
# Un nom est un filtre de recherche, jamais une preuve de provenance.
EXCLU = re.compile(r"priv[ea]|confident|reel|(?:^|[^a-z0-9])(?:live|real|prod|"
                   r"(?:series?|jeux?|lot|run|banc|bench|journal|test|reponses?|resultats?)?[ndum]+[0-9]*)(?:$|[^a-z0-9])")
ESSAI = re.compile(r"(?:^|[^a-z0-9])(?:b[0-9]*|144|invent[a-z]*|ficti[a-z]*|synthe[a-z]*|"
                   r"essais?|tests?|bench|banc|reponses?|answers?|resultats?|results?|"
                   r"avant|apres|(?:d70cdf0|6ebb327|32a964f)[0-9a-f]*)(?:$|[^a-z0-9])")
ERREURS = (ValueError, KeyError, TypeError, OSError, RecursionError)


def normaliser(nom):
    return "".join(c for c in unicodedata.normalize("NFD", nom.casefold())
                   if not unicodedata.combining(c))


def exclu(nom):
    return nom.casefold() == ".git" or EXCLU.search(normaliser(nom))


def chemin(p):
    # Ne pas résoudre un lien, même dans les dossiers parents.
    p = Path(os.path.abspath(p))
    if any(x.is_symlink() for x in (*reversed(p.parents), p)):
        raise ValueError
    return p


def emplacement(p):
    p = chemin(p)
    noms = p.parts
    if noms[:3] in (("/", "private", "tmp"), ("/", "private", "var")):
        noms = noms[2:]  # Dossiers temporaires physiques de macOS.
    if any(exclu(n) for n in noms):
        raise ValueError
    return p


def lire(p):
    info = p.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_size > MAX:
        raise ValueError
    flags = getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    with os.fdopen(os.open(p, os.O_RDONLY | flags | getattr(os, "O_BINARY", 0)), "rb") as f:
        contenu = f.read(MAX + 1)
    if len(contenu) > MAX:
        raise ValueError
    return contenu.decode("utf-8-sig")


def objet(paires):
    d = dict(paires)
    if len(d) != len(paires):
        raise ValueError
    return d


def reference(p):
    qs = json.loads(lire(emplacement(p)), object_pairs_hook=objet)["questions"]
    attendu = {f"B{i:02}-{j:02}" for i in range(1, 13) for j in range(1, 13)}
    if not isinstance(qs, dict) or set(qs) != attendu:
        raise ValueError
    index = defaultdict(list)
    for k in sorted(qs):
        texte = qs[k]["texte"]
        if not isinstance(texte, str) or not texte:
            raise ValueError
        index[texte].append(k)
    return sorted(qs), index


def lignes(texte, extension):
    fmt = extension[1:].upper()
    try:
        rows = json.loads(texte, object_pairs_hook=objet)
    except json.JSONDecodeError:
        rows = [json.loads(l, object_pairs_hook=objet) for l in texte.split("\n") if l.strip()]
        fmt = "JSONL"
    if isinstance(rows, dict):
        if rows.get("source") == "live" or rows.get("confidentielle"):
            raise ValueError
        rows = next((rows[k] for k in ("reponses", "resultats", "rows", "results", "questions")
                     if isinstance(rows.get(k), list)), [rows])
    if not isinstance(rows, list) or not rows or not all(isinstance(r, dict) for r in rows):
        raise ValueError
    if any(r.get("source") == "live" or r.get("confidentielle") for r in rows):
        raise ValueError
    if rows[0].get("type") == "debut":
        if (rows[0].get("format") != "glpi-aipilot-journal/1" or rows[-1].get("type") != "fin"
                or any(r.get("type") not in ("question", "avis") for r in rows[1:-1])):
            raise ValueError
        rows = [r for r in rows if r.get("type") == "question"]
        fmt += " journal/1"
    return fmt, rows


def identifier(p, ref):
    cles, index = ref
    fmt, rows = lignes(lire(p), p.suffix)
    possibles, cartes, textes = [], 0, 0
    for r in rows:
        if r.get("type", "question") != "question":
            raise ValueError
        ident = r.get("id", r.get("questionId"))
        q = r.get("question")
        if ident is not None:
            if not isinstance(ident, str):
                raise ValueError
            ident = ident.upper()
            if ident not in cles or (q is not None and ident not in index.get(q, ())):
                raise ValueError
            possibles.append([ident])
        elif q in index:
            possibles.append(index[q])
        else:
            raise ValueError
        textes += q is not None
        rep = r.get("reponseComplete", r.get("reponse", r.get("answer")))
        if isinstance(rep, dict):
            cartes += isinstance(r.get("cartes"), list) or (
                isinstance(rep.get("sources"), list) and isinstance(rep.get("similar"), list))
            rep = rep.get("answer") or rep.get("message") or rep.get("texte")
        else:
            cartes += isinstance(r.get("cartes", r.get("listed")), list)
        if not isinstance(rep, str):
            raise ValueError  # Exclut les seuls compteurs et les jeux de questions.
    if not rows:
        raise ValueError
    ordre = len(rows) == len(cles) and all(k in ids for k, ids in zip(cles, possibles))
    distincts = len(cles) if ordre else len({ids[0] for ids in possibles if len(ids) == 1})
    ambigu = sum(len(ids) > 1 for ids in possibles)
    return dict(format=fmt, lignes=len(rows), questions_distinctes=distincts,
                couverture="complète" if distincts == len(rows) == len(cles) else "partielle",
                textes_exacts=textes, listes_cartes=cartes, ambigus=0 if ordre else ambigu,
                par_ordre=ambigu if ordre else 0)


def exports(dossiers, ref):
    trouves, visites = [], set()
    for numero, racine in enumerate(dossiers, 1):
        racine = emplacement(racine)
        if not racine.is_dir():
            raise ValueError
        for rep, dirs, fichiers in os.walk(racine, followlinks=False):
            dirs[:] = sorted(n for n in dirs if not exclu(n) and not (Path(rep) / n).is_symlink())
            for nom in sorted(fichiers):
                p = Path(rep) / nom
                relatif = p.relative_to(racine)
                if (p.suffix.lower() not in (".json", ".jsonl") or exclu(nom) or p in visites or p.is_symlink()
                        or not ESSAI.search(normaliser(str(Path(racine.name) / relatif)))):
                    continue
                visites.add(p)
                try:
                    info = identifier(p, ref)
                except ERREURS:
                    continue
                trouves.append(dict(dossier=numero, chemin=str(relatif), **info))
    return trouves


def depot(repo):
    repo = chemin(repo)
    if (repo / ".git").is_symlink() or not (repo / ".git").exists():
        raise ValueError
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_OPTIONAL_LOCKS="0", GIT_NO_LAZY_FETCH="1", GIT_ALLOW_PROTOCOL="",
               GIT_NO_REPLACE_OBJECTS="1", GIT_TERMINAL_PROMPT="0",
               GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)

    def git(*args, codes=(0,)):
        res = subprocess.run(["git", "-C", str(repo), "-c", "core.fsmonitor=false",
                              "-c", "core.hooksPath=" + os.devnull, *args],
                             env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                             stderr=subprocess.DEVNULL, timeout=30)
        if res.returncode not in codes:
            raise ValueError
        return res.returncode, res.stdout.strip()

    # Les noms des branches ou étiquettes ne peuvent pas remplacer un objet absent.
    objets = {}
    for k in COMMITS:
        sha = git("rev-parse", "--disambiguate=" + k)[1]
        if re.fullmatch(rb"[a-f0-9]{40}(?:[a-f0-9]{24})?", sha) and git("cat-file", "-t", sha)[1] == b"commit":
            objets[k] = sha.decode()
    incomplet = git("rev-parse", "--is-shallow-repository")[1] == b"true"
    ancetres = {}
    for a, sha in objets.items():
        for b, autre in objets.items():
            if a != b:
                code, _ = git("merge-base", "--is-ancestor", sha, autre, codes=(0, 1, 128))
                ancetres[a + " -> " + b] = True if code == 0 else False if code == 1 and not incomplet else None
    modifie = None
    # Ne pas déclencher de filtre externe configuré localement sur les fichiers.
    if git("config", "--name-only", "--get-regexp", r"^filter\..*\.(clean|process)$", codes=(0, 1))[0] == 1:
        modifie = bool(git("status", "--porcelain=v1", "--untracked-files=normal",
                           "--ignore-submodules=all")[1])
    return dict(commits={k: objets.get(k) for k in COMMITS}, ancetres=ancetres,
                historique_tronque=incomplet, modifie=modifie)


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("dossiers", nargs="*", type=Path, help="dossiers de test B explicites, dans l’ordre")
    cli.add_argument("--reference", type=Path, default=Path(__file__).with_name("reference.json"))
    cli.add_argument("--repo", type=Path, help="racine locale de GLPI-Pilot")
    o = cli.parse_args()
    if not o.dossiers and not o.repo:
        cli.error("Indiquer un dossier d’essais ou --repo.")
    bilan, code = {}, 0
    if o.dossiers:
        try:
            bilan["exports_potentiels"] = exports(o.dossiers, reference(o.reference))
        except ERREURS:
            bilan["erreur_exports"] = "Dossier exclu, inaccessible ou référence invalide."
            code = 1
    if o.repo:
        try:
            bilan["git"] = depot(o.repo)
        except ERREURS + (subprocess.SubprocessError,):
            bilan["erreur_git"] = "Inspection Git locale impossible."
            code = 1
    print(json.dumps(bilan, ensure_ascii=True, indent=2))
    return code


if __name__ == "__main__":
    sys.exit(main())
