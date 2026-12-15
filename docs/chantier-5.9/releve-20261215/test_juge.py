"""Contrôles hors ligne. Tous les échanges et avis simulés restent temporaires."""
import hashlib
import argparse
import json
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile
from pathlib import Path
import juge_b


KIT = Path(__file__).resolve().parent


def lire(fichier):
    return json.loads(fichier.read_text(encoding="utf-8"))


def marque(version, ident):
    return hashlib.sha256((version + ident).encode()).hexdigest()[:16]


class Comparaison(unittest.TestCase):
    def setUp(self):
        temporaire = tempfile.TemporaryDirectory()
        self.addCleanup(temporaire.cleanup)
        self.racine = Path(temporaire.name)
        self.essai = self.racine / "essai"
        self.bilan = self.essai / "bilan.json"
        self.questions = lire(KIT / "reference.json")["questions"]
        self.marques = {}
        self.series = {}
        for version in ("avant", "apres"):
            lignes = []
            for ident, q in self.questions.items():
                code = marque(version, ident)
                self.marques[code] = (version, ident)
                lignes.append(dict(id=ident, question=q["texte"], reponse="Essai " + code,
                                   cartes=q["attendus"], modele="MASQUER_" + version, dureeS=978.654))
            self.series[version] = lignes
        self.series["apres"].reverse()

    def lancer(self, *args, succes=True):
        p = subprocess.run([sys.executable, "-B", str(KIT / "juge_b.py"), *args],
                           cwd=self.racine, capture_output=True, text=True, timeout=20)
        self.assertEqual(p.returncode == 0, succes, p.stdout + p.stderr)

    def preparer(self, succes=True):
        for nom, lignes in self.series.items():
            (self.racine / (nom + ".jsonl")).write_text(
                "".join(json.dumps(ligne, ensure_ascii=False) + "\n" for ligne in lignes), encoding="utf-8")
        self.lancer("preparer", "avant.jsonl", "apres.jsonl", "essai", succes=succes)

    def remplir(self, echecs=()):
        self.preparer()
        cles, vus, consignes = set(), set(), set()
        for fichier in (self.essai / "aveugle").glob("*.json"):
            lot = lire(fichier)
            consignes.add(lot["consigne"])
            contenu = json.dumps(lot)
            for trace in ("MASQUER_", "978.654", "avant.jsonl", "apres.jsonl"):
                self.assertNotIn(trace, contenu)
            questions, avis = set(), []
            for cas in lot["cas"]:
                self.assertNotIn(cas["cle"], cles)
                cles.add(cas["cle"])
                texte = json.dumps({k: v for k, v in cas.items() if k != "precedent"})
                origine, = [pair for code, pair in self.marques.items() if code in texte]
                ident = origine[1]
                self.assertNotIn(ident, questions)
                questions.add(ident)
                vus.add(origine)
                q = self.questions[ident]
                self.assertEqual(cas["question"], q["texte"])
                if q["apres"]:
                    precedent = json.dumps(cas["precedent"], ensure_ascii=False)
                    self.assertIn(self.questions[q["apres"]]["texte"], precedent)
                    self.assertIn(marque(origine[0], q["apres"]), precedent)
                avis.append(dict(cle=cas["cle"], fidele=origine not in echecs, pertinent=True,
                                 complet=True, incertain=False, motif="Avis simulé."))
            sortie = self.essai / "avis" / fichier.name
            sortie.write_text(json.dumps({"avis": avis[::-1]}), encoding="utf-8")
        self.assertEqual(len(consignes), 1)
        self.assertEqual(len(cles), 288)
        self.assertEqual(vus, set(self.marques.values()))

    def test_double_lecture(self):
        self.remplir({("avant", "B02-06"), ("apres", "B09-02")})
        self.lancer("bilan", "essai")
        bilan = lire(self.bilan)
        for version in self.series:
            stats = bilan[version]
            self.assertEqual((stats["attendus"], stats["abstentions"], stats["bonnes"]), (120, 24, 142))
            self.assertEqual(stats["incertaines"],["B08-05"])
        self.assertEqual(bilan["gains"], ["B02-06"])
        self.assertEqual(bilan["pertes"], ["B09-02"])

    def test_entrees_refusees(self):
        lignes = self.series["apres"]
        original = lignes[0]
        for raison, remplace in [
            ("doublon", lignes[1]),
            ("texte", dict(original, question="Autre question")),
            ("cartes absentes", {k: v for k, v in original.items() if k != "cartes"}),
            ("autre série", dict(original, id="N01", question="Question hors du jeu B")),
        ]:
            with self.subTest(raison=raison):
                lignes[0] = remplace
                self.racine = self.essai.parent / raison
                self.racine.mkdir()
                self.preparer(succes=False)
                self.assertFalse((self.racine / "essai" / "bilan.json").exists())

    def test_avis_refuses(self):
        self.remplir()
        fichier = next((self.essai / "avis").glob("*.json"))
        avis = lire(fichier)["avis"]
        fichier.unlink()
        self.lancer("bilan", "essai", succes=False)
        self.assertFalse(self.bilan.exists())
        for raison, modifie in [
            ("absent", avis[1:]),
            ("doublon", avis + [avis[0]]),
            ("chaîne", [dict(avis[0], fidele="false")] + avis[1:]),
        ]:
            with self.subTest(raison=raison):
                fichier.write_text(json.dumps({"avis": modifie}), encoding="utf-8")
                self.lancer("bilan", "essai", succes=False)
                self.assertFalse(self.bilan.exists())

    def test_chiffres_et_interdits(self):
        apres = {r["id"]:r for r in self.series["apres"]}
        for k in ("B02-06","B08-05","B09-02"):
            apres[k]["cartes"] = []
        self.remplir()
        self.lancer("bilan","essai")
        r = lire(self.bilan)
        self.assertEqual(r["apres"]["attendus"],117)
        self.assertEqual(r["apres"]["respect_attendu"],141)
        self.assertEqual(r["apres"]["abstentions"],24)
        self.assertEqual(r["pertes_attendus"],["B02-06","B08-05","B09-02"])
        self.assertIn("B08-05",r["a_revoir"])

    def test_interdit_et_abstention(self):
        apres = {r["id"]:r for r in self.series["apres"]}
        apres["B01-09"]["cartes"] = ["101","102"]
        apres["B01-10"]["cartes"] = ["101"]
        self.remplir()
        self.lancer("bilan","essai")
        r = lire(self.bilan)
        self.assertEqual(r["apres"]["cartes_interdites"],1)
        self.assertEqual(r["apres"]["abstentions"],23)
        self.assertEqual(r["pertes"],["B01-09","B01-10"])

    def test_extrait_du_journal(self):
        lines = [{"type":"debut","format":"glpi-aipilot-journal/1"}]
        for n,r in enumerate(self.series["avant"],1):
            card = [{"ticket":{"id":tid},"key":"INTERNE:ticket:"+tid,"excerpt":"Extrait fictif"}
                    for tid in r["cartes"]]
            lines.append({"type":"question","question":r["question"],"n":n,
                          "conversation":self.questions[r["id"]]["apres"] or r["id"],
                          "reponse":{"sources":card,"message":r["reponse"],"similar":[]},
                          "etapes":[{"etape":"recherche","mots":"MOT_INTERNE","parSens":[{"cle":x["key"]} for x in card]}]})
        lines.append({"type":"fin"})
        self.series["avant"] = lines
        self.preparer()
        traces = lire(self.essai/"parcours-locaux.json")
        self.assertEqual(traces["avant"]["B02-06"][0]["position"],1)
        with ZipFile(self.essai/"lots-B-aveugles.zip") as z:
            self.assertEqual(len(z.namelist()),48)
            content = b"".join(z.read(n) for n in z.namelist())
            self.assertNotIn(b"INTERNE",content)
            self.assertNotIn(b"cle-privee",content)
            self.assertIn(b"Extrait fictif",content)

    def test_citation_seule_ne_cree_pas_de_carte(self):
        row = next(r for r in self.series["apres"] if r["id"]=="B02-06")
        row.update(cartes=[],citations=[{"ticket":"218","texte":"Même constat sur les deux clés."}])
        self.remplir()
        self.lancer("bilan","essai")
        r = lire(self.bilan)
        self.assertEqual(r["apres"]["attendus"],119)
        self.assertEqual(r["pertes_attendus"],["B02-06"])
        self.assertEqual(r["jugements"]["apres"]["B02-06"]["cartes"],[])

    def test_deux_relances_identiques_ne_sont_pas_interchangeables(self):
        lines = self.series["avant"]
        for n,r in enumerate(lines,1):
            k = r.pop("id")
            r.update(n=n,conversation=self.questions[k]["apres"] or k)
        self.assertEqual(lines[80]["question"],lines[104]["question"])
        lines[80],lines[104]=lines[104],lines[80]
        self.preparer(succes=False)
        lines[80]["n"],lines[104]["n"]=81,105
        self.preparer(succes=False)

    def test_fichier_natif_et_import_des_incidents(self):
        self.lancer("rejeu","questions.json")
        data = lire(self.racine/"questions.json")
        self.assertEqual(data["format"],"glpi-aipilot-banc-questions/1")
        qs = data["questions"]
        self.assertEqual(sum(r["enchaine"] for r in qs),12)
        self.assertEqual(sum("attendu" in r for r in qs),120)
        self.assertEqual(len({r["id"] for r in qs}),144)
        for i,r in enumerate(qs):
            self.assertRegex(r["id"],r"^[a-z0-9][a-z0-9_-]{0,63}$")
            q = self.questions[r["id"].upper()]
            self.assertEqual(q["texte"],r["question"])
            self.assertEqual(q["attendus"],r.get("attendu",{}).get("ticketsCites",[]))
            if r["enchaine"]:
                self.assertEqual(q["apres"],qs[i-1]["id"].upper())
        self.series["avant"] = [{"id":r["id"],"question":r["question"],"enchaine":r["enchaine"],
                "reponseComplete":"Essai "+marque("avant",r["id"].upper()),
                "sourcesCompletes":[],"listed":r.get("attendu",{}).get("ticketsCites",[])} for r in qs]
        self.remplir()
        self.lancer("bilan","essai")
        self.assertEqual(lire(self.bilan)["avant"]["attendus"],120)

    def test_liste_incidents_absente_refusee(self):
        row = self.series["avant"][0]
        row.pop("cartes")
        row.update(reponseComplete="Réponse fictive",sourcesCompletes=[])
        self.preparer(succes=False)

    def test_carte_proche_sur_reponse_redigee(self):
        row = next(r for r in self.series["apres"] if r["id"]=="B01-09")
        row.pop("cartes")
        row.update(reponseComplete=row["reponse"],sourcesCompletes=[{"ticket":"101","texte":"Solution fictive"}],
                   listed=[],cartesProches=[{"ticket":"102","titre":"Carte voisine",
                        "passages":[{"section":"Description","texte":"Extrait de contrôle"}]}])
        self.remplir()
        self.lancer("bilan","essai")
        r = lire(self.bilan)
        self.assertEqual(r["apres"]["cartes_interdites"],1)
        self.assertEqual(r["pertes"],["B01-09"])
        cas = [c for p in (self.essai/"aveugle").glob("*.json") for c in lire(p)["cas"]
               if c["reponse"]==row["reponse"]]
        self.assertEqual(cas[0]["citations"][1]["passages"][0]["texte"],"Extrait de contrôle")

    def test_incident_present_dans_les_deux_listes(self):
        _,tickets = juge_b.reference()
        row = dict(reponseComplete="Un incident",sourcesCompletes=[],listed=["218"],
                   cartesProches=[dict(ticket="218",titre="Carte",passages=[dict(texte="Suivi")])])
        shown = juge_b.visible(row,"B02-06",tickets)
        self.assertEqual(shown["cartes"],["218"])
        self.assertEqual(shown["citations"][0]["passages"],[{"texte":"Suivi"}])

    def test_mode_automatique_refuse_les_avis_importes(self):
        self.remplir()
        juge_b.ecrire(self.essai/"juge.json",{"modele_demande":"simulation"})
        self.lancer("bilan","essai",succes=False)
        self.assertFalse(self.bilan.exists())

    def test_lot_altere(self):
        self.remplir()
        path = next((self.essai/"aveugle").glob("*.json"))
        path.write_bytes(path.read_bytes()+b" ")
        self.lancer("bilan","essai",succes=False)
        self.assertFalse(self.bilan.exists())

    def test_modele_refuse_puis_reprise(self):
        self.preparer()
        opts = argparse.Namespace(dossier=self.essai,modele="modele-test",un_lot=True)
        def juge_simule(cmd,**args):
            self.assertIn("modele-test",cmd)
            self.assertIn("read-only",cmd)
            self.assertNotIn("avant.jsonl",str(cmd))
            doc = json.loads(args["input"])
            avis = [dict(cle=c["cle"],fidele=True,pertinent=True,complet=True,
                         incertain=False,motif="Simulation.") for c in doc["cas"]]
            (Path(args["cwd"])/"avis.json").write_text(json.dumps({"avis":avis}),encoding="utf-8")
            return subprocess.CompletedProcess(cmd,0,b"",b"")
        denied = subprocess.CompletedProcess([],1,b"",b"model_not_found")
        with patch("juge_b.subprocess.run",return_value=denied), self.assertRaisesRegex(ValueError,"refusé"):
            juge_b.codex(opts)
        self.assertFalse(self.bilan.exists())
        self.assertEqual(len(list((self.essai/"avis").glob("*.json"))),0)
        self.assertFalse((self.essai/"juge.json").exists())
        with patch("juge_b.subprocess.run",side_effect=juge_simule) as client,patch("builtins.print"):
            juge_b.codex(opts)
            self.assertEqual(client.call_count,1)
            opts.un_lot=False
            opts.modele="autre-modele"
            with self.assertRaisesRegex(ValueError,"différent"):
                juge_b.codex(opts)
            opts.modele="modele-test"
            juge_b.codex(opts)
            self.assertEqual(client.call_count,48)
        rapport = lire(self.bilan)
        self.assertEqual(rapport["avant"]["bonnes"],143)
        self.assertEqual(rapport["avant"]["respect_attendu"],144)
        self.assertEqual(rapport["avant"]["incertaines"],["B08-05"])
        self.assertFalse(rapport["jugements"]["avant"]["B08-05"]["incertain"])
        avis = next((self.essai/"avis").glob("*.json"))
        avis.write_bytes(avis.read_bytes()+b" ")
        with self.assertRaisesRegex(ValueError,"modifié"):
            juge_b.bilan(opts)


if __name__ == "__main__":
    unittest.main()
