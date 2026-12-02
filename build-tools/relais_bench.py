"""Read and compare the reports of the GLPI agent test bench (rapport-a-transmettre.json).

The report is written by the application on the operator's workstation. It carries verdicts, durations
and tool choices, and no text read from GLPI unless the operator asked for it. This script turns one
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


def summary(report):
    questions = report['questions']
    lines = [f"Banc {report.get('jeu', '')} · application {report.get('application', '?')} {str(report.get('commit', ''))[:7]}".rstrip(),
             f"Modèle {report.get('modele', '?')} · raisonnement {report.get('raisonnement', '?')} · {report.get('poste', '')}".rstrip(' ·')]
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


def compare(before, after):
    """Lines describing what changed between two runs of the same questions, and the regressions."""
    old = {question['id']: question for question in before['questions']}
    new = {question['id']: question for question in after['questions']}
    lines, regressions = [], []
    for name, report in (('Avant', before), ('Après', after)):
        lines.append(f"{name} : application {report.get('application', '?')} {str(report.get('commit', ''))[:7]} · {report.get('modele', '?')} · {report.get('raisonnement', '?')}")
    shared = [key for key in old if key in new]
    for key in shared:
        was, now = old[key]['verdict'], new[key]['verdict']
        if was == now:
            continue
        detail = ' ; '.join(f"{c['nom']} attendu {c['attendu']}, obtenu {c['obtenu']}" for c in failed(new[key]))
        if now == 'erreur':
            detail = (new[key].get('erreur') or {}).get('message', '')
        line = f'{key} : {was} → {now}' + (f' ({detail})' if detail else '')
        if was == 'reussie' and now in ('echouee', 'erreur'):
            regressions.append(line)
            lines.append('RÉGRESSION ' + line)
        elif now == 'reussie':
            lines.append('PROGRÈS ' + line)
        else:
            lines.append('CHANGEMENT ' + line)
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
    for label, keys in (('Questions retirées', [k for k in old if k not in new]), ('Questions ajoutées', [k for k in new if k not in old])):
        if keys:
            lines.append(f'{label} : ' + ', '.join(keys))
    return lines, regressions


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('resume', help='résumer un rapport').add_argument('report')
    both = commands.add_parser('compare', help='comparer deux passages du même fichier de questions')
    both.add_argument('before')
    both.add_argument('after')
    both.add_argument('--strict', action='store_true', help='code de sortie 1 si une question réussie ne réussit plus')
    args = parser.parse_args(arguments)
    if args.command == 'resume':
        print('\n'.join(summary(load(args.report))))
        return 0
    lines, regressions = compare(load(args.before), load(args.after))
    print('\n'.join(lines))
    return 1 if args.strict and regressions else 0


if __name__ == '__main__':
    sys.exit(main())
