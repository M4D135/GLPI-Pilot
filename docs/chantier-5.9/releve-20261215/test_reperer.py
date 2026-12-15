"""Essais synthétiques et dépôts Git éphémères, sans serveur ni données réelles."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import reperer


class Reperage(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.essais = self.base / "essais-B"
        self.essais.mkdir()
        self.ref = self.base / "reference.json"
        self.rows = [{"id": f"B{i:02}-{j:02}", "question": f"Exemple {i if j != 10 else 0}-{j}",
                      "reponse": "TEXTE_A_MASQUER", "cartes": []}
                     for i in range(1, 13) for j in range(1, 13)]
        self.ref.write_text(json.dumps({"questions": {r["id"]: {"texte": r["question"]}
                                                     for r in self.rows}}), encoding="utf-8")
        self.index = reperer.reference(self.ref)

    def lancer(self, *args, code=0):
        p = subprocess.run([sys.executable, "-B", reperer.__file__, "--reference", self.ref, *args],
                           cwd=self.base, capture_output=True, text=True, timeout=15)
        self.assertEqual(p.returncode, code, p.stderr)
        self.assertNotIn("TEXTE_A_MASQUER", p.stdout + p.stderr)
        self.assertNotIn(str(self.base), p.stdout)
        return json.loads(p.stdout) if p.stdout else {}

    def fichier(self, nom, contenu):
        p = self.essais / nom
        p.parent.mkdir(exist_ok=True, parents=True)
        p.write_text(json.dumps(contenu) if p.suffix == ".json" else
                     "".join(json.dumps(r) + "\n" for r in contenu), encoding="utf-8-sig")
        return p

    def test_passages(self):
        self.fichier("d70cdf0.json", [dict(r, id=r["id"].lower()) for r in self.rows[::-1]])
        self.fichier("autre/resultats.jsonl", self.rows[:2] * 2)
        a, b = self.lancer(self.essais, self.essais)["exports_potentiels"]
        self.assertEqual((a["questions_distinctes"], a["couverture"], a["listes_cartes"]),
                         (144, "complète", 144))
        self.assertEqual((b["format"], b["questions_distinctes"], b["couverture"]),
                         ("JSONL", 2, "partielle"))
        self.assertNotIn("commit", a)

    def test_questions_sans_identifiant(self):
        rows = [{"type": "question", "question": r["question"],
                 "reponse": {"answer": r["reponse"], "sources": [], "similar": []}} for r in self.rows]
        self.fichier("a.jsonl", [{"type": "debut", "format": "glpi-aipilot-journal/1"},
                                 *rows, {"type": "avis"}, {"type": "fin"}])
        self.fichier("b.json", rows[:11])
        self.fichier("c.json", [{"id": "B02-06", "reponseComplete": "TEXTE_A_MASQUER"}])
        a, b, c = self.lancer(self.essais)["exports_potentiels"]
        self.assertEqual((a["questions_distinctes"], a["par_ordre"], a["listes_cartes"]), (144, 12, 144))
        self.assertEqual((b["questions_distinctes"], b["ambigus"]), (10, 1))
        self.assertEqual((c["questions_distinctes"], c["listes_cartes"], c["textes_exacts"]), (1, 0, 0))

    def test_filtrage_avant_lecture(self):
        for nom in (".git/b.json", "PRIVÉ/essai.json", "journal-PRIVE.jsonl",
                    "archives/serieM/run.json", "serie-N/test.json", "D06/avant.json",
                    "U/avant.json", "reelles-b.json", "NDU-B.jsonl", "essai-B.txt"):
            self.fichier(nom, self.rows[:1])
        p = self.fichier("b.json", self.rows[:1])
        (self.essais / "lien.json").symlink_to(p)
        (self.essais / "dossier").symlink_to(self.essais / "U", target_is_directory=True)
        with patch.object(reperer, "lire", wraps=reperer.lire) as lire:
            self.assertEqual(len(reperer.exports([self.essais], self.index)), 1)
            lire.assert_called_once_with(p)
        self.lancer(self.essais / "dossier", code=1)
        self.lancer(self.essais / "PRIVÉ", code=1)
        self.lancer(code=2)

    def test_temporaire_mac(self):
        with patch.object(reperer, "chemin", side_effect=Path):
            for n in ("/private/tmp/essais-B", "/private/var/folders/exemple/essais-B"):
                self.assertEqual(reperer.emplacement(n), Path(n))
            for n in ("/private/tmp/emploi/PRIVE", "/private/tmp/.git", "/private/tmp/benchM01"):
                with self.assertRaises(ValueError):
                    reperer.emplacement(n)

    def test_fichiers_ecartes(self):
        for i, cas in enumerate(({"id": "D06"}, {"id": "B01-01", "question": "Autre"},
                                 {"reponse": {"sources": 0}}, {"source": "live"}, {"confidentielle": True})):
            self.fichier(f"TEXTE_A_MASQUER-{i}.json", [self.rows[0], dict(self.rows[0], **cas)])
        self.fichier("TEXTE_A_MASQUER.json", {"questions": [{"id": "B01-01"}]})
        self.fichier("tronc.jsonl", [{"type": "debut", "format": "glpi-aipilot-journal/1"}, self.rows[0]])
        (self.essais / "illisible.json").write_bytes(b"\xff")
        self.assertEqual(self.lancer(self.essais)["exports_potentiels"], [])

    @unittest.skipUnless(shutil.which("git"), "Git requis")
    def test_local(self):
        repo = self.base / "depot"
        repo.mkdir()

        def git(*args):
            return subprocess.check_output(["git", "-c", "user.name=Essai", "-c", "user.email=b@example.invalid",
                                            "-c", "core.hooksPath=" + os.devnull, *args], cwd=repo,
                                           env=dict(os.environ, GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull),
                                           stderr=subprocess.DEVNULL, text=True).strip()

        git("init", "-q")
        p = repo / "TEXTE_A_MASQUER"
        p.write_text("1", encoding="utf-8")
        git("add", ".")
        git("commit", "-qm", "A")
        a = git("rev-parse", "HEAD")[:7]
        git("commit", "--allow-empty", "-qm", "B")
        b = git("rev-parse", "HEAD")[:7]
        git("branch", "d70cdf0")
        index = repo / ".git/index"
        avant = (index.stat().st_mtime_ns, index.read_bytes())
        with patch.object(reperer, "COMMITS", (a, b, "d70cdf0")):
            info = reperer.depot(repo)
        self.assertIsNone(info["commits"]["d70cdf0"])
        self.assertEqual(info["ancetres"], {a + " -> " + b: True, b + " -> " + a: False})
        self.assertIs(info["modifie"], False)
        p.write_text("modifié", encoding="utf-8")
        self.assertIs(self.lancer("--repo", repo)["git"]["modifie"], True)
        self.assertEqual(avant, (index.stat().st_mtime_ns, index.read_bytes()))
        git("config", "filter.externe.clean", "exemple")
        self.assertIsNone(reperer.depot(repo)["modifie"])
        self.lancer("--repo", self.essais, code=1)


if __name__ == "__main__":
    unittest.main()
