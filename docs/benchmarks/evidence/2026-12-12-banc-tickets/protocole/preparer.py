"""Recherches de tickets connus, construites avant consultation du classement."""
from collections import Counter
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import unicodedata

os.umask(0o077)
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("source", type=Path)
parser.add_argument("banc", type=Path)
parser.add_argument("--depuis-suivis", action="store_true")
args = parser.parse_args()
source, bench = args.source, args.banc
docs = json.loads((source / 'projection.privee.json').read_text())
assert len(docs) == 878

def words(text):
    plain = ''.join(c for c in unicodedata.normalize('NFKD', text.lower()) if not unicodedata.combining(c))
    return re.findall(r'[a-z]+', plain)

vocabulary = set(words("""
    courriel mail mails message messages messagerie boite boites reception envoi destinataire
    invitation calendrier agenda outlook teams office excel word pdf navigateur firefox chrome
    impression imprimer imprimante imprimantes scanner scan numerisation cartouche toner couleur
    papier page pages recto verso copieur file pilote pilotes clavier souris ecran ecrans
    affichage portable ordinateur poste station batterie alimentation cable dock moniteur
    casque micro camera webcam audio son volume reseau connexion deconnexion wifi vpn
    internet ethernet teletravail distant distance telephone telephonie appel appels mobile
    dossier dossiers fichier fichiers partage partagee acces droit droits compte comptes profil
    session mot passe identifiant identifiants authentification reinitialisation verrouille
    Windows application applications logiciel logiciels installation installer mise jour
    miseajour version erreur erreurs probleme incident bloque bloquee blocage lenteur lent
    demarrage redemarrage redemarrer synchronisation transfert serveur stockage disque disque
    sauvegarde suppression supprimer modifier modification ajouter ajout ouverture ouvrir
    fermer document documents signature contacts liste diffusion abonnement adresse lien
    piece jointe piece double doublon recherche agent service utilisateur utilisateurs
    bureau absence notification notifications archive archives formulaire export importer
    image photo video visioconference reunion lecteur lecture ecriture format interface
    licence certificat antivirus securite intranet extranet portail badge intervention
    redirection raccourci incompatibilite indisponible impossible recu recevoir
"""))
aliases = dict(zip(
    'courriel mail mails messagerie calendrier agenda imprimer impression imprimante copieur scan scanner numerisation ordinateur poste moniteur ecran micro casque webcam deconnexion telephone portable repertoire dossier serveur logiciel application compte identifiant erreur incident bloque lenteur demarrage redemarrage redemarrer ouvrir fermer droit droits navigateur synchronisation'.split(),
    'mail courriel courriels courriel agenda calendrier impression imprimer copieur imprimante numerisation numeriser scan poste ordinateur ecran moniteur microphone ecouteurs camera coupure combine laptop dossier repertoire hote application logiciel profil login anomalie panne fige ralentissement lancement relance relancer consulter quitter permission permissions browser synchro'.split(), strict=True))

titles = {tuple(words(d['title'])) for d in docs}
terms = {}
for d in docs:
    if args.depuis_suivis:
        selected = next((r['text'] for r in d['rows'] if r['kind'] == 'Suivi'
                         and len(set(words(r['text'])) & vocabulary) >= 3), '')
    else:
        selected = ' '.join(r['text'] for r in d['rows'] if r['kind'] == 'Description initiale')
    terms[d['id']] = set(words(selected)) & vocabulary
freq = Counter(t for terms_by_doc in terms.values() for t in terms_by_doc)
cases = []
excluded = Counter()
for doc in docs:
    title = set(words(doc['title']))
    usable = sorted(t for t in terms[doc['id']] if freq[t] >= 2)
    if len(usable) < 3 or not (set(usable) - title):
        excluded['moins_de_trois_termes_ou_aucun_indice_hors_titre'] += 1
        continue
    first = min((t for t in usable if t not in title), key=lambda t: (freq[t], t))
    other = sorted((t for t in usable if t != first), key=lambda t: (freq[t], t))
    # Un indice distinctif, un second indice et un terme plus courant.
    tokens = sorted([first, other[0], other[-1]])
    if tuple(tokens) in titles:
        excluded['titre_exact'] += 1
        continue
    plain = ' '.join(tokens)
    substitute = next((t for t in tokens if t in aliases and aliases[t] not in tokens), None)
    variant = ' '.join(aliases[t] if t == substitute else t for t in tokens) if substitute else None
    cases.append(dict(id=doc['id'], status=doc['code'], plain=plain, variant=variant))
raw = json.dumps(cases, sort_keys=True, ensure_ascii=False).encode()
(bench / 'questions.privees.json').write_bytes(raw)
(bench / 'population.json').write_text(json.dumps(dict(tickets=len(docs), eligibility=len(cases), excluded=dict(excluded), querySetSha256=hashlib.sha256(raw).hexdigest(),
    publicInputWords=len(vocabulary), sourceProjectionSha256=hashlib.sha256((source/'projection.privee.json').read_bytes()).hexdigest()),indent=2))
with sqlite3.connect((source/'bibliotheque-privee.sqlite').resolve().as_uri()+'?mode=ro', uri=True) as src, sqlite3.connect(bench/'copie-privee.sqlite') as dst:
    src.backup(dst)
