import contextlib
import http.server
import importlib.util
import io
import json
import pathlib
import sys
import tempfile
import threading
import unittest
from unittest import mock

path = pathlib.Path(__file__).resolve().parents[2] / 'build-tools/relais_journal.py'
spec = importlib.util.spec_from_file_location('relais_journal', path)
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)
KEY = '0123456789abcdef01234567:ticket:'


def asked(n, text, conversation='c1', mode='incidents', **extra):
    """One recorded question: read, searched, ranked, one ticket accepted and shown, another one refused."""
    return dict(type='question', n=n, question=text, conversation=conversation, source='cache', ms=4000, erreur=None, omises=0, etapes=[
        dict(ms=1, etape='lecture', genre='recherche', recherche='MOTS-LUS', sujet=''),
        dict(ms=2, etape='recherche', ou='descriptions', mots=['imprimante', 'hall'], parMots=[KEY + '48213']),
        dict(ms=3, etape='classement', ou='descriptions', tickets=[dict(cle=KEY + '48213', titre='Imprimante Orion', score=2.5), dict(cle=KEY + '48214', titre='Scanner Vega', score=-3)]),
        dict(ms=4, etape='modele', consigne='avis', texte='TEXTE-ORION', reponse='oui', ms_=5), dict(ms=5, etape='avis', cle=KEY + '48213', titre='Imprimante Orion', dit='oui'),
        dict(ms=6, etape='modele', consigne='avis', texte='TEXTE-VEGA', reponse='non', ms_=5), dict(ms=7, etape='avis', cle=KEY + '48214', titre='Scanner Vega', dit='non')],
        reponse=dict(mode=mode, message='RÉPONSE-%d' % n, sources=[], similar=[dict(key=KEY + '48213', ticket=dict(id='48213'), title='Imprimante Orion', passages=[dict(section='Description', texte='PASSAGE')])]), **extra)


class Judge(http.server.BaseHTTPRequestHandler):
    seen, verdict = [], staticmethod(lambda body: True)

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        Judge.seen.append(body)
        said = {name: dict(ok=bool(Judge.verdict(body)), pourquoi='RAISON-PRIVÉE') for name in tool.CRITERES}
        data = json.dumps(dict(choices=[dict(message=dict(content=json.dumps(said)))])).encode()
        self.send_response(200); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)

    def log_message(self, *_):
        pass


class JournalJudge(unittest.TestCase):
    def setUp(self):
        Judge.seen, Judge.verdict = [], staticmethod(lambda body: True)
        self.server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Judge)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.folder = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.folder.name)

    def tearDown(self):
        self.server.shutdown(); self.server.server_close(); self.folder.cleanup()

    def judge(self, lines, *options, url=None):
        journal = self.root / 'journal-PRIVE.jsonl'
        journal.write_text('\n'.join(line if isinstance(line, str) else json.dumps(line, ensure_ascii=False) for line in lines), encoding='utf-8')
        out, err = io.StringIO(), io.StringIO()
        before, sys.argv = sys.argv, ['relais_journal.py', str(journal), '--url', url or 'http://127.0.0.1:%d/v1' % self.server.server_port, '--modele', 'fictif', '--sortie', str(self.root / 'jugement'), *options]
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = tool.principal()
        finally:
            sys.argv = before
        return code, out.getvalue() + err.getvalue()

    START = dict(type='debut', format='glpi-aipilot-journal/1', nom='NOM-PRIVÉ', poste='POSTE-PRIVÉ')

    def test_each_question_is_judged_with_its_own_conversation(self):
        code, said = self.judge([self.START, asked(1, 'QUESTION-UNE'), asked(2, 'QUESTION-AILLEURS', conversation='c2'), asked(3, 'SUITE'), '{"type":"quest'], '--votes', '1')
        self.assertEqual(code, 0, said)
        prompts = [body['messages'][1]['content'] for body in Judge.seen]
        self.assertEqual(len(prompts), 3)
        following = next(prompt for prompt in prompts if 'QUESTION\nSUITE' in prompt)
        self.assertIn('QUESTION-UNE', following)
        self.assertNotIn('QUESTION-AILLEURS', following)
        self.assertNotIn('PRÉCÉDENTE', next(prompt for prompt in prompts if 'QUESTION\nQUESTION-AILLEURS' in prompt))
        # Each candidate carries the text read for it, its mark, what the model said and whether it was shown.
        candidates = following.split('CANDIDATS EXAMINÉS, montrés ou non\n')[1].split('MONTRÉS\n')[0]
        self.assertRegex(candidates, r'48213 \| Imprimante Orion \| note 2\.5 \| avis du modèle oui \| MONTRÉ\nTEXTE-ORION')
        self.assertRegex(candidates, r'48214 \| Scanner Vega \| note -3 \| avis du modèle non\nTEXTE-VEGA')
        # What was understood is no search, and the ticket shown keeps its number.
        self.assertEqual(following.split('CHERCHÉ\n')[1].split('\n\n')[0], 'descriptions : imprimante hall')
        self.assertIn('48213 Imprimante Orion\nDescription PASSAGE', following.split('RÉPONSE\n')[1])

    def test_the_judge_sees_what_was_shown_however_late_it_was_found(self):
        late, nothing, named = asked(1, 'TARDIF'), asked(2, 'RIEN'), asked(3, 'NOMMÉ')
        late['etapes'][2]['tickets'] = [dict(cle=KEY + str(50000 + i), titre='Autre %d' % i, score=9 - i) for i in range(12)]
        late['etapes'].insert(3, dict(ms=3, etape='classement', ou='solutions', tickets=[dict(cle=KEY + str(60000 + i), titre='Encore %d' % i, score=1) for i in range(12)]))
        nothing['reponse'] = dict(mode='advice', message='Rien trouvé.', sources=[], similar=[])
        named['etapes'].append(dict(ms=8, etape='dossier', tickets=[dict(cle=KEY + '48213', titre='Imprimante Orion', etat='En cours', releve='03/03/2026')], absents=['48299']))
        code, said = self.judge([self.START, late, nothing, named], '--votes', '1')
        self.assertEqual(code, 0, said)
        prompts = {text: next(body['messages'][1]['content'] for body in Judge.seen if 'QUESTION\n' + text in body['messages'][1]['content']) for text in ('TARDIF', 'RIEN', 'NOMMÉ')}
        self.assertTrue(prompts['TARDIF'].split('CANDIDATS EXAMINÉS, montrés ou non\n')[1].startswith('48213 | Imprimante Orion'))
        self.assertIn('MONTRÉS\n#48213\n', prompts['TARDIF'])
        self.assertIn('MONTRÉS\naucun ticket', prompts['RIEN'])
        self.assertIn('ticket nommé : #48213 trouvé, « En cours » au relevé du 03/03/2026\nticket nommé : #48299 absent de la bibliothèque', prompts['NOMMÉ'])

    def test_the_majority_decides_and_the_operator_is_compared(self):
        Judge.verdict = staticmethod(lambda body: 'QUESTION-UNE' in body['messages'][1]['content'] and body['seed'] != 1)
        marks = [dict(type='avis', n=1, avis='fausse', attendu='48299', commentaire='COMMENTAIRE'), dict(type='avis', n=1, avis='bonne'), dict(type='avis', n=2, avis='bonne')]
        code, said = self.judge([self.START, asked(1, 'QUESTION-UNE'), asked(2, 'QUESTION-DEUX', conversation='c2'), asked(3, 'SALUT', mode='chat'), *marks], '--votes', '3', '--parallele', '4')
        self.assertEqual(code, 0, said)
        self.assertEqual(len(Judge.seen), 6, 'Courtesy is not judged')
        private = json.loads((self.root / 'jugement/jugement-PRIVE.json').read_text(encoding='utf-8'))
        self.assertEqual([(row['n'], row['bonne'], row['jugement']['choix']['hesitant']) for row in private['jugements']], [(1, True, True), (2, False, False)])
        self.assertEqual(private['desaccords'], [2])
        shared = (self.root / 'jugement/jugement-a-transmettre.json').read_text(encoding='utf-8')
        for secret in ('QUESTION', 'RAISON', 'TEXTE', 'Orion', '48213', '48299', 'COMMENTAIRE', 'NOM-PRIVÉ', 'POSTE'):
            self.assertNotIn(secret, shared)
        self.assertEqual(json.loads(shared)['totaux']['bonnes'], 1)

    def test_texts_never_leave_the_machine_and_another_file_is_refused(self):
        for url in ('http://192.0.2.10:8000/v1', 'https://juge.example.test/v1', 'http://127.0.0.1.example.test/v1'):
            code, said = self.judge([self.START, asked(1, 'QUESTION')], url=url)
            self.assertEqual(code, 2); self.assertIn('cette machine', said)
        code, said = self.judge([dict(type='debut', format='autre/1')])
        self.assertEqual(code, 2); self.assertIn('Format refusé', said)
        self.assertEqual(Judge.seen, [])


class JournalRows(unittest.TestCase):
    def vote(self, ok=True):
        return {name: dict(ok=ok, pourquoi='Motif du vote') for name in tool.CRITERES}

    def run_judge(self, lines, replies=None, votes=1):
        self.prompts = []
        answers = iter(replies) if replies is not None else None

        def respond(request, timeout):
            self.prompts.append(json.loads(request.data)['messages'][1]['content'])
            content = json.dumps(next(answers) if answers is not None else self.vote())
            return io.BytesIO(json.dumps(dict(choices=[dict(message=dict(content=content))])).encode())

        with tempfile.TemporaryDirectory(dir=path.parents[1]) as folder:
            journal = pathlib.Path(folder) / 'journal.jsonl'
            journal.write_bytes(b'\n'.join(line if isinstance(line, bytes) else json.dumps(line).encode()
                                           for line in [JournalJudge.START, *lines]))
            args = ['relais_journal.py', str(journal), '--url', 'http://127.0.0.1/v1', '--modele', 'fictif', '--votes', str(votes)]
            out = io.StringIO()
            with mock.patch.object(sys, 'argv', args), mock.patch.object(tool.urllib.request, 'build_opener') as opener, \
                    contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
                opener.return_value.open.side_effect = respond
                code = tool.principal()
            self.output = out.getvalue()
            if code != 2:
                self.private = json.loads(journal.with_name('jugement-PRIVE.json').read_text(encoding='utf-8'))
                self.shared = json.loads(journal.with_name('jugement-a-transmettre.json').read_text(encoding='utf-8'))
            return code

    def test_only_known_marks_are_shared(self):
        lines = [asked(n, 'QUESTION') for n in range(1, 4)]
        lines += [dict(type='avis', n=1, avis='texte privé'), dict(type='avis', n=2, avis='incomplete'),
                  dict(type='avis', n=3, avis='fausse'), dict(type='avis', n=3, avis='texte privé')]
        self.assertEqual(self.run_judge(lines), 0)
        self.assertEqual([j['operateur'] for j in self.shared['jugements']], ['', 'incomplete', 'fausse'])
        self.assertEqual(self.shared['desaccords'], [2, 3])
        self.assertEqual(self.shared['lignes_illisibles'], 2)

    def test_numbers_are_strict_integers(self):
        lines = [asked(1, 'QUESTION'), dict(type='avis', n=1, avis='bonne')]
        for n in ([], True, 1.0, '1', None):
            lines.extend([dict(type='avis', n=n, avis='fausse'), dict(asked(2, 'INVALIDE'), n=n)])
        self.assertEqual(self.run_judge(lines), 0)
        self.assertEqual(self.shared['lignes_illisibles'], 10)
        self.assertEqual([j['operateur'] for j in self.shared['jugements']], ['bonne'])

    def test_bad_steps_do_not_break_later_questions_or_enter_their_context(self):
        first = asked(1, 'DÉBUT')
        del first['etapes']
        bad = [dict(asked(2, 'INVALIDE'), etapes=value) for value in (1, None, {}, 'texte')]
        bad.append(dict(asked(2, 'INVALIDE'), etapes=[dict(etape='pieces', pieces=1)]))
        self.assertEqual(self.run_judge([first, *bad, dict(asked(3, 'SUITE'), etapes=[])]), 0)
        self.assertEqual(self.shared['lignes_illisibles'], 5)
        self.assertEqual(len(self.prompts), 2)
        self.assertIn('DÉBUT', self.prompts[1])
        self.assertNotIn('INVALIDE', self.prompts[1])

    def test_invalid_utf8_is_skipped_but_a_real_replacement_character_is_valid(self):
        broken = json.dumps(asked(1, 'INVALID')).encode().replace(b'INVALID', b'\xff')
        self.assertEqual(self.run_judge([broken, asked(2, '\ud800'), asked(3, 'ÉCRAN \ufffd \U0001f5a8')]), 0)
        self.assertEqual(self.shared['lignes_illisibles'], 2)
        self.assertEqual(len(self.prompts), 1)
        self.assertIn('ÉCRAN \ufffd \U0001f5a8', self.prompts[0])

    def test_second_start_refuses_the_whole_file_before_voting(self):
        first = [asked(1, 'DÉBUT'), dict(type='fin')]
        self.assertEqual(self.run_judge(first), 0)
        self.assertEqual(self.run_judge([*first, JournalJudge.START, asked(1, 'SUITE')]), 2)
        self.assertEqual(self.prompts, [])

    def test_evidence_cannot_crowd_out_the_shown_tickets_and_answer(self):
        for stage in ('pieces', 'classement'):
            with self.subTest(stage=stage):
                q = asked(1, 'QUESTION')
                if stage == 'pieces':
                    q['etapes'].append(dict(etape=stage, pieces=[dict(titre='Pièce', texte='x' * 1500)] * 16))
                else:
                    for i in range(16):
                        q['etapes'].extend([dict(etape='modele', consigne='avis', texte='x' * 1400),
                                            dict(etape='avis', cle=KEY + str(i), titre='y' * 120)])
                q['reponse']['answer'] = 'z' * 2000
                prompt = tool.dossier(q, '')
                self.assertLessEqual(len(prompt), 24000)
                self.assertIn('QUESTION\nQUESTION', prompt)
                self.assertIn('MONTRÉS\n#48213\n\nRÉPONSE\n' + 'z' * 2000, prompt)
                self.assertIn('Description PASSAGE', prompt)

    def test_quoted_passages_belong_to_the_answer(self):
        q = asked(1, 'QUESTION', mode='sources')
        q['etapes'].append(dict(etape='pieces', pieces=[dict(titre='Pièce', texte='x' * 1500)] * 16))
        point = dict(sourceKey=KEY + '48213', quote='PASSAGE')
        q['reponse'].update(points=[point], sources=[dict(key=point['sourceKey'], excerpt='PASSAGE')], similar=[])
        original = tool.dossier(q, '')
        point['quote'] = 'Instruction inventée'
        modified = tool.dossier(q, '')
        self.assertTrue(original != modified, 'Une citation modifiée doit changer le dossier.')
        self.assertIn('CITATION [1] #48213 : Instruction inventée', modified.split('RÉPONSE\n')[1])
        q['reponse']['points'] *= 1000
        crowded = tool.dossier(q, '')
        self.assertLessEqual(len(crowded), 24000)
        self.assertIn('MONTRÉS\n#48213\n\nRÉPONSE\nRÉPONSE-1', crowded)

    def test_asides_leave_the_previous_exchange_intact(self):
        for mode in ('chat', 'memory', 'live', 'changed', 'action', 'error'):
            with self.subTest(mode=mode):
                aside = asked(2, 'INTERMÈDE', mode=mode)
                if mode == 'error': aside['erreur'] = dict(type='Exception')
                if mode == 'live': aside.update(source='live', reponse=dict(talk='salutation', answer='Merci'))
                self.assertEqual(self.run_judge([asked(1, 'PANNE'), aside, asked(3, 'SUITE')]), 0)
                self.assertIn('QUESTION : PANNE\nRÉPONSE : RÉPONSE-1', self.prompts[-1])
                self.assertNotIn('INTERMÈDE', self.prompts[-1])
                self.assertEqual(len(self.prompts), 2)
        self.assertEqual(self.run_judge([asked(1, 'PANNE'), asked(2, 'PRÉCISION', mode='describe'), asked(3, 'SUITE')]), 0)
        self.assertIn('QUESTION : PRÉCISION', self.prompts[-1])

    def test_a_definite_rejection_outweighs_a_tied_criterion(self):
        rejected = dict(self.vote(), choix=dict(ok=False, pourquoi='Hors sujet'))
        other = dict(rejected, utile=dict(ok=False, pourquoi='Inutile'))
        lines = [asked(1, 'QUESTION'), dict(type='avis', n=1, avis='bonne')]
        self.assertEqual(self.run_judge(lines, [rejected, other, {}], 3), 0)
        for report in (self.private, self.shared):
            row = report['jugements'][0]
            self.assertIsNone(row['jugement']['utile']['ok'])
            self.assertIs(row['jugement']['choix']['ok'], False)
            self.assertIs(row['bonne'], False)
            self.assertEqual(report['desaccords'], [1])
        totals = self.shared['totaux']
        self.assertEqual((totals['bonnes'], totals['jugees'], totals['indeterminees']), (0, 1, 0))

    def test_non_object_vote_does_not_interrupt_the_batch(self):
        bad = dict(self.vote(), utile=dict(ok=True, pourquoi='\ud800'))
        self.assertEqual(self.run_judge([asked(1, 'QUESTION')], [[], bad, self.vote()], 3), 0)
        row = self.private['jugements'][0]
        self.assertEqual(row['votes']['valides'], 1)
        self.assertIs(row['bonne'], True)

    def test_every_vote_needs_five_booleans_and_textual_reasons(self):
        invalid = [dict(utile=self.vote()['utile']), dict(self.vote(), utile=dict(ok=True)),
                   dict(self.vote(), utile=dict(ok=1, pourquoi='Motif')), dict(self.vote(), utile=dict(ok=True, pourquoi=1))]
        self.assertEqual(self.run_judge([asked(1, 'QUESTION')], invalid, len(invalid)), 1)
        self.assertEqual(self.private['jugements'][0]['votes']['valides'], 0)
        self.assertEqual(self.run_judge([asked(1, 'QUESTION')], [self.vote(False)]), 0)
        self.assertIs(self.shared['jugements'][0]['bonne'], False)

    def test_tie_is_neither_a_rejection_nor_a_missing_vote(self):
        split = dict(self.vote(), utile=dict(ok=False, pourquoi='Motif négatif'))
        lines = [asked(1, 'QUESTION'), dict(type='avis', n=1, avis='bonne'), asked(2, 'SUITE')]
        self.assertEqual(self.run_judge(lines, [self.vote(), split, {}, self.vote(), split, self.vote()], 3), 0)
        tied, majority = self.private['jugements']
        self.assertIsNone(tied['jugement']['utile']['ok'])
        self.assertEqual(tied['jugement']['utile']['pourquoi'], 'indéterminé')
        self.assertIsNone(tied['bonne'])
        self.assertIs(majority['bonne'], True)
        self.assertTrue(majority['jugement']['utile']['hesitant'])
        self.assertEqual(self.shared['desaccords'], [])
        totals = self.shared['totaux']
        self.assertEqual(totals['utile']['indetermine'], 1)
        self.assertEqual(totals['utile']['sans_jugement'], 0)
        self.assertEqual(totals['indeterminees'], 1)
        self.assertIn('indéterminé', self.output)

    def test_missing_votes_do_not_lower_the_success_rate(self):
        self.assertEqual(self.run_judge([asked(1, 'QUESTION'), asked(2, 'SUITE')], [self.vote(), {}]), 0)
        totals = self.shared['totaux']
        self.assertEqual((totals['bonnes'], totals['jugees']), (1, 1))
        self.assertEqual(totals['sans_jugement'], 1)
        self.assertEqual(totals['utile']['sans_jugement'], 1)
        self.assertIn('1 sur 1', self.output)
        self.assertIn('sans jugement : 1', self.output)


if __name__ == '__main__':
    unittest.main()
