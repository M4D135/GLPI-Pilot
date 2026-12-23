'use strict';
// « Tester l’assistant » on the page: start, follow, pause, read the whole report before it leaves, look at one question and correct its mark.
// The host is synthetic; what it must refuse, and what the report may hold, are checked by tests/TrialChecks.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const web = path.resolve(__dirname, '../../web');
const types = { '.js': 'text/javascript', '.css': 'text/css' };
const shots = process.env.GLPI_TEST_CAPTURES;

module.exports = async function checkTrial(browser) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
  page.setDefaultTimeout(8000);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
  assert.match(index, /css\/assistant-epreuve\.css/, 'The page carries the styles of the trial');
  const styles = [...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => `<link rel="stylesheet" href="/${match[1]}">`).join('');
  await page.route('**/*', async route => {
    const url = new URL(route.request().url());
    if (url.origin !== 'https://epreuve.test') return route.abort();
    if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">' + styles + '</head><body><main class="workspace"><div class="page-content"></div></main></body></html>' });
    if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
    return route.fulfill({ contentType: types[path.extname(url.pathname)], body: await fs.readFile(path.join(web, url.pathname)) });
  });
  await page.goto('https://epreuve.test/');
  await page.evaluate(async () => {
    const H = window.H = { ops: [], handlers: new Set() };
    const report = '{\n  "format": "glpi-aipilot-examen/1",\n  "passage": {\n    "id": "abcdefgh"\n  }\n}';
    const plan = [['C01', 'contre', 'reussi', 'aucune', 'aucun-cas'], ['E01', 'examen', 'reussi', 'lenteur', 'premier'], ['E02', 'examen', 'a-relire', 'discutable', 'absent'], ['S01', 'scenario', 'reussi', 'aucune', 'sans-objet'], ['E03', 'examen', 'echec', 'recherche', 'absent'], ['S02', 'scenario', 'non-joue', 'aucune', 'sans-objet']];
    const lengths = { short: { questions: 20, seconds: null }, full: { questions: 49, seconds: null } };
    H.view = { state: 'none', waiting: '', asking: '', note: '', length: '', started: null, done: 0, total: 0, remaining: null, items: [], lengths };
    H.tell = (more = {}) => { H.view = { ...H.view, ...more }; for (const handler of H.handlers) handler(structuredClone(H.view)); };
    H.answer = (done, more = {}) => H.tell({ done, total: plan.length, items: plan.map(([id, kind, verdict, cause, place], index) => ({ id, kind, asked: index < done, verdict: index < done ? verdict : 'non-joue', cause: index < done ? cause : 'aucune', place, corrected: false })), ...more });
    const item = id => {
      const { kind, verdict, cause, place, corrected } = H.view.items.find(entry => entry.id === id), talk = id === 'S01';
      const turn = { route: '', error: '', text: 'Remplacez le <b>tambour</b>, puis purgez le spouleur.', shown: [{ tickets: ['90', '81'] }, { tickets: [] }], down: ['glpi', 'reclasseur'], read: 24, live: 2, removed: 1, usefulSeconds: 3.4, totalSeconds: 21.2 };
      return { id, kind, verdict, cause, place, corrected, computed: 'a-relire', messages: talk ? ['Le premier message', 'Le second message'] : ['L’imprimante laisse des traces noires'], ticket: '160', title: 'Traces noires', expected: 'Tambour remplacé.',
        precedents: kind === 'examen' ? ['100'] : [], hidden: 3, asked: true, seen: talk ? [turn, { ...turn, text: 'La suite.' }] : [turn] };
    };
    H.backend = (op, args) => {
      if (op === 'trial.start') { H.view = { ...H.view, state: 'running', length: args.length, started: '2026-03-02T09:30:00Z', done: 0, total: 0, items: [], note: '' }; return H.view; }
      if (op === 'trial.pause') return H.view = { ...H.view, state: 'paused' };
      if (op === 'trial.resume') return H.view = { ...H.view, state: 'running', note: '' };
      if (op === 'trial.finish') return H.view = { ...H.view, state: 'over' };
      if (op === 'trial.erase') return H.view = { ...H.view, state: 'none', started: null, done: 0, total: 0, items: [] };
      if (op === 'trial.state') { if (H.fail) throw new Error('Déverrouillez le poste.'); return H.view; }
      if (op === 'trial.report' && H.unreadable) throw new Error('Le rapport n’est pas montré.');
      if (op === 'trial.report') return { text: report, lines: Array.from({ length: 10 }, (_, index) => `Phrase ${index + 1} du résumé.`), against: ['Face à l’épreuve précédente : 5 questions communes.'], over: true };
      if (op === 'trial.item') return item(args.id);
      if (op === 'trial.grade') { H.view.items = H.view.items.map(entry => entry.id === args.id ? { ...entry, verdict: args.verdict || 'a-relire', cause: args.verdict === 'reussi' ? 'aucune' : 'discutable', corrected: !!args.verdict } : entry); return item(args.id); }
      if (op === 'trial.copy') return { copied: true };
      if (op === 'trial.save') return { cancelled: !!H.cancel };
      throw new Error('Opération inattendue : ' + op);
    };
    H.api = { on: (name, handler) => { if (name !== 'trial.progress') throw new Error(name); H.handlers.add(handler); return () => H.handlers.delete(handler); },
      async call(op, args = {}) { H.ops.push({ op, args: structuredClone(args) }); return structuredClone(H.backend(op, args)); } };
    H.mount = async () => {
      H.leave?.abort(); H.leave = new AbortController();
      const root = document.createElement('div'); root.className = 'page-content'; document.querySelector('.page-content').replaceWith(root);
      const { renderEpreuve } = await import('/js/pages/assistant/epreuve.js');
      await renderEpreuve({ root, api: H.api, state: {}, signal: H.leave.signal, navigate: () => {} });
    };
    await H.mount();
  });
  const calls = op => page.evaluate(name => H.ops.filter(entry => entry.op === name).map(entry => entry.args), op);
  const shot = async name => { if (shots) await page.screenshot({ path: path.join(shots, 'epreuve-' + name + '.png'), fullPage: true }); };
  const press = name => page.getByRole('button', { name, exact: true }).click();

  // One button, two lengths, and no time promised before the first answers.
  assert.equal(await page.getByRole('button').count(), 1);
  assert.equal(await page.getByRole('radio').count(), 2);
  assert.equal(await page.getByText('durée connue après les premières questions').count(), 2);
  assert.equal(await page.getByText('Question par question').isVisible(), false);
  await shot('depart');
  await page.getByRole('radio', { name: /Complète/ }).check();
  await press('Lancer l’épreuve');
  assert.deepEqual(await calls('trial.start'), [{ length: 'complete' }]);
  await page.getByText('Préparation des questions…').waitFor();
  assert.equal(await page.evaluate(() => document.activeElement.textContent), 'Épreuve en cours', 'The keyboard goes on from what replaced the button');

  // The answers arrive: figures move, the questions appear one by one, what is open stays open.
  await page.evaluate(() => H.answer(2, { remaining: 620 }));
  await page.getByText('2 questions sur 6').waitFor();
  await page.getByText('encore environ 10 minutes').waitFor();
  const rows = page.locator('.trial-item');
  assert.equal(await rows.count(), 2);
  await rows.nth(1).locator('summary').click();
  await rows.nth(1).getByText('Tambour remplacé.').waitFor();
  await page.evaluate(() => H.answer(4, { remaining: 60, waiting: 'person' }));
  await page.getByText('En attente : vos demandes passent d’abord.').waitFor();
  assert.equal(await rows.count(), 4);
  assert.equal(await rows.nth(1).getAttribute('open') !== null, true);
  assert.equal((await calls('trial.item')).length, 1, 'An open question is not read again at each answer');
  await shot('en-cours');
  await press('Mettre en pause');
  await page.getByRole('heading', { name: 'Épreuve en pause' }).waitFor();
  await page.evaluate(() => H.tell({ note: 'L’épreuve est en pause : les moteurs de l’assistant ont été arrêtés.' }));
  await page.getByText('les moteurs de l’assistant ont été arrêtés').waitFor();
  await press('Reprendre');
  await page.getByRole('heading', { name: 'Épreuve en cours' }).waitFor();
  await page.evaluate(() => H.answer(6, { state: 'over', waiting: '', remaining: null }));

  // The whole report is on the screen before the buttons that make it leave.
  const text = page.locator('.trial-json');
  await text.waitFor();
  assert.equal(JSON.parse(await text.textContent()).format, 'glpi-aipilot-examen/1');
  assert.equal(await page.locator('.trial-result > .card').first().locator('.trial-lines').first().locator('li').count(), 10);
  assert.equal(await text.evaluate(node => !!(node.compareDocumentPosition([...document.querySelectorAll('button')].find(button => button.textContent === 'Copier le rapport')) & Node.DOCUMENT_POSITION_FOLLOWING)), true);
  assert.equal((await calls('trial.copy')).length, 0);
  await press('Copier le rapport');
  await page.getByText('Le rapport est copié.').waitFor();
  await page.evaluate(() => { H.cancel = true; });
  await press('Enregistrer…');
  assert.equal(await page.getByText('Le rapport est enregistré.').count(), 0, 'A cancelled choice of file saves nothing, and does not say so');
  await shot('rapport');

  // One question: what was asked, answered and expected, and a mark that the person corrects.
  assert.deepEqual(await rows.locator('.badge').allTextContents(), ['Réussi', 'Réussi', 'À relire', 'Réussi', 'Raté', 'Non jugée']);
  await rows.nth(2).locator('summary').click();
  await rows.nth(2).getByText('Remplacez le <b>tambour</b>, puis purgez le spouleur.').waitFor();
  await rows.nth(2).getByText('Tickets montrés, dans l’ordre : #90, #81 ; fiche ou note.').waitFor();
  await rows.nth(2).getByText('Sans réponse : GLPI, le tri des cas.').waitFor();
  await rows.nth(2).getByText('24 tickets lus, dont 2 dans GLPI · premier cas utile après 3,4 s · réponse complète en 21 s · 1 phrase retirée après contrôle').waitFor();
  const reports = (await calls('trial.report')).length;
  await rows.nth(2).getByRole('button', { name: 'Bonne réponse' }).click();
  await rows.nth(2).getByText('note corrigée par vous').waitFor();
  assert.equal(await rows.nth(2).locator('.badge').textContent(), 'Réussi');
  await rows.nth(2).getByText('Note donnée par vous. Note calculée : à relire.').waitFor();
  assert.equal(await rows.nth(2).getByRole('button', { name: 'Bonne réponse' }).getAttribute('aria-pressed'), 'true');
  await page.waitForFunction(count => H.ops.filter(entry => entry.op === 'trial.report').length > count, reports);
  await rows.nth(2).getByRole('button', { name: 'Revenir à la note calculée' }).click();
  await rows.nth(2).locator('.badge', { hasText: 'À relire' }).waitFor();
  assert.deepEqual((await calls('trial.grade')).map(args => args.verdict), ['reussi', '']);
  await rows.nth(3).locator('summary').click();
  await rows.nth(3).getByText('Le second message').waitFor();
  await shot('question');
  assert.equal(await page.locator('b').count(), 0, 'What was answered is text');

  // Narrow, dark, and by the keyboard.
  await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
  await page.setViewportSize({ width: 420, height: 900 });
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'Nothing overflows on a narrow window');
  await shot('etroit-sombre');
  await rows.nth(4).locator('summary').focus();
  await page.keyboard.press('Enter');
  await rows.nth(4).getByText('Le bon cas n’est pas revenu de la recherche.').waitFor();

  // A report that cannot be shown says so, and leaves the way open for another trial.
  await page.evaluate(async () => { H.unreadable = true; await H.mount(); });
  await page.getByRole('alert').getByText('Le rapport n’est pas montré.').waitFor();
  assert.equal(await page.getByRole('button', { name: 'Lancer l’épreuve' }).isEnabled(), true);
  assert.equal(await page.getByRole('button', { name: 'Copier le rapport' }).count(), 0);

  // Nothing to judge is not « rien à signaler ».
  await rows.nth(5).locator('summary').click();
  await rows.nth(5).getByText('la suite ne se juge pas').waitFor();

  // Erasing asks first. Leaving the page stops listening.
  await press('Effacer les épreuves de ce poste…');
  await page.getByRole('dialog').getByRole('button', { name: 'Annuler' }).click();
  assert.equal((await calls('trial.erase')).length, 0);
  await press('Effacer les épreuves de ce poste…');
  await page.getByRole('dialog').getByRole('button', { name: 'Effacer', exact: true }).click();
  await page.getByRole('heading', { name: 'Lancer l’épreuve' }).waitFor();
  assert.equal(await rows.count(), 0);
  await page.evaluate(() => { H.leave.abort(); });
  assert.equal(await page.evaluate(() => H.handlers.size), 0);
  await page.evaluate(async () => { H.fail = true; await H.mount(); });
  await page.getByRole('alert').getByText('Déverrouillez le poste.').waitFor();
  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Tester l’assistant · lancer, suivre, mettre en pause, lire le rapport avant de le copier, question par question, note corrigée, effacer, fenêtre étroite et clavier.');
};
if (require.main === module) (async () => {
  const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try { await module.exports(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
