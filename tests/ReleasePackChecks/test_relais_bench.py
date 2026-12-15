import contextlib
import importlib.util
import io
import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

path = pathlib.Path(__file__).resolve().parents[2] / 'build-tools/relais_bench.py'
spec = importlib.util.spec_from_file_location('relais_bench', path)
bench = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bench)


def question(name, verdict, duration, criteria=(), steps=(('plan', 4000), ('search', 1000), ('answer', 5000)), **extra):
    return dict(id=name, categorie=extra.pop('categorie', 'recherche'), verdict=verdict, dureeS=duration,
                criteres=[dict(nom=n, attendu=a, obtenu=o, ok=ok) for n, a, o, ok in criteria],
                etapes=[dict(outil=tool, ms=ms) for tool, ms in steps], decisions=[dict(origine='modele', coup=dict(tool='search'))],
                reponse=dict(nature='modele', sources=3, syntheseTentee=True, syntheseVerifiee=verdict == 'reussie'), **extra)


def report(questions, **header):
    return dict(format=bench.FORMAT, application='5.1.0', commit='a' * 40, jeu='essai', modele='Modèle fictif', raisonnement='fast',
                poste='15,6 Gio de RAM', complet=True, questions=questions) | header


class RelaisBenchReportChecks(unittest.TestCase):
    def run_comparison(self, before, after, *, strict=True, tickets=False, expected_error=None):
        with tempfile.TemporaryDirectory() as folder:
            first, second = (pathlib.Path(folder) / name for name in ('avant.json', 'apres.json'))
            first.write_text(json.dumps(before), encoding='utf-8')
            second.write_text(json.dumps(after), encoding='utf-8')
            command = [sys.executable, '-X', 'utf8', str(path), 'compare', str(first), str(second)]
            if strict:
                command.append('--strict')
            if tickets:
                command.append('--strict-tickets')
            result = subprocess.run(command, capture_output=True, text=True, encoding='utf-8', check=False)
        if expected_error is None:
            self.assertEqual(result.stderr, '')
        else:
            self.assertIn(expected_error, result.stderr)
        return result

    def setUp(self):
        self.before = report([
            question('actifs', 'reussie', 2.0, steps=(('search', 1500), ('answer', 500))),
            question('titre', 'reussie', 12.0, [('outil', 'search', 'search', True)]),
            question('lente', 'echouee', 30.0, [('filtre statusCode', '6', 'absent', False)]),
            question('retiree', 'observee', 5.0)])
        self.after = report([
            question('actifs', 'reussie', 2.1, steps=(('search', 1600), ('answer', 500))),
            question('titre', 'echouee', 20.0, [('outil', 'search', 'modules', False)]),
            question('lente', 'reussie', 9.0, [('filtre statusCode', '6', '6', True)]),
            question('nouvelle', 'erreur', 0.4, erreur=dict(type='TimeoutException', message='Le temps de réponse du moteur a été dépassé.'))],
            modele='Autre modèle')

    def test_summary_tells_where_time_goes_and_what_failed(self):
        text = '\n'.join(bench.summary(self.before))
        self.assertIn('Verdicts : 2 reussie, 1 echouee, 1 observee', text)
        self.assertIn('Durée par question : médiane 8,5 s, maximum 30,0 s', text)
        self.assertIn('Temps par étape : answer 48%, plan 38%, search 14%', text)
        self.assertIn('Synthèses du modèle : 2 vérifiées sur 4 tentées', text)
        self.assertIn('ÉCHEC lente (30,0 s) : filtre statusCode attendu 6, obtenu absent', text)
        self.assertIn('ERREUR nouvelle : TimeoutException · Le temps de réponse du moteur a été dépassé.', '\n'.join(bench.summary(self.after)))

    def test_compare_separates_regressions_progress_and_durations(self):
        lines, regressions = bench.compare(self.before, self.after)
        text = '\n'.join(lines)
        self.assertEqual(regressions, ['titre : reussie → echouee (outil attendu search, obtenu modules)'])
        self.assertIn('PROGRÈS lente : echouee → reussie', text)
        self.assertIn('DURÉE titre : 12,0 s → 20,0 s', text)
        self.assertIn('DURÉE lente : 30,0 s → 9,0 s', text)
        self.assertNotIn('DURÉE actifs', text)
        self.assertIn('Réussies sur les 3 questions communes : 2 → 2', text)
        self.assertIn('Questions retirées : retiree', text)
        self.assertIn('Questions ajoutées : nouvelle', text)
        self.assertIn('Après : application 5.1.0 aaaaaaa · Autre modèle · fast', text)

    def test_summary_tells_how_the_answers_were_reached(self):
        def journey(kind, drawn, ticket, sheet, reached, *ms, passages=None):
            return dict(mode='written', genre=kind, provenance=drawn, meilleurTicket=ticket, premiereFiche=sheet, plancherAtteint=reached,
                        comprehensionMs=ms[0], rechercheMs=ms[1], lectureMs=ms[2], ecritureMs=ms[3], passagesMs=passages)
        local = report([
            question('proche', 'reussie', 9.0, parcours=journey('recherche', 'tickets', .72, .41, True, 1500, 60, 20, 6000, passages=900)),
            question('suite', 'reussie', 11.0, parcours=journey('suite', 'fiche', .48, .65, False, 1700, 80, 0, 8000)),
            question('salut', 'reussie', .1, parcours=journey('', '', None, None, False, 0, 0, 0, 0)),
            question('liste', 'ignoree', 0, parcours=None)],
            source='Bibliothèque locale', rechercheParLeSens='bge-m3, 288 tickets prêts sur 288', fichesIntegrees=False)
        text = '\n'.join(bench.summary(local))
        self.assertIn('Source : Bibliothèque locale · recherche par le sens bge-m3, 288 tickets prêts sur 288 · sans les fiches intégrées', text)
        self.assertIn('Parcours : 1 recherche, 1 suite, 1 sans modèle · provenance : 1 tickets, 1 fiche, 1 aucune', text)
        self.assertIn('Proximité médiane : meilleur ticket 0,60, première fiche 0,53 · plancher atteint 1 fois sur 3', text)
        self.assertIn('Durée médiane par étape : comprendre 1,6 s, chercher 0,1 s, lire 0,0 s, écrire 7,0 s', text)
        self.assertIn('Passages montrés avant la rédaction : 1 réponse sur 3, après 0,9 s en médiane', text)
        self.assertIn('Après : application 5.1.0 aaaaaaa · Modèle fictif · fast · Bibliothèque locale', '\n'.join(bench.compare(self.before, local)[0]))
        self.assertNotIn('Parcours', '\n'.join(bench.summary(self.before)))
        plain = report([question('proche', 'reussie', 9.0, parcours=journey('recherche', 'tickets', .72, .41, True, 1500, 60, 20, 6000))],
                       source='Bibliothèque locale')
        self.assertIn('Durée médiane par étape : comprendre 1,5 s, chercher 0,1 s, lire 0,0 s, écrire 6,0 s', '\n'.join(bench.summary(plain)))
        self.assertNotIn('Passages montrés', '\n'.join(bench.summary(plain)))

    def test_rerank_setting_and_use_are_told(self):
        def rerank(state):
            return dict(composants=dict(rerank=dict(etat=state, appels=1, textes=10)))
        ranked = report([question('actifs', 'reussie', 2.0, **rerank('used')), question('titre', 'reussie', 12.0, **rerank('fallback')),
                         question('lente', 'reussie', 9.0)], reclassement='demandé')
        text = '\n'.join(bench.summary(ranked))
        self.assertIn('Reclassement : demandé', text)
        self.assertIn('Reclasseur : 1 utilisé, 1 repli', text)
        self.assertIn('Après : application 5.1.0 aaaaaaa · Modèle fictif · fast · reclassement demandé', '\n'.join(bench.compare(self.before, ranked)[0]))
        self.assertNotIn('Reclass', '\n'.join(bench.summary(self.before)))

    def test_engine_measures_setting_and_expected_tickets(self):
        def run(load, prompt, generation, tokens=(300, 40), first=1200.0):
            return dict(chargementMs=load, tokensPrompt=tokens[0], lecturePromptMs=prompt, tokensGeneres=tokens[1], generationMs=generation,
                        premiereSortieMs=first, totalMs=load + prompt + generation)
        before = report([
            question('hist-0001', 'reussie', 6.0, categorie='historique', ticketAttendu=True, generations=[run(1000, 1500, 2000), run(500, 1500, 2000)]),
            question('hist-0002', 'echouee', 4.0, categorie='historique', ticketAttendu=False, generations=[run(1000, 1000, 1000, first=0)]),
            question('ignoree', 'ignoree', 0, ticketAttendu=None, generations=[])],
            reglageMoteur='actuel : -t 4 -tb 4 -b 256 -ub 128')
        text = '\n'.join(bench.summary(before))
        self.assertIn('Réglage du moteur : actuel : -t 4 -tb 4 -b 256 -ub 128', text)
        self.assertIn('Moteur : 3 générations, 900 tokens lus, 120 tokens générés', text)
        self.assertIn('Temps du moteur : chargement 22% (2,5 s), lecture du prompt 35% (4,0 s), génération 43% (5,0 s)', text)
        self.assertIn('Débit : lecture du prompt 225,0 tokens/s, génération 24,0 tokens/s · première sortie médiane 1,2 s', text)
        self.assertIn('Ticket attendu parmi les sources : 1 sur 2 (50%)', text)
        after = report([
            question('hist-0001', 'reussie', 5.0, categorie='historique', ticketAttendu=True, generations=[run(400, 1000, 1000), run(100, 1000, 1000)]),
            question('hist-0002', 'reussie', 3.0, categorie='historique', ticketAttendu=True, generations=[run(100, 500, 1000)])],
            reglageMoteur='essai : -t 8 -tb 8 -b 512 -ub 256')
        lines, regressions = bench.compare(before, after)
        text = '\n'.join(lines)
        self.assertEqual(regressions, [])
        self.assertIn('Après : application 5.1.0 aaaaaaa · Modèle fictif · fast · réglage essai : -t 8 -tb 8 -b 512 -ub 256', text)
        self.assertIn('Ticket attendu parmi les sources : 1 sur 2 → 2 sur 2', text)
        self.assertIn('Débit du moteur, lecture du prompt : 225,0 → 360,0 tokens/s', text)
        self.assertIn('Débit du moteur, génération : 24,0 → 40,0 tokens/s', text)
        self.assertIn('Temps du moteur : chargement 2,5 s → 0,6 s, lecture du prompt 4,0 s → 2,5 s, génération 5,0 s → 3,0 s', text)

    def test_both_engines_compared_on_the_same_questions(self):
        def run(engine, loaded, reused, read, load, prompt, generation=3000):
            return dict(moteur=engine, chargementPaye=loaded, chargementMs=load, tokensRepris=reused, tokensPrompt=read, lecturePromptMs=prompt,
                        tokensGeneres=40, generationMs=generation, premiereSortieMs=900, totalMs=load + prompt + generation)
        short = report([
            question('plan', 'reussie', 17.0, generations=[run('processus court', True, 0, 788, 1800, 12000)]),
            question('suite', 'reussie', 16.5, generations=[run('processus court', True, 0, 790, 1700, 11800)])],
            moteurDemande='processus court (réglage d’essai)')
        resident = report([
            question('plan', 'reussie', 16.1, generations=[run('résident', True, 0, 788, 1100, 12000)]),
            question('suite', 'reussie', 5.3, generations=[run('résident', False, 640, 150, 0, 2300)])],
            moteurDemande='résident, processus court en repli')
        text = '\n'.join(bench.summary(resident))
        self.assertIn('Moteur demandé : résident, processus court en repli', text)
        self.assertIn('Moteurs : résident 2 · chargements payés 1 · tokens repris du cache 640 (41% du prompt)', text)
        self.assertIn('Moteurs : processus court 2 · chargements payés 2 · tokens repris du cache 0 (0% du prompt)', '\n'.join(bench.summary(short)))
        lines, regressions = bench.compare(short, resident)
        text = '\n'.join(lines)
        self.assertEqual(regressions, [])
        self.assertIn('Avant : application 5.1.0 aaaaaaa · Modèle fictif · fast · processus court (réglage d’essai)', text)
        self.assertIn('Moteurs : processus court 2 → résident 2 · chargements payés 2 → 1 · tokens repris du cache 0 → 640', text)
        self.assertIn('Temps du moteur : chargement 3,5 s → 1,1 s, lecture du prompt 23,8 s → 14,3 s, génération 6,0 s → 6,0 s', text)
        self.assertIn('DURÉE suite : 16,5 s → 5,3 s', text)

    def test_reports_without_measure_lines_still_read(self):
        silent = report([question('a', 'reussie', 1.0, generations=[dict(chargementMs=0, tokensPrompt=0, lecturePromptMs=0, tokensGeneres=0, generationMs=0,
                                                                         premiereSortieMs=900, totalMs=1000)])])
        text = '\n'.join(bench.summary(silent))
        self.assertIn('Débit : aucune ligne de mesure de llama.cpp dans ce rapport.', text)
        self.assertNotIn('Temps du moteur', text)
        # Written before the resident engine: no engine per generation, nothing invented.
        self.assertNotIn('Moteurs :', text)
        self.assertNotIn('Moteurs :', '\n'.join(bench.compare(silent, silent)[0]))
        self.assertNotIn('Débit du moteur', '\n'.join(bench.compare(silent, silent)[0]))
        self.assertNotIn('Moteur', '\n'.join(bench.summary(self.before)))

    def test_command_line_and_refusals(self):
        with tempfile.TemporaryDirectory() as folder:
            first, second, wrong = (pathlib.Path(folder) / name for name in ('avant.json', 'apres.json', 'autre.json'))
            first.write_text(json.dumps(self.before), encoding='utf-8')
            second.write_text('﻿' + json.dumps(self.after), encoding='utf-8')
            wrong.write_text(json.dumps(dict(format='autre', questions=[])), encoding='utf-8')
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(bench.main(['resume', str(first)]), 0)
                self.assertEqual(bench.main(['compare', str(first), str(second)]), 0)
                self.assertEqual(bench.main(['compare', '--strict', str(first), str(second)]), 1)
                self.assertEqual(bench.main(['compare', '--strict', str(second), str(second)]), 0)
            self.assertIn('RÉGRESSION titre', output.getvalue())
            with self.assertRaises(ValueError):
                bench.load(wrong)
            duplicated = report([question('a', 'reussie', 1), question('a', 'reussie', 1)])
            wrong.write_text(json.dumps(duplicated), encoding='utf-8')
            with self.assertRaises(ValueError):
                bench.load(wrong)

    def test_strict_cli_rejects_every_lost_success(self):
        before = report([question('preuve', 'reussie', 1.0)])
        for verdict in ('echouee', 'erreur', 'ignoree', 'observee'):
            with self.subTest(verdict=verdict):
                after = report([question('preuve', verdict, 1.0)])
                result = self.run_comparison(before, after)
                self.assertEqual(result.returncode, 1)
                self.assertIn(f'preuve : reussie → {verdict}', result.stdout)
                self.assertIn('PREUVE PERDUE' if verdict in ('ignoree', 'observee') else 'RÉGRESSION', result.stdout)

    def test_strict_cli_rejects_a_missing_success_but_keeps_the_descriptive_report(self):
        before = report([question('conservee', 'reussie', 1.0), question('retiree', 'reussie', 2.0)])
        after = report([question('conservee', 'reussie', 1.0)])
        for strict, code in ((True, 1), (False, 0)):
            with self.subTest(strict=strict):
                result = self.run_comparison(before, after, strict=strict)
                self.assertEqual(result.returncode, code)
                self.assertIn('PREUVE PERDUE retiree : reussie → absente du rapport', result.stdout)
                self.assertIn('Questions retirées : retiree', result.stdout)
                self.assertIn('Réussies sur les 1 questions communes : 1 → 1', result.stdout)

    def test_strict_cli_does_not_turn_other_catalogue_changes_into_lost_proofs(self):
        before = report([question('conservee', 'reussie', 1.0), *[
            question(verdict, verdict, 1.0) for verdict in ('echouee', 'erreur', 'ignoree', 'observee')]])
        after = report([question('conservee', 'reussie', 1.0), question('nouvelle', 'echouee', 1.0)],
                       jeu='Autre nom', modele='Autre modèle', source='Bibliothèque locale')
        result = self.run_comparison(before, after)
        self.assertEqual(result.returncode, 0)
        self.assertNotIn('PREUVE PERDUE', result.stdout)
        self.assertNotIn('RÉGRESSION', result.stdout)
        self.assertIn('Questions retirées : echouee, erreur, ignoree, observee', result.stdout)
        self.assertIn('Questions ajoutées : nouvelle', result.stdout)

    def test_reused_id_with_a_different_definition_is_excluded_from_comparison(self):
        prior = question('preuve', 'reussie', 10, [('sourcesMin', '2', '3', True)],
                         question='Question initiale', enchaine=False)
        stable = question('stable', 'reussie', 3)
        before = report([prior, stable])
        for change in (
                dict(question='Nouvelle question'),
                dict(enchaine=True),
                dict(criteres=[dict(nom='sourcesMin', attendu='1', obtenu='3', ok=True)]),
                dict(criteres=[dict(nom='abstention', attendu='oui', obtenu='oui', ok=True)]),
                dict(criteres=[])):
            with self.subTest(change=change):
                after = report([prior | change | dict(dureeS=60), stable])
                result = self.run_comparison(before, after)
                self.assertEqual(result.returncode, 1)
                self.assertIn('NON COMPARABLE preuve', result.stdout)
                self.assertIn('Réussies sur les 1 questions communes : 1 → 1', result.stdout)
                self.assertNotIn('DURÉE preuve', result.stdout)
                self.assertNotIn('Nouvelle question', result.stdout)
                self.assertEqual(self.run_comparison(before, after, strict=False).returncode, 0)
        after = report([prior | dict(question='Nouvelle question'), stable], complet=False)
        self.assertEqual(self.run_comparison(before, after).returncode, 2)

    def test_criteria_order_outcomes_and_unavailable_text_are_not_definition_changes(self):
        a = dict(nom='sourcesMin', attendu='2', obtenu='2', ok=True)
        b = dict(nom='solutionVerifiee', attendu='oui', obtenu='oui', ok=True)
        row = question('preuve', 'reussie', 1, question='Question initiale', enchaine=False)
        before = report([row | dict(criteres=[a, b])])
        after = report([row | dict(criteres=[b, a | dict(obtenu='3')])])
        self.assertEqual(self.run_comparison(before, after).returncode, 0)
        hidden = row | dict(question=None, confidentielle=True,
                            criteres=[a | dict(attendu='masqué'), b | dict(attendu='masqué')])
        self.assertEqual(self.run_comparison(before, report([hidden])).returncode, 0)
        old = row.copy()
        del old['question'], old['enchaine'], old['criteres']
        self.assertEqual(self.run_comparison(report([old]), after).returncode, 0)
        for verdict in ('ignoree', 'observee', 'erreur'):
            with self.subTest(verdict=verdict):
                result = self.run_comparison(before, report([row | dict(verdict=verdict, criteres=[])]))
                self.assertEqual(result.returncode, 1)
                self.assertNotIn('NON COMPARABLE', result.stdout)

    def test_strict_cli_distinguishes_interrupted_reports_from_regressions(self):
        for side in ('Avant', 'Après'):
            with self.subTest(side=side):
                before = report([question('preuve', 'reussie', 1.0)], complet=side != 'Avant')
                after = report([question('preuve', 'reussie', 1.0)], complet=side != 'Après')
                result = self.run_comparison(before, after)
                self.assertEqual(result.returncode, 2)
                self.assertIn(f'COMPARAISON PARTIELLE {side} : passage interrompu', result.stdout)
                self.assertIn('Réussies sur les 1 questions communes : 1 → 1', result.stdout)
                self.assertEqual(self.run_comparison(before, after, strict=False).returncode, 0)
        after = report([question('preuve', 'echouee', 1.0)], complet=False)
        result = self.run_comparison(report([question('preuve', 'reussie', 1.0)]), after)
        self.assertEqual(result.returncode, 2)
        self.assertIn('RÉGRESSION preuve : reussie → echouee', result.stdout)

    def test_cli_rejects_non_boolean_completion_on_either_report(self):
        valid = report([question('preuve', 'reussie', 1.0)])
        for value in ('false', 0, 1, None):
            for before, after in ((valid | dict(complet=value), valid), (valid, valid | dict(complet=value))):
                with self.subTest(value=value, before=before['complet']):
                    result = self.run_comparison(before, after, expected_error='complet doit être un booléen JSON')
                    self.assertEqual(result.returncode, 2)
                    self.assertNotIn('Traceback', result.stderr)

    def test_ticket_check_detects_a_swap_even_when_the_verdict_and_total_are_unchanged(self):
        a = question('a', 'echouee', 3, ticketAttendu=True, confidentielle=True, question='libellé privé')
        b = question('b', 'echouee', 4, ticketAttendu=False)
        before = report([a, b])
        after = report([b | dict(ticketAttendu=True), a | dict(ticketAttendu=False)])
        self.assertEqual(self.run_comparison(before, after).returncode, 0)
        result = self.run_comparison(before, after, strict=False, tickets=True)
        self.assertEqual(result.returncode, 1)
        self.assertIn('TICKET PERDU a', result.stdout)
        self.assertIn('TICKET RETROUVÉ b', result.stdout)
        self.assertNotIn('libellé privé', result.stdout)

    def test_ticket_check_rejects_missing_proof_and_keeps_strict_checks(self):
        a = question('a', 'echouee', 3, ticketAttendu=True)
        b = question('b', 'reussie', 1)
        before = report([a, b])
        for rows in ([b], [b, a | dict(ticketAttendu=None)], [b, question('a', 'echouee', 3)]):
            result = self.run_comparison(before, report(rows), tickets=True)
            self.assertEqual(result.returncode, 1)
            self.assertIn('PREUVE TICKET PERDUE a', result.stdout)
        self.assertEqual(self.run_comparison(before, before, tickets=True).returncode, 0)
        self.assertEqual(self.run_comparison(before, report([a]), strict=False, tickets=True).returncode, 1)
        self.assertEqual(self.run_comparison(before, report([b], complet=False), tickets=True).returncode, 2)

    def test_ticket_check_rejects_invalid_values_and_an_empty_reference(self):
        a = question('a', 'echouee', 3, ticketAttendu=True)
        before = report([a])
        for value in ('false', 0, 1):
            invalid = report([a | dict(ticketAttendu=value)])
            for x, y in ((before, invalid), (invalid, before)):
                result = self.run_comparison(x, y, tickets=True, expected_error='ticketAttendu')
                self.assertEqual(result.returncode, 2)
        missing = report([a | dict(ticketAttendu=None)])
        self.assertEqual(self.run_comparison(missing, before, tickets=True, expected_error='référence').returncode, 2)
        self.assertEqual(self.run_comparison(report([a | dict(ticketAttendu=False)]), before, tickets=True).returncode, 0)

    def test_strict_cli_keeps_older_reports_without_completion_field_compatible(self):
        before = report([question('preuve', 'reussie', 1.0)])
        after = report([question('preuve', 'reussie', 1.0)])
        del before['complet']
        del after['complet']
        result = self.run_comparison(before, after)
        self.assertEqual(result.returncode, 0)
        self.assertNotIn('COMPARAISON PARTIELLE', result.stdout)


if __name__ == '__main__':
    unittest.main()
