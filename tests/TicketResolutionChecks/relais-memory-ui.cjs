'use strict';
// The memory of the assistant on the page: cards, sentences above an answer, buttons under it, and Réglages › Assistant › Mémoire.
// The host is synthetic; what it must refuse is checked with the runtime.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const web = path.resolve(__dirname, '../../web');
const types = { '.js': 'text/javascript', '.css': 'text/css' };

module.exports = async function checkMemory(browser) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
  page.setDefaultTimeout(8000);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
  const styles = [...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => `<link rel="stylesheet" href="/${match[1]}">`).join('');
  await page.route('**/*', async route => {
    const url = new URL(route.request().url());
    if (url.origin !== 'https://memoire.test') return route.abort();
    if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">'
      + styles + '</head><body><main class="workspace"><div class="page-content"></div></main></body></html>' });
    if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
    return route.fulfill({ contentType: types[path.extname(url.pathname)], body: await fs.readFile(path.join(web, url.pathname)) });
  });
  await page.goto('https://memoire.test/');
  await page.evaluate(async () => {
    const at = '2026-03-02T09:30:00Z', H = window.H = { ops: [], navigations: [], items: [], pending: [], failSave: '', forgotten: false, live: false };
    const item = (id, kind, text, more = {}) => ({ id, kind, label: { consigne: 'Consigne', correction: 'Correction', vocabulaire: 'Vocabulaire' }[kind] || (more.works ? 'Solution qui a marché' : 'Solution qui n’a pas marché'),
      text, term: '', meaning: '', works: false, date: at, uses: 0, usedAt: null, source: '', author: 'camille', site: 'https://portail.exemple.test', published: false, ticket: '', versions: [], ...more });
    H.item = item;
    const source = (key, id, title) => ({ key, ticket: { id, url: '' }, title, section: 'Solution', readAt: at, solvedAt: at, chunkKey: key + '-1', contentHash: 'h', excerpt: 'Galet remplacé.', verifiedSolution: true, administrativeClosure: false, group: 0 });
    const written = { mode: 'written', mark: '', message: 'Remplacez le galet [1].', sources: [source('k7', '7', 'Imprimante bloquée'), source('k9', '9', 'Bourrage papier')],
      points: [{ sourceKey: 'k7', quote: 'Galet remplacé.', also: [] }, { sourceKey: 'k9', quote: 'Galet remplacé.', also: [] }], similar: [], suggestions: [], steps: [{ label: 'Lecture de 2 tickets.' }], stopReason: '', unverified: [],
      thread: { subject: 'imprimante', question: 'Imprimante bloquée', answer: 'Remplacez le galet.', cited: ['k7', 'k9'], said: ['k7', 'k9'], root: 'Imprimante bloquée' }, memory: [] };
    const memory = (message, memoryCard) => ({ mode: 'memory', conversationId: '', message, answer: message, memoryCard, sources: [], steps: [], hasMore: false });
    const answers = {
      'Imprimante bloquée': () => ({ ...written, memory: [{ id: 'm1', kind: 'consigne', text: 'Purger <b>depuis</b> Vega.', date: at }, { id: 'm9', kind: 'solution', text: 'Une solution notée « n’a pas marché » pour cette question est écartée.', date: at }] }),
      'toujours pareil': () => ({ ...written, points: [written.points[1]], sources: [written.sources[1]], thread: { ...written.thread, question: 'toujours pareil', cited: ['k9'], said: ['k7', 'k9'] } }),
      'salut': () => ({ mode: 'chat', message: 'Bonjour !', sources: [], suggestions: [], steps: [], stopReason: '', memory: [] }),
      'Conseil': () => ({ ...written, mode: 'advice', mark: 'Conseil général', message: 'Redémarrez.', sources: [], points: [], thread: { ...written.thread, cited: [], said: [] } }),
      'Retiens que Vega purge': () => memory('À confirmer avant d’être retenu.', { action: 'keep', token: 'jeton-1', kind: 'consigne', text: 'Vega purge', term: '', meaning: '', expiresAt: at }),
      'Chez nous bidule veut dire imprimante': () => memory('À confirmer avant d’être retenu.', { action: 'keep', token: 'jeton-2', kind: 'vocabulaire', text: '', term: 'bidule', meaning: 'imprimante', expiresAt: at }),
      'Retiens le mot de passe': () => memory('La mémoire ne garde aucun secret.', { action: 'refused' }),
      'Qu’as-tu retenu ?': () => memory('Un souvenir est retenu.', { action: 'list', total: 1, items: [item('m1', 'consigne', 'Purger <b>depuis</b> Vega.')], elsewhere: 'Un souvenir lié à un ticket se revoit dans Réglages › Assistant › Mémoire.' }),
      'Oublie Vega': () => memory('Ce souvenir correspond.', { action: 'forget', items: [item('m1', 'consigne', 'Purger <b>depuis</b> Vega.')] }),
      'Oublie Orion': () => memory('Aucun souvenir ne parle de « Orion ».', { action: 'none', elsewhere: '' }),
      'Oublie tout': () => memory('Tout effacer retire tous les souvenirs, définitivement.', { action: 'clear' })
    };
    H.backend = (op, args) => {
      if (op === 'relais.agent.status') return { available: H.live, canConnect: false, installation: 'https://portail.exemple.test/', profile: { active: 'tech' }, models: [], modelId: '' };
      if (op === 'library.relais.status') return { installations: ['https://portail.exemple.test/'], installed: true, model: 'Modèle fictif' };
      if (op === 'relais.warm') return null;
      if (op === 'library.relais.ask') { const answer = args.plain ? answers['toujours pareil'] : answers[args.question]; if (!answer) throw new Error('Question inattendue.'); return structuredClone(answer()); }
      if (op === 'library.relais.action.prepare') return { state: 'search', message: '' };
      if (op === 'relais.agent.ask') {
        if (H.account && args.question.includes('#43')) {
          const label = H.account + '-' + H.entity + '-' + (args.question.includes('VPN') ? 'IPSEC' : 'PAPIER');
          return { mode:'agent', conversationId:'conv-' + label, answer:label + ' [S1].', observedAt:at,
            sources:[{ key:'S1',label:'Ticket #43',ticketId:'43',text:label,url:'',verifiedSolution:true }],
            memory:[{id:'m43',kind:'consigne',text:'Rappel ' + label,date:at}], steps:[],hasMore:false,
            ticketDraft:{ title:'Proposition ' + label, description:label } };
        }
        // Nothing found by the search: the tickets it read are sources, and only one of them is a solution.
        if (args.question === 'La liste') return { mode: 'agent', conversationId: 'conv', answer: 'Voir [S1] et [S2].', observedAt: at, sources: [{ key: 'S1', label: 'Recherche GLPI', text: 'Trois tickets.', ticketId: '', url: '', verifiedSolution: false },
          { key: 'S2', label: 'Ticket #43', text: 'Câble changé.', ticketId: '43', url: '', verifiedSolution: true }], steps: [], hasMore: false, memory: [] };
        if (args.question === 'Le document') return { mode: 'agent', conversationId: 'conv', answer: 'Voir [S1] et [S2].', observedAt: at, sources: [{ key: 'S1', label: 'Document · guide.pdf', text: 'Purger le bac.', ticketId: '', url: '', verifiedSolution: false,
          document: { name: 'guide.pdf', location: 'page 2', excerpt: 'Purger le bac.' } }, { key: 'S2', label: 'Ticket #43', text: 'Câble changé.', ticketId: '43', url: '', verifiedSolution: true }], steps: [], hasMore: false, memory: [] };
        if (!args.plain && answers[args.question]?.().mode === 'memory') return { ...answers[args.question](), conversationId: args.conversationId };
        return { mode: 'written', conversationId: 'conv', answer: 'Essayez le câble [1].', observedAt: at, sources: [{ key: 'S1', label: 'Ticket #42', text: 'Câble changé.', ticketId: '42', url: '', verifiedSolution: true }],
          points: [{ sourceKey: 'S1', quote: 'Câble changé.', also: [] }], similar: [], unverified: [], steps: [], hasMore: false, memory: [{ id: 'm1', kind: 'correction', text: 'Le câble est rouge.', date: at }] };
      }
      if (op === 'relais.memory.save') { if (H.failSave) throw new Error(H.failSave); if (H.forgotten && !args.again) return { saved: false, forgotten: true, message: 'Ce souvenir a été oublié, sur demande.' }; H.pending = H.pending.filter(p => p.token !== args.token); return { saved: true, known: false, item: item('m2', args.kind, args.text) }; }
      if (op === 'relais.memory.feedback') return { saved: true, known: false, item: item('m3', 'solution', args.question, { works: args.works }) };
      if (op === 'relais.memory.dismiss') { H.pending = H.pending.filter(p => p.token !== args.token); return { dismissed: true }; }
      if (op === 'relais.memory.list') return structuredClone(H.state || { available: true, reason: '', damaged: false, items: H.items, pending: H.pending, total: H.items.length, unreadable: 0, limit: 500, locked: '' });
      if (op === 'relais.memory.correct') { if (H.forgotten && !args.again) return { saved: false, forgotten: true, message: 'Ce souvenir a été oublié, sur demande.' }; const old = H.items.find(i => i.id === args.id); H.items = H.items.map(i => i.id === args.id ? { ...i, text: args.text, versions: [{ id: 'v', text: old.text, date: old.date }] } : i); return { saved: true, item: H.items[0] }; }
      if (op === 'relais.memory.forget.preview') return { token: 'oubli', total: 2, all: false, expiresAt: at, items: [{ id: args.ids[0], label: 'Consigne', text: 'Purger <b>depuis</b> Vega.', date: at, current: true }, { id: 'v', label: 'Consigne', text: 'Ancien texte.', date: at, current: false }] };
      if (op === 'relais.memory.clear.preview') return { token: 'vide', total: 42, unreadable: 2, all: true, expiresAt: at, items: Array.from({ length: 30 }, (_, i) => ({ id: i ? 'x' + i : '', label: 'Consigne', text: 'Souvenir ' + i, date: at, current: true, pending: !i })) };
      if (op === 'relais.memory.forget') { if (H.failForget) throw new Error(H.failForget); H.items = args.token === 'vide' ? [] : H.items.filter(i => i.id !== 'm1'); return { forgotten: args.token === 'vide' ? 40 : 2 }; }
      if (op === 'relais.memory.export') return { saved: true, name: 'memoire.txt' };
      throw new Error('Opération inattendue : ' + op);
    };
    H.calls = op => H.ops.filter(entry => entry.op === op).map(entry => entry.args);
    H.api = { on: () => () => {}, async call(op, args = {}) { H.ops.push({ op, args: structuredClone(args) }); return H.backend(op, args); } };
    H.root = () => { const root = document.createElement('div'); root.className = 'page-content'; document.querySelector('.page-content').replaceWith(root); return root; };
    H.mount = async () => {
      H.unmount?.();
      const { renderRelais } = await import('/js/pages/relais.js'), controller = new AbortController();
      const state = { session: { revision: H.revision || 7, accountScope:H.account, entityScope:H.entity, profile: { active: 'tech' } } };
      await renderRelais({ root: H.root(), api: H.api, state, signal: controller.signal, navigate: (name, params = {}) => H.navigations.push({ name, params }) });
      H.unmount = () => { controller.abort(); H.unmount = null; };
    };
    await H.mount();
  });
  const input = page.locator('#assistant-input'), replies = page.locator('.assistant-msg.is-assistant');
  const ops = op => page.evaluate(name => H.calls(name), op), last = async op => (await ops(op)).at(-1);
  const focusedText = () => page.evaluate(() => document.activeElement?.textContent || '');
  async function ask(text) {
    const before = await replies.count();
    await input.fill(text); await input.press('Enter');
    await replies.nth(before).waitFor(); await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    return replies.nth(before);
  }

  // ----- Above and under an answer -----
  let reply = await ask('Imprimante bloquée');
  let asked = await last('library.relais.ask');
  assert.equal(asked.memory, true);
  assert.match(asked.conversationId, /^[\w-]{36}$/);
  // What was kept is folded under the answer, with its count.
  assert.equal(await reply.getByRole('complementary', { name: 'Mémoire' }).count(), 0);
  await reply.getByText('Rappels de mémoire · 2', { exact: true }).click();
  const notes = reply.getByRole('complementary', { name: 'Mémoire' });
  assert.deepEqual((await notes.locator('p').allInnerTexts()).map(text => text.replace(/\s+/g, ' ')), ['Consigne retenue le 2 mars 2026 · Purger <b>depuis</b> Vega. Voir la mémoire Écarter pour cette question',
    'Retour noté le 2 mars 2026 · Une solution notée « n’a pas marché » pour cette question est écartée. Voir la mémoire']);
  await notes.getByRole('button', { name: 'Voir la mémoire' }).first().click();
  assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { name: 'settings', params: { section: 'assistant', setting: 'assistant-memory' } });
  const row = reply.getByRole('group', { name: 'Mémoire', exact: true });
  assert.deepEqual(await row.getByRole('button').allTextContents(), ['Ça a marché', 'Ça n’a pas marché', 'Retenir…']);
  // Two sources: the one concerned is asked for, and nothing is noted before.
  await row.getByRole('button', { name: 'Ça a marché' }).click();
  const which = reply.getByLabel('Quelle source a marché ?');
  assert.deepEqual(await which.locator('option').allTextContents(), ['#7 · Imprimante bloquée', '#9 · Bourrage papier']);
  assert.equal((await ops('relais.memory.feedback')).length, 0);
  await which.selectOption({ index: 1 });
  await reply.getByRole('button', { name: 'Noter' }).click();
  await reply.getByText('Noté : #9 · Bourrage papier a marché pour cette question.').waitFor();
  assert.deepEqual(await last('relais.memory.feedback'), { source: 'cache', conversationId: asked.conversationId, installation: 'https://portail.exemple.test/', cited: ['k7', 'k9'], key: 'k9', chunkKey: 'k9-1', works: true,
    question: 'Imprimante bloquée', confirmed: true });
  assert.match(await focusedText(), /^Noté : /);
  // One source: noted at once, for the question its subject started with.
  reply = await ask('toujours pareil');
  await reply.getByRole('button', { name: 'Ça n’a pas marché' }).click();
  await reply.getByText('Noté : #9 · Bourrage papier n’a pas marché pour cette question.').waitFor();
  assert.deepEqual([(await last('relais.memory.feedback')).question, (await last('relais.memory.feedback')).works], ['Imprimante bloquée', false]);
  await reply.getByRole('button', { name: 'Retirer…' }).click();
  let dialog = page.getByRole('dialog', { name: 'Oublier ?' });
  await dialog.getByRole('button', { name: 'Annuler' }).click();
  assert.equal((await ops('relais.memory.forget')).length, 0);
  // « Retenir » writes one's own words, tied to a source unless refused. A refusal stays beside the button and keeps what was typed.
  await reply.getByRole('button', { name: 'Retenir…' }).click();
  const words = reply.getByLabel('Phrase à retenir');
  assert.equal(await words.evaluate(node => node === document.activeElement), true);
  assert.deepEqual(await reply.getByLabel('À propos de').locator('option').allTextContents(), ['Aucune source', '#9 · Bourrage papier']);
  await words.fill('Garder deux galets.');
  await page.evaluate(() => { H.failSave = 'À écrire autrement.'; });
  await reply.getByRole('button', { name: 'Retenir', exact: true }).click();
  await reply.getByRole('alert').getByText('À écrire autrement.').waitFor();
  assert.equal(await words.inputValue(), 'Garder deux galets.');
  await page.evaluate(() => { H.failSave = ''; });
  // A forgotten sentence is told to be one, and is only kept again by a second click, on a button that says so.
  await page.evaluate(() => { H.forgotten = true; });
  await reply.getByRole('button', { name: 'Retenir', exact: true }).click();
  await reply.getByText('Ce souvenir a été oublié, sur demande.').waitFor();
  assert.equal(await focusedText(), 'Ce souvenir a été oublié, sur demande.');
  assert.equal((await last('relais.memory.save')).again, undefined);
  await reply.getByRole('button', { name: 'Retenir de nouveau' }).click();
  await reply.getByText(/^Retenu\./).waitFor();
  assert.equal((await last('relais.memory.save')).again, true);
  await page.evaluate(() => { H.forgotten = false; });
  await reply.getByRole('button', { name: 'Retenir…' }).click();
  await words.fill('Garder deux galets.');
  await reply.getByRole('button', { name: 'Retenir', exact: true }).click();
  await reply.getByText(/^Retenu\./).waitFor();
  const { conversationId, installation, ...kept } = await last('relais.memory.save');
  assert.deepEqual(kept, { source: 'cache', kind: 'consigne', text: 'Garder deux galets.', term: '', meaning: '', key: 'k9', chunkKey: 'k9-1', answer: 'Remplacez le galet [1].', cited: ['k9'], confirmed: true });
  assert.equal(await reply.getByRole('alert').count(), 0);
  // Courtesy shows nothing of it; general advice has no source to tell of.
  reply = await ask('salut');
  assert.equal(await reply.getByRole('group', { name: 'Mémoire' }).count(), 0);
  reply = await ask('Conseil');
  assert.deepEqual(await reply.getByRole('group', { name: 'Mémoire', exact: true }).getByRole('button').allTextContents(), ['Retenir…']);
  // Off: asked without it, and nothing is offered.
  await page.evaluate(async () => (await import('/js/assistant-preferences.js')).savePreference('memory', 'off'));
  reply = await ask('toujours pareil');
  assert.equal((await last('library.relais.ask')).memory, false);
  assert.equal(await reply.getByRole('group', { name: 'Mémoire', exact: true }).count(), 0);
  await page.evaluate(async () => (await import('/js/assistant-preferences.js')).savePreference('memory', 'on'));

  // Explicitly rejected answers do not become durable memories without a click.
  reply = await ask('Imprimante bloquée');
  const beforeCorrection = (await ops('relais.memory.save')).length;
  const beforeSearch = (await ops('library.relais.ask')).length;
  await input.fill('C’est pas bon');
  await input.press('Enter');
  const repair = reply.getByRole('region', { name: 'Corriger cette réponse' });
  await repair.waitFor();
  assert.equal((await ops('library.relais.ask')).length, beforeSearch, 'Feedback alone asks for the correction');
  await repair.getByLabel('Motif').selectOption('source');
  await repair.getByLabel('Phrase à retenir').fill('Rechercher plutôt le blocage du bac manuel.');
  await repair.getByRole('button', { name: 'Relancer sans retenir' }).click();
  await page.waitForFunction(count => H.calls('library.relais.ask').length === count, beforeSearch + 1);
  assert.equal((await ops('relais.memory.save')).length, beforeCorrection);
  assert.match((await last('library.relais.ask')).question, /blocage du bac manuel/);
  assert.equal((await last('library.relais.ask')).learn, false);
  reply = await ask('Imprimante bloquée');
  await reply.getByRole('button', { name: 'Corriger cette réponse…' }).click();
  const nextRepair = reply.getByRole('region', { name: 'Corriger cette réponse' });
  await nextRepair.getByLabel('Phrase à retenir').fill('Rechercher plutôt le blocage du bac manuel.');
  await nextRepair.getByLabel('Contexte à reconnaître la prochaine fois').fill('Imprimante bourrage bac manuel');
  await nextRepair.getByRole('button', { name: 'Retenir et relancer' }).click();
  await reply.getByText('Correction retenue et recherche relancée.').waitFor();
  const manual = await last('relais.memory.save');
  assert.equal(manual.confirmed, true);
  assert.equal(manual.kind, 'correction');
  assert.equal(manual.context, 'Imprimante bourrage bac manuel');
  assert.equal(manual.key, undefined, 'No ticket globally rejected by this control');
  assert.equal((await ops('relais.memory.save')).length, beforeCorrection + 1);
  // An answer that is no longer the last one says so instead of doing nothing.
  reply = await ask('Imprimante bloquée');
  await reply.getByRole('button', { name: 'Corriger cette réponse…' }).click();
  const late = reply.getByRole('region', { name: 'Corriger cette réponse' });
  await late.getByLabel('Phrase à retenir').fill('Rechercher plutôt le blocage du bac manuel.');
  await ask('salut');
  const beforeLate = (await ops('library.relais.ask')).length;
  await late.getByRole('button', { name: 'Relancer sans retenir' }).click();
  await reply.getByText(/^Cette réponse ne peut plus être corrigée/).waitFor();
  assert.equal((await ops('library.relais.ask')).length, beforeLate);
  assert.equal(await late.getByLabel('Phrase à retenir').inputValue(), 'Rechercher plutôt le blocage du bac manuel.', 'What was typed stays');
  // A long correction is searched whole: the first question gives way to the limit of the kept tickets, never the correction nor its context.
  reply = await ask('Imprimante bloquée');
  await reply.getByRole('button', { name: 'Corriger cette réponse…' }).click();
  const longRepair = reply.getByRole('region', { name: 'Corriger cette réponse' });
  const longText = 'Chercher le blocage du bac manuel après un bourrage. '.repeat(7).trim().slice(0, 300), longContext = 'Imprimante avec bourrage du bac manuel '.repeat(5).trim().slice(0, 180);
  await longRepair.getByLabel('Phrase à retenir').fill(longText);
  await longRepair.getByLabel('Contexte à reconnaître la prochaine fois').fill(longContext);
  const beforeLong = (await ops('library.relais.ask')).length;
  await longRepair.getByRole('button', { name: 'Relancer sans retenir' }).click();
  await page.waitForFunction(count => H.calls('library.relais.ask').length === count, beforeLong + 1);
  const whole = (await last('library.relais.ask')).question;
  assert.ok(whole.length <= 600 && whole.includes(longText) && whole.includes(longContext.trim()), 'The correction and its context must reach the search whole: ' + whole.length + ' · ' + whole);

  // ----- Cards -----
  await ask('Imprimante bloquée');
  const thread = (await last('library.relais.ask')).thread;
  reply = await ask('Retiens que Vega purge');
  let card = reply.getByRole('region', { name: 'À retenir' });
  assert.deepEqual(await card.getByRole('button').allTextContents(), ['Retenir', 'Ne pas retenir']);
  await card.getByLabel('Type').selectOption('correction');
  await card.getByLabel('Phrase à retenir').fill('Vega purge la nuit');
  const before = (await ops('relais.memory.save')).length;
  await card.getByRole('button', { name: 'Retenir', exact: true }).click();
  await card.getByText(/^Retenu\./).waitFor();
  assert.equal((await ops('relais.memory.save')).length, before + 1);
  const confirmed = await last('relais.memory.save');
  assert.deepEqual([confirmed.token, confirmed.kind, confirmed.text, confirmed.confirmed, confirmed.answer], ['jeton-1', 'correction', 'Vega purge la nuit', true, 'Remplacez le galet.'], 'The last answer goes with it: a sentence copied from it is refused');
  assert.deepEqual(await card.getByRole('button').allTextContents(), ['Voir la mémoire'], 'A card answers once');
  assert.match(await focusedText(), /^Retenu\./, 'The button is gone: the keyboard goes on from what says the result');
  // A message taken for a word to the memory is asked as it is by one click, and answered as a question.
  reply = await ask('Retiens que Vega purge');
  await page.evaluate(() => { H.forgotten = true; });
  card = reply.getByRole('region', { name: 'À retenir' });
  await card.getByRole('button', { name: 'Retenir', exact: true }).click();
  await card.getByRole('button', { name: 'Retenir de nouveau' }).click();
  await card.getByText(/^Retenu\./).waitFor();
  assert.deepEqual([(await last('relais.memory.save')).token, (await last('relais.memory.save')).again], ['jeton-1', true]);
  await page.evaluate(() => { H.forgotten = false; });
  let count = await replies.count();
  await reply.getByRole('button', { name: 'Poser la question telle quelle' }).click();
  await replies.nth(count).waitFor(); await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
  assert.deepEqual([(await last('library.relais.ask')).question, (await last('library.relais.ask')).plain], ['Retiens que Vega purge', true]);
  await replies.nth(count).getByText('Remplacez le galet').waitFor();
  reply = await ask('Oublie Orion');
  assert.deepEqual([(await last('library.relais.ask')).plain, await reply.getByRole('button').allTextContents()], [undefined, ['Poser la question telle quelle']]);
  reply = await ask('Chez nous bidule veut dire imprimante');
  card = reply.getByRole('region', { name: 'À retenir' });
  assert.deepEqual([await card.getByLabel('Le mot').inputValue(), await card.getByLabel('Ce qu’il veut dire').inputValue(), await card.getByLabel('Phrase à retenir').isVisible()], ['bidule', 'imprimante', false]);
  await card.getByRole('button', { name: 'Ne pas retenir' }).click();
  await card.getByText('Non retenu.').waitFor();
  assert.deepEqual(await last('relais.memory.dismiss'), { token: 'jeton-2' });
  reply = await ask('Retiens le mot de passe');
  assert.equal(await reply.locator('.assistant-answer').innerText(), 'La mémoire ne garde aucun secret.');
  assert.deepEqual(await reply.getByRole('button').allTextContents(), ['Poser la question telle quelle']);
  // What speaks to the memory is no part of the exchange.
  await ask('salut');
  asked = await last('library.relais.ask');
  assert.equal(asked.previous.includes('Retiens le mot de passe'), false);
  assert.notEqual(asked.thread, null); assert.equal(thread.question, 'toujours pareil');
  reply = await ask('Qu’as-tu retenu ?');
  card = reply.getByRole('region', { name: 'Souvenirs' });
  assert.equal(await card.getByRole('listitem').locator('.assistant-memory-line').innerText().then(text => text.replace(/\s+/g, ' ')), 'Consigne Purger <b>depuis</b> Vega.');
  await reply.getByText('Un souvenir lié à un ticket se revoit dans Réglages › Assistant › Mémoire.').waitFor();
  // Forgotten in two steps: what leaves is shown, older versions included, and an error stays in the dialog.
  reply = await ask('Oublie Vega');
  card = reply.getByRole('region', { name: 'À oublier' });
  await card.getByRole('button', { name: 'Oublier : Purger <b>depuis</b> Vega.' }).click();
  dialog = page.getByRole('dialog', { name: 'Oublier ?' });
  assert.equal(await dialog.getByRole('listitem').count(), 2);
  await dialog.getByText('Retenu le 2 mars 2026 · ancienne version').waitFor();
  assert.equal((await ops('relais.memory.forget')).length, 0);
  await page.evaluate(() => { H.failForget = 'La mémoire a changé depuis cet aperçu.'; });
  await dialog.getByRole('button', { name: 'Oublier définitivement' }).click();
  await dialog.getByText('La mémoire a changé depuis cet aperçu.').waitFor();
  await page.evaluate(() => { H.failForget = ''; });
  await dialog.getByRole('button', { name: 'Oublier définitivement' }).click();
  await card.getByText('2 éléments oubliés.').waitFor();
  assert.deepEqual(await last('relais.memory.forget'), { token: 'oubli', confirmed: true });
  assert.equal(await card.getByRole('listitem').count(), 0);
  assert.equal(await focusedText(), '2 éléments oubliés.');
  reply = await ask('Oublie tout');
  await reply.getByRole('button', { name: 'Tout effacer…' }).click();
  dialog = page.getByRole('dialog', { name: 'Tout effacer ?' });
  await dialog.getByText('Tout ce qui suit sera effacé de ce poste : 42 éléments.').waitFor();
  await dialog.getByText('Et 10 autres éléments.').waitFor();
  assert.equal(await dialog.getByText('En attente de confirmation').count(), 1, 'What waits leaves with the rest, and is shown');
  await dialog.getByText('Dont 2 éléments illisibles').waitFor();
  await page.keyboard.press('Escape');
  assert.equal(await reply.getByRole('button', { name: 'Tout effacer…' }).count(), 1);

  // ----- Live -----
  await page.evaluate(async () => { H.live = true; await H.mount(); });
  await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'GLPI en direct' }).click();
  reply = await ask('Le câble');
  assert.equal((await last('relais.agent.ask')).memory, true);
  assert.equal((await last('library.relais.action.prepare')).memory, true);
  await reply.getByText(/^Rappels de mémoire · /).click();
  await reply.getByRole('complementary', { name: 'Mémoire' }).getByText('Correction retenue le 2 mars 2026 ·').waitFor();
  await reply.getByRole('button', { name: 'Ça a marché' }).click();
  await reply.getByText('Noté : Ticket #42 a marché pour cette question.').waitFor();
  assert.deepEqual(await last('relais.memory.feedback'), { source: 'live', conversationId: 'conv', installation: 'https://portail.exemple.test/', key: 'S1', chunkKey: '', works: true, question: 'Le câble', confirmed: true });
  reply = await ask('Retiens que Vega purge');
  await reply.getByRole('region', { name: 'À retenir' }).getByRole('button', { name: 'Retenir', exact: true }).click();
  await reply.getByText(/^Retenu\./).waitFor();
  assert.deepEqual([(await last('relais.memory.save')).source, (await last('relais.memory.save')).conversationId], ['live', 'conv']);
  count = await replies.count();
  await reply.getByRole('button', { name: 'Poser la question telle quelle' }).click();
  await replies.nth(count).waitFor(); await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
  assert.deepEqual([(await last('relais.agent.ask')).plain, (await last('library.relais.action.prepare')).plain], [true, true]);
  // What the search read is a source: only a solution may be told to have worked.
  reply = await ask('La liste');
  await reply.getByRole('button', { name: 'Ça n’a pas marché' }).click();
  await reply.getByText('Noté : Ticket #43 n’a pas marché pour cette question.').waitFor();
  assert.equal((await last('relais.memory.feedback')).key, 'S2');
  await reply.getByRole('button', { name: 'Retenir…' }).click();
  assert.deepEqual(await reply.getByLabel('À propos de').locator('option').allTextContents(), ['Aucune source', 'Recherche GLPI', 'Ticket #43']);
  // The host refuses a link to a document: it is not offered.
  reply = await ask('Le document');
  await reply.getByRole('button', { name: 'Retenir…' }).click();
  assert.deepEqual(await reply.getByLabel('À propos de').locator('option').allTextContents(), ['Aucune source', 'Ticket #43']);
  await reply.getByRole('button', { name: 'Annuler' }).click();
  await reply.getByRole('button', { name: 'Corriger cette réponse…' }).click();
  assert.deepEqual(await reply.getByLabel('Lier la correction à une source').locator('option').allTextContents(), ['Aucun lien', 'Ticket #43']);
  await reply.getByRole('button', { name: 'Annuler' }).click();
  // What was already tried opens the correction when it is told alone, and is a question when it asks something.
  const tried = 'J’ai déjà essayé de changer le câble, que faire maintenant ?';
  reply = await ask(tried);
  assert.equal((await last('relais.agent.ask')).question, tried);
  const beforeTold = (await ops('relais.agent.ask')).length;
  await input.fill('J’ai déjà essayé : changer le câble.'); await input.press('Enter');
  const told = reply.getByRole('region', { name: 'Corriger cette réponse' });
  await told.waitFor();
  assert.equal(await told.getByLabel('Phrase à retenir').inputValue(), 'changer le câble.');
  assert.equal(await input.inputValue(), '', 'What opened the correction leaves the field');
  assert.equal((await ops('relais.agent.ask')).length, beforeTold);
  await told.getByRole('button', { name: 'Annuler' }).click();
  await ask('Le câble');
  assert.equal((await last('relais.agent.ask')).conversationId, 'conv', 'The conversation goes on after a card');

  // The number is deliberately identical in every scope. The previous answer is still in the
  // detached thread when the new account/entity arrives, without a profile or revision change.
  const switchSpace = async (account, entity) => page.evaluate(async pair => {
    H.account = pair[0]; H.entity = pair[1]; await H.mount();
  }, [account,entity]);
  await switchSpace('ALPHA','NORD');
  await ask('Ticket #43 imprimante');
  const firstSpace = await last('relais.agent.ask');
  const vpn = await ask('Ticket #43 VPN');
  assert.match(await vpn.innerText(), /ALPHA-NORD-IPSEC/);
  assert.doesNotMatch(await vpn.innerText(), /PAPIER/);
  assert.equal((await last('relais.agent.ask')).conversationId,'conv-ALPHA-NORD-PAPIER');
  for (const [account,entity,forbidden] of [['BETA','NORD',/ALPHA-NORD/],['BETA','SUD',/ALPHA-NORD|BETA-NORD/]]) {
    await switchSpace(account,entity);
    assert.equal(await replies.count(),0);
    await ask('Ticket #43 VPN');
    const fresh = await last('relais.agent.ask');
    assert.equal(fresh.conversationId || '', '');
    assert.notEqual(fresh.historyConversationId,firstSpace.historyConversationId);
    await ask('Ticket #43 imprimante');
    assert.equal((await last('relais.agent.ask')).conversationId,'conv-' + account + '-' + entity + '-IPSEC');
    assert.doesNotMatch(await page.locator('.page-content').innerText(),forbidden);
    assert.doesNotMatch(JSON.stringify(await page.locator('.page-content input,.page-content textarea').evaluateAll(nodes=>nodes.map(n=>n.value))),forbidden);
  }

  // ----- Réglages › Assistant › Mémoire -----
  await page.evaluate(async () => {
    H.unmount();
    const { assistantMemoryPanel } = await import('/js/pages/assistant-memory.js');
    H.items = [H.item('m1', 'consigne', 'Purger <b>depuis</b> Vega.', { uses: 3, usedAt: '2026-03-04T08:00:00Z', source: 'Retenu sous le ticket #7', versions: [{ id: 'v', text: 'Ancien texte.', date: '2026-02-01T08:00:00Z' }] }),
      H.item('m4', 'vocabulaire', '« bidule » veut dire « imprimante »', { term: 'bidule', meaning: 'imprimante', published: true, author: '', site: '' }),
      H.item('m5', 'solution', 'Scanner éteint', { works: true, source: 'Ticket #12' }), ...Array.from({ length: 40 }, (_, i) => H.item('n' + i, 'consigne', 'Note numéro ' + i))];
    H.pending = [{ token: 'attente', kind: 'consigne', text: 'Phrase en attente', term: '', meaning: '' }];
    H.controller = new AbortController();
    const panel = assistantMemoryPanel({ api: H.api, signal: H.controller.signal });
    H.root().append(panel.element); await panel.load();
  });
  const panel = page.locator('.assistant-memory-settings'), list = panel.getByRole('list', { name: 'Souvenirs', exact: true }), items = list.locator(':scope > li');
  await panel.getByText('43 souvenirs.', { exact: true }).waitFor();
  assert.equal(await items.count(), 30);
  await panel.getByRole('button', { name: 'Afficher plus' }).click();
  assert.equal(await items.count(), 43);
  assert.equal((await items.first().locator('.assistant-meta').innerText()).trim(), 'Retenu le 2 mars 2026 par camille · Retenu sous le ticket #7 · https://portail.exemple.test · servi 3 fois, le 4 mars 2026 la dernière');
  assert.equal(await items.nth(1).getByText('Profil Utilisateur').count(), 1);
  assert.deepEqual(await items.nth(1).getByRole('button').allTextContents(), ['Oublier…'], 'The words of an end user are only forgotten here');
  await panel.getByLabel('Chercher').fill('imprimante BIDULE');
  assert.equal(await items.count(), 1);
  await panel.getByText('1 souvenir sur 43.', { exact: true }).waitFor();
  await panel.getByLabel('Chercher').fill('');
  await panel.getByLabel('Type').selectOption('solution');
  assert.deepEqual(await items.locator('.badge').allTextContents(), ['Solution qui a marché']);
  await panel.getByLabel('Type').selectOption('');
  await panel.getByRole('button', { name: 'Retenir : Phrase en attente', exact: true }).click();
  await panel.getByText('Retenu.', { exact: true }).waitFor();
  assert.deepEqual(await last('relais.memory.save'), { token: 'attente', kind: 'consigne', text: 'Phrase en attente', term: '', meaning: '', confirmed: true });
  assert.equal(await panel.getByRole('list', { name: 'Souvenirs à confirmer' }).count(), 0);
  // Corrected in a dialog: the new text, and the old one kept in its history.
  await panel.getByRole('button', { name: 'Corriger : Purger <b>depuis</b> Vega.' }).click();
  dialog = page.getByRole('dialog', { name: 'Corriger ce souvenir' });
  assert.equal(await dialog.getByLabel('Type').count(), 0, 'A correction keeps its kind');
  await dialog.getByLabel('Phrase à retenir').fill('Purger le soir.');
  await page.evaluate(() => { H.forgotten = true; });
  await dialog.getByRole('button', { name: 'Enregistrer' }).click();
  const again = page.getByRole('dialog', { name: 'Retenir de nouveau ?' });
  await again.getByText('Ce souvenir a été oublié, sur demande.').waitFor();
  await again.getByRole('button', { name: 'Annuler' }).click();
  assert.equal(await dialog.getByLabel('Phrase à retenir').inputValue(), 'Purger le soir.', 'Refused, nothing typed is lost');
  await dialog.getByRole('button', { name: 'Enregistrer' }).click();
  await again.getByRole('button', { name: 'Retenir de nouveau' }).click();
  await panel.getByText('Souvenir corrigé.', { exact: true }).waitFor();
  assert.deepEqual(await last('relais.memory.correct'), { id: 'm1', text: 'Purger le soir.', confirmed: true, again: true });
  await page.evaluate(() => { H.forgotten = false; });
  await items.first().getByText('1 version remplacée').click();
  await items.first().getByText('2 mars 2026 : Purger <b>depuis</b> Vega.').waitFor();
  await panel.getByRole('button', { name: 'Exporter…' }).click();
  await panel.getByText('Mémoire exportée dans memoire.txt. Ce fichier n’est pas chiffré.').waitFor();
  await panel.getByRole('button', { name: 'Oublier : Purger le soir.' }).click();
  await page.getByRole('dialog', { name: 'Oublier ?' }).getByRole('button', { name: 'Oublier définitivement' }).click();
  await panel.getByText('2 éléments oubliés.', { exact: true }).waitFor();
  assert.equal(await focusedText(), '2 éléments oubliés.');
  // No text runs out of a narrow window, in either theme, and every control has a name.
  for (const theme of ['light', 'dark', 'contrast']) {
    await page.evaluate(value => { document.documentElement.dataset.theme = value; }, theme);
    await page.setViewportSize({ width: 420, height: 800 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, theme);
    const contrast = await page.evaluate(() => {
      const of = color => { const context = document.createElement('canvas').getContext('2d', { willReadFrequently: true }); context.fillStyle = color; context.fillRect(0, 0, 1, 1); return [...context.getImageData(0, 0, 1, 1).data].slice(0, 3); };
      const light = rgb => rgb.map(v => v / 255).map(v => v <= .03928 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4).reduce((sum, v, i) => sum + v * [.2126, .7152, .0722][i], 0);
      const line = document.querySelector('.assistant-memory-list .assistant-meta span:last-child'), back = line.closest('li');
      const [a, b] = [light(of(getComputedStyle(line).color)), light(of(getComputedStyle(back).backgroundColor))].sort((x, y) => y - x);
      return (a + .05) / (b + .05);
    });
    assert.ok(contrast >= 4.5, theme + ' : contraste ' + contrast.toFixed(2));
  }
  await page.setViewportSize({ width: 1280, height: 800 });
  assert.equal(await page.evaluate(() => [...document.querySelectorAll('.assistant-memory-settings button, .assistant-memory-settings input, .assistant-memory-settings select')]
    .filter(node => !(node.getAttribute('aria-label') || node.textContent.trim() || node.labels?.length)).length), 0);
  await panel.getByRole('button', { name: 'Tout effacer…' }).click();
  await page.getByRole('dialog', { name: 'Tout effacer ?' }).getByRole('button', { name: 'Tout effacer', exact: true }).click();
  await panel.getByText('La mémoire est vide.', { exact: true }).waitFor();
  await panel.getByText('Aucun souvenir.', { exact: true }).waitFor();
  assert.equal(await panel.getByRole('button', { name: 'Exporter…' }).isDisabled() && await panel.getByRole('button', { name: 'Tout effacer…' }).isDisabled(), true);
  // What another account sealed says so, and can be taken away; so can what only waits.
  for (const [state, text] of [[{ locked: 'La mémoire de ce poste a été chiffrée par un autre compte Windows.' }, 'La mémoire de ce poste a été chiffrée par un autre compte Windows.'],
    [{ pending: [{ token: 'seul', kind: 'consigne', text: 'Phrase seule', term: '', meaning: '' }] }, 'À confirmer']]) {
    await page.evaluate(async state => {
      H.state = { available: true, damaged: false, reason: '', items: [], pending: [], total: 0, unreadable: 0, limit: 500, locked: '', ...state };
      const { assistantMemoryPanel } = await import('/js/pages/assistant-memory.js');
      const panel = assistantMemoryPanel({ api: H.api, signal: H.controller.signal });
      H.root().append(panel.element); await panel.load();
    }, state);
    await panel.getByText(text, { exact: true }).waitFor();
    assert.equal(await panel.getByRole('button', { name: 'Tout effacer…' }).isEnabled(), true);
  }
  // A file that cannot be read says so, and can still be taken away.
  await page.evaluate(async () => {
    H.state = { available: false, damaged: true, reason: 'Le fichier de la mémoire ne peut pas être lu.', items: [], pending: [], total: 0, unreadable: 0, limit: 500 };
    const { assistantMemoryPanel } = await import('/js/pages/assistant-memory.js');
    const panel = assistantMemoryPanel({ api: H.api, signal: H.controller.signal });
    H.root().append(panel.element); await panel.load();
  });
  await panel.getByText('Le fichier de la mémoire ne peut pas être lu.', { exact: true }).waitFor();
  assert.equal(await panel.getByRole('button', { name: 'Tout effacer…' }).isEnabled(), true);
  assert.equal(await page.locator('b').count(), 0, 'What was typed is text');
  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Mémoire de l’assistant · rappel au-dessus de la réponse, retours, retenir, cartes, oubli en deux temps, direct, écran des réglages, thèmes et clavier.');
};
if (require.main === module) (async () => {
  const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try { await module.exports(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
