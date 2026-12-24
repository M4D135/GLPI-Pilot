'use strict';
// The page « Savoir »: what it says of the study in progress, how a card is reviewed, and what it asks of the application. The host is synthetic.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const web = path.resolve(__dirname, '../../web');
const types = { '.js': 'text/javascript', '.css': 'text/css' };

module.exports = async function checkStudyPage(browser, captures) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
  page.setDefaultTimeout(8000);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
  const styles = [...new Set([...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => match[1])).add('css/assistant-savoir.css')].map(file => `<link rel="stylesheet" href="/${file}">`).join('');
  await page.route('**/*', async route => {
    const url = new URL(route.request().url());
    if (url.origin !== 'https://savoir.test') return route.abort();
    if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">'
      + styles + '</head><body><main class="workspace"><div class="page-content"></div></main></body></html>' });
    if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
    return route.fulfill({ contentType: types[path.extname(url.pathname)], body: await fs.readFile(path.join(web, url.pathname)) });
  });
  await page.goto('https://savoir.test/');
  await page.evaluate(async () => {
    const at = '2026-03-02T09:30:00Z';
    const line = (text, ...tickets) => ({ text, tickets, edited: false });
    const card = (id, subject, status = 'proposed') => ({ id, status, reason: '', at, reviewed: null, card: {
      subject, tickets: 9, signs: [line('Le voyant du lecteur reste rouge.', '101', '151')], causes: [line('Le badge était désactivé dans le contrôleur d’accès.', '101')],
      gestures: [line('Réencodage du badge depuis le poste d’accueil.', '101', '151', '251', '301'), line('Remplacement du lecteur mural <b>par</b> un modèle neuf.', '201')], controls: [line('Test de passage concluant.', '101')] } });
    const H = window.H = { ops: [], listeners: {}, refuse: '', view: {
      available: true, tickets: 'essai:ticket:', now: { working: false, asked: false, waits: '', subject: '', stage: '', done: 0, total: 0 }, atRest: { allowed: false, waits: 'off' }, full: false,
      cards: [{ card: card('f1', 'Badge refusé au portillon'), reason: '3 questions sur ce sujet sont restées sans réponse sûre.', exam: { alone: 12, carded: 16, total: 20, at } },
        { card: card('f2', 'Imprimante bloquée'), reason: '14 tickets résolus parlent de ce sujet, dont 5 sur les trois derniers mois.', exam: { alone: 4, carded: 3, total: 5, at } }],
      next: { subject: 'Boîte partagée invisible', reason: '8 tickets résolus parlent de ce sujet.', begun: false },
      topics: [{ id: 't1', subject: 'Connexion à distance coupée', reason: '', at, stage: 'done', outcome: '', refused: false, exam: { alone: 3, carded: 1, total: 4, at }, card: card('f0', 'Connexion à distance coupée', 'kept') },
        { id: 't2', subject: 'Scanner du comptoir', reason: '', at, stage: 'done', outcome: 'few', refused: false, exam: null, card: null }, { id: 't3', subject: 'Badge perdu', reason: '', at, stage: 'done', outcome: '', refused: true, exam: null, card: null }],
      last: { subject: 'Connexion à distance coupée', exam: { alone: 3, carded: 1, total: 4, at } } } };
    H.progress = state => { H.view.now = { ...H.view.now, asked: false, waits: '', ...state }; (H.listeners['study.progress'] || []).forEach(handler => handler(structuredClone(H.view.now))); };
    const api = {
      call: async (op, args = {}) => {
        H.ops.push([op, structuredClone(args)]);
        if (H.refuse && op !== 'study.view') { const text = H.refuse; H.refuse = ''; throw new Error(text); }
        if (op === 'study.idle') H.view.atRest = { allowed: args.enabled, waits: args.enabled ? 'used' : 'off' };
        if (op === 'study.review') H.view.cards = H.view.cards.filter(item => item.card.id !== args.id);
        if (op === 'study.start') H.view.now = { working: true, asked: true, waits: '', subject: args.subject || H.view.next.subject, stage: 'read', done: 3, total: 9 };
        if (op === 'study.stop') H.view.now = { ...H.view.now, working: false };
        return structuredClone(H.view);
      },
      on: (name, handler) => { (H.listeners[name] ||= []).push(handler); return () => { H.listeners[name] = H.listeners[name].filter(item => item !== handler); }; }
    };
    H.stop = new AbortController();
    const { renderSavoir } = await import('/js/pages/assistant/savoir.js');
    await renderSavoir({ api, state: {}, signal: H.stop.signal, navigate() {}, root: document.querySelector('.page-content') });
  });
  const ops = name => page.evaluate(wanted => window.H.ops.filter(([op]) => op === wanted).map(([, args]) => args), name);
  const text = selector => page.locator(selector).innerText();
  const press = name => page.getByRole('button', { name, exact: true }).first().click();
  const shot = async name => { if (captures) await page.screenshot({ path: path.join(captures, name + '.png'), fullPage: true }); };

  assert.deepEqual(await page.locator('.savoir-card h2').allInnerTexts(), ['À relire', 'Prochaine étude', 'Sujet par sujet', 'Dernier examen']);
  assert.equal(await page.locator('.savoir .button.primary').count(), 0, 'Aucune réponse n’est mise en avant.');
  assert.equal(await page.locator('.savoir-content b').count(), 0, 'Le texte d’un ticket reste du texte.');
  const whole = await text('.savoir');
  assert.ok(whole.includes('16 justes sur 20 avec la fiche, 12 sans.') && !whole.includes('%'), 'Des comptes, jamais un pourcentage : ' + whole);
  assert.ok(whole.includes('1 juste sur 4 avec la fiche') && whole.includes('3 justes sur 4 sans elle'), 'Un examen où la fiche fait moins bien est dit aussi : ' + whole);
  assert.ok((await page.locator('.savoir-review').nth(1).textContent()).includes('Elle fait moins bien que la recherche seule.') && !(await page.locator('.savoir-review').first().textContent()).includes('moins bien'), 'Une fiche qui fait moins bien le dit avant d’être relue.');
  assert.ok(whole.includes('Pas assez de tickets résolus') && whole.includes('Sujet écarté') && whole.includes('Servie à l’assistant'), whole);
  assert.equal(await page.locator('#savoir-libre').isChecked(), false, 'Le travail au repos est éteint au départ.');
  await shot('savoir-clair');
  await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
  await shot('savoir-sombre');
  await page.evaluate(() => { document.documentElement.dataset.theme = 'light'; });

  // The study goes on while a person reads: what they opened stays open, and the key they were on keeps the keyboard.
  await page.locator('.savoir-review summary', { hasText: 'Imprimante bloquée' }).click();
  await page.locator('.savoir-topics summary').first().click();
  await page.locator('.savoir-review').nth(1).getByRole('button', { name: 'Exacte' }).focus();
  const looks = (await ops('study.view')).length;
  await page.evaluate(() => { window.H.view.topics[1].stage = 'read'; window.H.progress({ working: true, subject: 'Scanner du comptoir', stage: 'card', done: 9, total: 9 }); });
  await page.waitForFunction(before => window.H.ops.filter(([op]) => op === 'study.view').length > before && document.querySelector('.savoir-topics').textContent.includes('Étude commencée'), looks);
  assert.deepEqual(await page.locator('.savoir-review').evaluateAll(cards => cards.map(card => card.open)), [true, true], 'Les fiches ouvertes le restent.');
  assert.equal(await page.locator('.savoir-topics details').first().evaluate(topic => topic.open), true, 'Le sujet ouvert le reste.');
  assert.equal(await page.evaluate(() => document.activeElement.textContent), 'Exacte', 'Le clavier reste où il était.');
  await page.locator('.savoir-topics summary').first().click();

  // A card being corrected keeps what the person types, even when the study moves on.
  await press('À corriger');
  const gestures = page.getByLabel('Gestes, du plus fréquent au moins fréquent');
  await gestures.fill('Réencodage du badge depuis le poste d’accueil.\n\nEssai au portillon avec la personne.');
  await page.evaluate(() => window.H.progress({ working: true, subject: 'Imprimante bloquée', stage: 'exam', done: 4, total: 12 }));
  await page.waitForFunction(() => document.querySelector('.savoir-now').textContent.includes('question 4 sur 12'));
  assert.ok((await gestures.inputValue()).includes('Essai au portillon'), 'La correction en cours est gardée.');
  assert.ok(await page.evaluate(() => [...document.querySelectorAll('.form-grid')].some(form => form.pilotHasUnsavedChanges?.())), 'Changer de compte demande d’abord ce qu’il faut faire de la correction.');
  await shot('savoir-correction');
  await page.evaluate(() => { window.H.refuse = 'Cette fiche contient un mot de passe. Retirez cette information.'; });
  await press('Enregistrer la correction');
  await page.locator('[role=alert]').waitFor();
  assert.ok((await gestures.inputValue()).includes('Essai au portillon'), 'Un refus ne perd pas la correction.');
  await press('Enregistrer la correction');
  await page.waitForFunction(() => document.querySelectorAll('.savoir-review').length === 1);
  assert.equal(await page.locator('[role=alert]').count(), 0, 'Le refus disparaît une fois la fiche enregistrée.');
  assert.deepEqual((await ops('study.review')).at(-1), { id: 'f1', verdict: 'corrected', signs: ['Le voyant du lecteur reste rouge.'], causes: ['Le badge était désactivé dans le contrôleur d’accès.'],
    gestures: ['Réencodage du badge depuis le poste d’accueil.', 'Essai au portillon avec la personne.'], controls: ['Test de passage concluant.'] });
  await press('Fausse');
  await page.waitForFunction(() => document.querySelector('.savoir').textContent.includes('Aucune fiche à relire.'));
  assert.equal((await ops('study.review')).at(-1).verdict, 'wrong');

  // What happens is said, and stops at one press.
  await page.evaluate(() => { window.H.progress({ working: false }); });
  await page.getByLabel('Donner un sujet').fill('scanner muet');
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('.savoir-now').textContent.includes('« scanner muet » : je lis le ticket 3 sur 9'));
  assert.deepEqual((await ops('study.start')).at(-1), { subject: 'scanner muet' });
  await shot('savoir-etude');
  await page.evaluate(() => window.H.progress({ working: true, waits: 'busy', subject: 'scanner muet', stage: 'read', done: 3, total: 9 }));
  assert.ok((await text('.savoir-now')).includes('une question passe avant'), await text('.savoir-now'));
  await page.evaluate(() => window.H.progress({ working: false, failed: true }));
  assert.ok((await text('.savoir-now')).includes('s’est arrêtée sur une erreur'), 'Une étude qui échoue le dit.');
  await page.evaluate(() => window.H.progress({ working: true, failed: false, subject: 'scanner muet', stage: 'read', done: 3, total: 9 }));
  await press('Arrêter');
  await page.waitForFunction(() => document.querySelector('.savoir-now').textContent.includes('Aucune étude en cours.'));
  assert.equal((await ops('study.stop')).length, 1);
  await page.locator('#savoir-libre').check();
  await page.waitForFunction(() => document.querySelector('.savoir').textContent.includes('En attente : le poste est utilisé.'));

  await page.getByText('4 tickets', { exact: true }).first().waitFor({ state: 'attached' });
  await page.locator('.savoir-topics summary').first().click();
  await page.locator('.savoir-topics .savoir-proof summary', { hasText: '4 tickets' }).click();
  await page.getByRole('button', { name: '#251' }).click();
  assert.deepEqual((await ops('library.open')).at(-1), { key: 'essai:ticket:251' });
  await press('Retirer cette fiche');
  assert.deepEqual((await ops('study.review')).at(-1), { id: 'f0', verdict: 'wrong' });

  await page.setViewportSize({ width: 420, height: 900 });
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Rien ne dépasse sur une fenêtre étroite.');
  await shot('savoir-etroit');
  await page.evaluate(() => { window.H.view = { available: false, message: 'Pas de bibliothèque ici.' }; window.H.stop.abort(); });
  assert.equal(await page.evaluate(() => window.H.listeners['study.progress'].length), 0, 'La page quittée n’écoute plus.');
  assert.deepEqual(errors, []);
  await page.close();
};

if (require.main === module) (async () => {
  const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM || undefined });
  try { await module.exports(browser, process.env.GLPI_TEST_CAPTURES); console.log('La page « Savoir » : tous les contrôles sont réussis.'); }
  finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
