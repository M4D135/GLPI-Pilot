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


if __name__ == '__main__':
    unittest.main()
