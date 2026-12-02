import contextlib
import importlib.util
import io
import json
import pathlib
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
    def setUp(self):
        self.before = report([
            question('actifs', 'reussie', 2.0, steps=(('search', 1500), ('answer', 500))),
            question('titre', 'reussie', 12.0),
            question('lente', 'echouee', 30.0, [('filtre statusCode', '6', 'absent', False)]),
            question('retiree', 'observee', 5.0)])
        self.after = report([
            question('actifs', 'reussie', 2.1, steps=(('search', 1600), ('answer', 500))),
            question('titre', 'echouee', 20.0, [('outil', 'search', 'modules', False)]),
            question('lente', 'reussie', 9.0),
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


if __name__ == '__main__':
    unittest.main()
