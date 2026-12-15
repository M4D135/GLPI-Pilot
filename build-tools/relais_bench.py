"""Read and compare the reports of the assistant test bench (rapport-a-transmettre.json).

The report is written by the application on the operator's workstation. It carries verdicts, durations,
engine timings and tool choices, and no text read from GLPI unless the operator asked for it. This script turns one
report into the facts needed to decide what to fix, and two reports into their differences.
"""
import argparse
import collections
import json
import pathlib
import statistics
import sys

FORMAT = 'glpi-aipilot-banc/1'
VERDICTS = ('reussie', 'echouee', 'erreur', 'observee', 'ignoree')


def load(path):
    report = json.loads(pathlib.Path(path).read_text(encoding='utf-8-sig'))
    if not isinstance(report, dict) or report.get('format') != FORMAT or not isinstance(report.get('questions'), list):
        raise ValueError(f'{path}: rapport du banc inattendu (format attendu {FORMAT})')
    if 'complet' in report and not isinstance(report['complet'], bool):
        raise ValueError(f'{path}: complet doit être un booléen JSON (true ou false)')
    ids = [question['id'] for question in report['questions']]
    if len(ids) != len(set(ids)):
        raise ValueError(f'{path}: identifiants de questions en double')
    return report


def seconds(value):
    return f'{value:.1f} s'.replace('.', ',')


def failed(question):
    return [c for c in question.get('criteres', []) if not c['ok']]


def step_time(questions):
    """Total milliseconds per agent step, largest first: where the time goes."""
    totals = collections.Counter()
    for question in questions:
        for step in question.get('etapes', []):
            totals[step['outil']] += step['ms']
    return totals.most_common()


def decimal(value):
    return f'{value:.1f}'.replace('.', ',')


def engine(questions):
    """Sums of the engine measures of every generation: llama.cpp timings, token counts, first output delays, the engines that
    answered, the generations that paid for loading the model and the prompt tokens taken from the cache."""
    runs = [g for question in questions for g in question.get('generations', [])]
    total = dict(generations=len(runs), **{key: sum(g.get(key, 0) for g in runs) for key in
                 ('chargementMs', 'lecturePromptMs', 'generationMs', 'tokensPrompt', 'tokensGeneres', 'tokensRepris')})
    # Reports written before the resident engine carry neither field.
    total['moteurs'] = collections.Counter(g['moteur'] for g in runs if g.get('moteur'))
    total['chargementsPayes'] = sum(1 for g in runs if g.get('chargementPaye'))
    first = sorted(g['premiereSortieMs'] for g in runs if g.get('premiereSortieMs', 0) > 0)
    total['premiereSortieMedianeMs'] = statistics.median(first) if first else 0
    total['lecture'] = total['tokensPrompt'] * 1000 / total['lecturePromptMs'] if total['lecturePromptMs'] else 0
    total['generation'] = total['tokensGeneres'] * 1000 / total['generationMs'] if total['generationMs'] else 0
    return total


def expected_tickets(questions):
    """(found, asked) for the questions that expect a ticket among the sources; None when no question does."""
    flags = [q['ticketAttendu'] for q in questions if q.get('ticketAttendu') is not None]
    return (sum(1 for flag in flags if flag), len(flags)) if flags else None


def journey_lines(questions):
    """How the answers were reached, for the messages the local model read: what they were taken for, what the answers come from,
    how close the closest ticket and the first sheet were, and the time of each step."""
    journeys = [q['parcours'] for q in questions if q.get('parcours')]
    if not journeys:
        return []
    def counts(name, empty):
        return ', '.join(f'{count} {value or empty}' for value, count in collections.Counter(j.get(name, '') for j in journeys).most_common())
    lines = [f"Parcours : {counts('genre', 'sans modèle')} · provenance : {counts('provenance', 'aucune')}"]
    near = [f'{label} {statistics.median(values):.2f}'.replace('.', ',') for label, values in (
        ('meilleur ticket', [j['meilleurTicket'] for j in journeys if j.get('meilleurTicket') is not None]),
        ('première fiche', [j['premiereFiche'] for j in journeys if j.get('premiereFiche') is not None])) if values]
    if near:
        reached = sum(1 for j in journeys if j.get('plancherAtteint'))
        lines.append('Proximité médiane : ' + ', '.join(near) + f' · plancher atteint {reached} fois sur {len(journeys)}')
    times = [f'{label} {seconds(statistics.median(values) / 1000)}' for label, values in (
        (label, [j[key] for j in journeys if j.get(key)]) for label, key in
        (('comprendre', 'comprehensionMs'), ('chercher', 'rechercheMs'), ('lire', 'lectureMs'), ('écrire', 'ecritureMs'))) if values]
    if times:
        lines.append('Durée médiane par étape : ' + ', '.join(times))
    passages = [j['passagesMs'] for j in journeys if j.get('passagesMs') is not None]
    if passages:
        lines.append(f'Passages montrés avant la rédaction : {len(passages)} réponse{"s" if len(passages) > 1 else ""} sur {len(journeys)}, après {seconds(statistics.median(passages) / 1000)} en médiane')
    return lines


def engines(measured):
    return ', '.join(f'{name} {count}' for name, count in sorted(measured['moteurs'].items())) or 'non renseigné'


def engine_lines(questions):
    measured = engine(questions)
    if not measured['generations']:
        return []
    parts = [('chargement', measured['chargementMs']), ('lecture du prompt', measured['lecturePromptMs']), ('génération', measured['generationMs'])]
    spent = sum(ms for _, ms in parts)
    lines = [f"Moteur : {measured['generations']} générations, {measured['tokensPrompt']} tokens lus, {measured['tokensGeneres']} tokens générés"]
    if measured['moteurs']:
        prompt = measured['tokensRepris'] + measured['tokensPrompt']
        lines.append(f"Moteurs : {engines(measured)} · chargements payés {measured['chargementsPayes']} · tokens repris du cache {measured['tokensRepris']}"
                     + (f" ({measured['tokensRepris'] / prompt:.0%} du prompt)" if prompt else ''))
    if spent:
        lines.append('Temps du moteur : ' + ', '.join(f'{name} {ms / spent:.0%} ({seconds(ms / 1000)})' for name, ms in parts))
    if measured['lecture'] or measured['generation']:
        lines.append(f"Débit : lecture du prompt {decimal(measured['lecture'])} tokens/s, génération {decimal(measured['generation'])} tokens/s"
                     + (f" · première sortie médiane {seconds(measured['premiereSortieMedianeMs'] / 1000)}" if measured['premiereSortieMedianeMs'] else ''))
    else:
        lines.append('Débit : aucune ligne de mesure de llama.cpp dans ce rapport.')
    return lines


def summary(report):
    questions = report['questions']
    lines = [f"Banc {report.get('jeu', '')} · application {report.get('application', '?')} {str(report.get('commit', ''))[:7]}".rstrip(),
             f"Modèle {report.get('modele', '?')} · raisonnement {report.get('raisonnement', '?')} · {report.get('poste', '')}".rstrip(' ·')]
    if report.get('source'):
        lines.append(f"Source : {report['source']} · recherche par le sens {report.get('rechercheParLeSens', '?')}"
                     + ('' if report.get('fichesIntegrees', True) else ' · sans les fiches intégrées'))
    if report.get('reglageMoteur'):
        lines.append(f"Réglage du moteur : {report['reglageMoteur']}")
    if report.get('moteurDemande'):
        lines.append(f"Moteur demandé : {report['moteurDemande']}")
    if report.get('reclassement'):
        lines.append(f"Reclassement : {report['reclassement']}")
    # What the reranker did for each question, where it was asked for: a run is compared with another only where it was used.
    ranked = collections.Counter(((question.get('composants') or {}).get('rerank') or {}).get('etat') for question in questions)
    ranked.pop(None, None)
    if ranked:
        lines.append('Reclasseur : ' + ', '.join(f'{ranked[state]} {label}' for state, label in
                                                 (('used', 'utilisé'), ('fallback', 'repli'), ('stopped', 'arrêté'), ('skipped', 'non sollicité')) if ranked[state]))
    if not report.get('complet', True):
        lines.append('Passage interrompu : le rapport ne couvre pas toutes les questions.')
    counts = collections.Counter(question['verdict'] for question in questions)
    lines.append('Verdicts : ' + ', '.join(f'{counts[v]} {v}' for v in VERDICTS if counts[v]))
    timed = [q['dureeS'] for q in questions if q['verdict'] not in ('erreur', 'ignoree')]
    if timed:
        lines.append(f'Durée par question : médiane {seconds(statistics.median(timed))}, maximum {seconds(max(timed))}')
    steps = step_time(questions)
    total = sum(ms for _, ms in steps)
    if total:
        lines.append('Temps par étape : ' + ', '.join(f'{name} {ms / total:.0%}' for name, ms in steps))
    tried = [q for q in questions if q.get('reponse', {}).get('syntheseTentee')]
    if tried:
        verified = sum(1 for q in tried if q['reponse'].get('syntheseVerifiee'))
        lines.append(f'Synthèses du modèle : {verified} vérifiées sur {len(tried)} tentées')
    lines.extend(journey_lines(questions))
    lines.extend(engine_lines(questions))
    if expected := expected_tickets(questions):
        lines.append(f'Ticket attendu parmi les sources : {expected[0]} sur {expected[1]} ({expected[0] / expected[1]:.0%})')
    stops = collections.Counter(q.get('reponse', {}).get('arret') or 'non renseigné' for q in questions if q['verdict'] not in ('erreur', 'ignoree'))
    if any(reason != 'non renseigné' for reason in stops):
        retries = sum(q.get('reponse', {}).get('reprisesPlan', 0) + q.get('reponse', {}).get('reprisesSynthese', 0) for q in questions)
        lines.append('Arrêts de la boucle : ' + ', '.join(f'{count} {reason}' for reason, count in stops.most_common()) + f' · {retries} reprises')
    origins = collections.Counter(d['origine'] for q in questions for d in q.get('decisions', []))
    if origins:
        lines.append('Décisions : ' + ', '.join(f'{count} {origin}' for origin, count in origins.most_common()))
    by_category = collections.defaultdict(collections.Counter)
    for question in questions:
        by_category[question.get('categorie') or 'sans catégorie'][question['verdict']] += 1
    for category, verdicts in sorted(by_category.items()):
        lines.append(f'  {category} : ' + ', '.join(f'{verdicts[v]} {v}' for v in VERDICTS if verdicts[v]))
    for question in questions:
        if question['verdict'] == 'echouee':
            detail = ' ; '.join(f"{c['nom']} attendu {c['attendu']}, obtenu {c['obtenu']}" for c in failed(question))
            lines.append(f"ÉCHEC {question['id']} ({seconds(question['dureeS'])}) : {detail}")
        elif question['verdict'] == 'erreur':
            error = question.get('erreur') or {}
            lines.append(f"ERREUR {question['id']} : {error.get('type', '?')} · {error.get('message', '')}")
    return lines


def definition_change(before, after):
    """Report observable changes without disclosing question text or expected values."""
    confidential = before.get('confidentielle') or after.get('confidentielle')
    if not confidential and before.get('question') is not None and after.get('question') is not None:
        if before['question'] != after['question']:
            return 'texte de la question différent'
    if 'enchaine' in before and 'enchaine' in after and before['enchaine'] != after['enchaine']:
        return 'enchaînement différent'
    # Errors report an execution failure; skipped and unjudged questions do not report the expected criteria.
    if any(row['verdict'] not in ('reussie', 'echouee') or 'criteres' not in row for row in (before, after)):
        return None
    old = {criterion['nom']: criterion.get('attendu') for criterion in before['criteres']}
    new = {criterion['nom']: criterion.get('attendu') for criterion in after['criteres']}
    if old.keys() != new.keys():
        return 'critères vérifiés différents'
    if not confidential and any(old[key] is not None and new[key] is not None and old[key] != new[key] for key in old):
        return 'attentes différentes'
    return None


def compare(before, after, *, strict_tickets=False):
    """Compare equivalent question IDs and return differences that prevent strict acceptance."""
    old = {question['id']: question for question in before['questions']}
    new = {question['id']: question for question in after['questions']}
    lines, differences = [], []
    for name, report in (('Avant', before), ('Après', after)):
        lines.append(f"{name} : application {report.get('application', '?')} {str(report.get('commit', ''))[:7]} · {report.get('modele', '?')} · {report.get('raisonnement', '?')}"
                     + (f" · {report['source']}" if report.get('source') else '')
                     + (f" · réglage {report['reglageMoteur']}" if report.get('reglageMoteur') else '')
                     + (f" · {report['moteurDemande']}" if report.get('moteurDemande') else '')
                     + (f" · reclassement {report['reclassement']}" if report.get('reclassement') else ''))
        if not report.get('complet', True):
            lines.append(f'COMPARAISON PARTIELLE {name} : passage interrompu ; seules les questions présentes sont comparées.')
    shared = []
    for key in old:
        if key not in new:
            continue
        change = definition_change(old[key], new[key])
        if change:
            line = f'NON COMPARABLE {key} : {change}'
            differences.append(line)
            lines.append(line)
            continue
        shared.append(key)
        if strict_tickets:
            previous, current = old[key].get('ticketAttendu'), new[key].get('ticketAttendu')
            if previous is True and current is not True:
                loss = ('TICKET PERDU ' if current is False else 'PREUVE TICKET PERDUE ') + key
                lines.append(loss)
                differences.append(loss)
            elif previous is False and current is True:
                lines.append('TICKET RETROUVÉ ' + key)
        was, now = old[key]['verdict'], new[key]['verdict']
        if was == now:
            continue
        detail = ' ; '.join(f"{c['nom']} attendu {c['attendu']}, obtenu {c['obtenu']}" for c in failed(new[key]))
        if now == 'erreur':
            detail = (new[key].get('erreur') or {}).get('message', '')
        line = f'{key} : {was} → {now}' + (f' ({detail})' if detail else '')
        if was == 'reussie':
            differences.append(line)
            # A skipped or unjudged answer lost its evidence; it does not prove a functional regression.
            lines.append(('RÉGRESSION ' if now in ('echouee', 'erreur') else 'PREUVE PERDUE ') + line)
        elif now == 'reussie':
            lines.append('PROGRÈS ' + line)
        else:
            lines.append('CHANGEMENT ' + line)
    for key in old:
        if strict_tickets and key not in new and old[key].get('ticketAttendu') is True:
            loss = 'PREUVE TICKET PERDUE ' + key
            lines.append(loss)
            differences.append(loss)
        if key not in new and old[key]['verdict'] == 'reussie':
            line = f'{key} : reussie → absente du rapport'
            differences.append(line)
            lines.append('PREUVE PERDUE ' + line)
    for key in shared:
        was, now = old[key]['dureeS'], new[key]['dureeS']
        if 'erreur' in (old[key]['verdict'], new[key]['verdict']) or abs(now - was) < 2 or abs(now - was) < .25 * max(was, .1):
            continue
        lines.append(f"DURÉE {key} : {seconds(was)} → {seconds(now)}")
    timed = [(old[key]['dureeS'], new[key]['dureeS']) for key in shared
             if old[key]['verdict'] not in ('erreur', 'ignoree') and new[key]['verdict'] not in ('erreur', 'ignoree')]
    if timed:
        lines.append(f'Durée médiane sur les {len(timed)} questions communes : '
                     f'{seconds(statistics.median(a for a, _ in timed))} → {seconds(statistics.median(b for _, b in timed))}')
    passed = lambda report: sum(1 for q in report['questions'] if q['verdict'] == 'reussie' and q['id'] in shared)
    lines.append(f'Réussies sur les {len(shared)} questions communes : {passed(before)} → {passed(after)}')
    common = lambda report: [q for q in report['questions'] if q['id'] in shared]
    was, now = expected_tickets(common(before)), expected_tickets(common(after))
    if was and now:
        lines.append(f'Ticket attendu parmi les sources : {was[0]} sur {was[1]} → {now[0]} sur {now[1]}')
    was, now = engine(common(before)), engine(common(after))
    if was['moteurs'] or now['moteurs']:
        lines.append(f"Moteurs : {engines(was)} → {engines(now)} · chargements payés {was['chargementsPayes']} → {now['chargementsPayes']}"
                     f" · tokens repris du cache {was['tokensRepris']} → {now['tokensRepris']}")
    measured = lambda total: total['chargementMs'] + total['lecturePromptMs'] + total['generationMs'] > 0
    if measured(was) and measured(now):
        for label, key in (('lecture du prompt', 'lecture'), ('génération', 'generation')):
            lines.append(f'Débit du moteur, {label} : {decimal(was[key])} → {decimal(now[key])} tokens/s')
        lines.append(f"Temps du moteur : chargement {seconds(was['chargementMs'] / 1000)} → {seconds(now['chargementMs'] / 1000)}, "
                     f"lecture du prompt {seconds(was['lecturePromptMs'] / 1000)} → {seconds(now['lecturePromptMs'] / 1000)}, "
                     f"génération {seconds(was['generationMs'] / 1000)} → {seconds(now['generationMs'] / 1000)}")
    for label, keys in (('Questions retirées', [k for k in old if k not in new]), ('Questions ajoutées', [k for k in new if k not in old])):
        if keys:
            lines.append(f'{label} : ' + ', '.join(keys))
    return lines, differences


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('resume', help='résumer un rapport').add_argument('report')
    both = commands.add_parser('compare', help='comparer deux passages du même fichier de questions')
    both.add_argument('before')
    both.add_argument('after')
    both.add_argument('--strict', action='store_true', help='code 1 si une réussite est perdue ou un identifiant non comparable, code 2 si un passage est interrompu')
    both.add_argument('--strict-tickets', action='store_true', help='inclut --strict et vérifie aussi chaque ticket attendu précédemment trouvé')
    args = parser.parse_args(arguments)
    try:
        if args.command == 'resume':
            print('\n'.join(summary(load(args.report))))
            return 0
        before, after = load(args.before), load(args.after)
    except ValueError as error:
        parser.error(str(error))
    if args.strict_tickets:
        flags = [q.get('ticketAttendu') for report in (before, after) for q in report['questions']]
        if any(flag is not None and type(flag) is not bool for flag in flags):
            parser.error('ticketAttendu doit être un booléen JSON ou null')
        if not expected_tickets(before['questions']):
            parser.error('aucune mesure de ticketAttendu dans le rapport de référence')
    lines, differences = compare(before, after, strict_tickets=args.strict_tickets)
    print('\n'.join(lines))
    if not (args.strict or args.strict_tickets):
        return 0
    # Older reports do not declare completeness. Explicit interruptions cannot pass a strict comparison,
    # even if every question written before the stop still succeeded. Keep the report and its losses visible.
    if any(not report.get('complet', True) for report in (before, after)):
        return 2
    return 1 if differences else 0


if __name__ == '__main__':
    sys.exit(main())
