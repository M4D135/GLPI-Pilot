'use strict';
// The Assistant page and its section of Réglages, mounted from the production modules and style sheets.
// Every reply is synthetic: no GLPI data, no host, no model.
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');
const types = { '.js': 'text/javascript', '.css': 'text/css' };
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
    page.setDefaultTimeout(8000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    // The style sheets of index.html, in its order, around the page container of the shell.
    const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
    const styles = [...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => `<link rel="stylesheet" href="/${match[1]}">`).join('');
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'https://relais.test') return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">'
        + styles + '</head><body><main class="workspace"><div class="page-content"></div></main></body></html>' });
      if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
      return route.fulfill({ contentType: types[path.extname(url.pathname)], body: await fs.readFile(path.join(web, url.pathname)) });
    });
    await page.goto('https://relais.test/');
    await page.evaluate(() => {
      const H = window.H = { ops: [], navigations: [], listeners: new Map(), unmount: null, state: null };
      H.calls = op => H.ops.filter(item => item.op === op).map(item => item.args);
      H.emit = (name, data) => { for (const fn of [...(H.listeners.get(name) || [])]) fn(data); };
      H.api = backend => ({
        on(name, fn) { if (!H.listeners.has(name)) H.listeners.set(name, new Set()); H.listeners.get(name).add(fn); return () => H.listeners.get(name).delete(fn); },
        async call(op, args = {}, options = {}) { H.ops.push({ op, args }); return backend(op, args, options); }
      });
      // An operation that stays open until its signal aborts, as the bridge does for a cancelled call.
      H.hold = signal => new Promise((_, reject) => signal?.addEventListener('abort', () => reject(new DOMException('Interrompu', 'AbortError')), { once: true }));
      H.root = () => { const root = document.createElement('div'); root.className = 'page-content'; document.querySelector('.page-content').replaceWith(root); return root; };
      // The shell aborts the signal of a page when another page opens; the page module keeps the conversation.
      H.mount = async (backend, session = {}) => {
        H.unmount?.();
        const { renderRelais } = await import('/js/pages/relais.js');
        const root = H.root(), controller = new AbortController();
        H.state = { session: { revision: 1, ...session } };
        const cleanup = await renderRelais({ root, api: H.api(backend), state: H.state, signal: controller.signal,
          navigate: (page, params = {}) => H.navigations.push({ page, params }) });
        H.unmount = () => { controller.abort(); cleanup?.(); H.unmount = null; };
      };
    });
    const ops = op => page.evaluate(name => H.calls(name), op);
    const last = async op => (await ops(op)).at(-1);
    const input = page.getByLabel('Question à l’assistant', { exact: true });
    const sendButton = page.locator('.assistant-send');
    const replies = page.locator('.assistant-msg.is-assistant');
    const settled = () => page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    // Typed and sent with Enter, as an operator does. Returns the reply once it has settled.
    async function ask(text, field = input) {
      const previous = await page.evaluateHandle(() => [...document.querySelectorAll('.assistant-msg.is-assistant')].at(-1) || null);
      await field.fill(text); await field.press('Enter');
      await page.waitForFunction(old => { const latest = [...document.querySelectorAll('.assistant-msg.is-assistant')].at(-1); return latest && latest !== old; }, previous);
      await previous.dispose(); await settled();
      return replies.nth((await replies.count()) - 1);
    }
    async function noStarterQuestions() {
      assert.equal(await page.locator('.assistant-empty .assistant-suggestions, .assistant-empty .assistant-chip, [aria-label="Exemples de questions"]').count(), 0);
    }
    async function freshConversation() {
      await page.locator('.assistant-bar').getByRole('button', { name: 'Nouvelle conversation' }).click();
      assert.equal(await page.locator('.assistant-items > *').count(), 0);
      await noStarterQuestions();
    }

    // ----- A page of the main navigation, not a window -----
    const wiring = await page.evaluate(async () => {
      const { pages } = await import('/js/pages/relais.js');
      const { navigationSpaces, navigationTarget } = await import('/js/navigation.js');
      return { pages: pages.map(item => [item.id, item.title, item.group]), space: navigationSpaces.find(item => item.id === 'relais')?.label,
        target: navigationTarget('data', { panel: 'relais', from: 'tickets' }) };
    });
    assert.deepEqual(wiring, { pages: [['relais', 'Atelier', 'Espaces']], space: 'Atelier', target: { id: 'assistant', params: { from: 'tickets' } } });

    // ----- Offline: tickets kept on this workstation -----
    const ALONE = 'Je n’ai trouvé aucun ticket résolu sur ce sujet. Conseil général du modèle, à vérifier :';
    // Same live fixtures and assertions as the full suite, without any preceding preference or model changes.
    if (process.argv.includes('--draft-only')) {
      await page.evaluate(setupLive, [ALONE, true]);
      await page.evaluate(() => H.mount(H.live));
      await input.waitFor();
      await noStarterQuestions();
      await checkDrafts();
      await page.evaluate(() => H.mount(H.live, { profile: { active: 'user' } }));
      const restricted = await ask('Observations seules', page.getByLabel('Décrire le problème', { exact: true }));
      assert.equal((await last('relais.agent.ask')).audience, 'user');
      assert.equal(await restricted.locator('.assistant-leads, .assistant-source, .assistant-receipt').count(), 0);
      assert.doesNotMatch(await restricted.textContent(), /Observation confidentielle|Sujet nominatif|Ticket #49/);
      // Without a draft, the User still sees the published FAQ articles found, and nothing else the reply may carry.
      const faq = await ask('FAQ sans rédaction', page.getByLabel('Décrire le problème', { exact: true }));
      assert.deepEqual(await faq.locator('.assistant-source-title').allTextContents(), ['FAQ GLPI · Imprimante USB inactive']);
      assert.match(await faq.textContent(), /Articles de la FAQ trouvés[\s\S]*Rebranchez le câble USB\./);
      assert.doesNotMatch(await faq.textContent(), /Solution réservée|Article non vérifié|Document interne/);
      assert.equal(await faq.getByRole('button', { name: 'Relancer la recherche et la rédaction' }).count(), 1);
      assert.deepEqual(errors, []);
      console.log('PASS Assistant · observations vérifiées après échec de synthèse, droits, confidentialité et brouillon GLPI.');
      return;
    }
    const SHEET_ALONE = 'Aucun ticket résolu ne correspond exactement ; d’après une fiche générale :';
    // The application keeps a double sign with the word before it in what it says itself.
    const spaced = text => text.replace(/ (?=[:;?!])/g, '\u00a0');
    // What the host says of an answer for the question that follows: the page keeps it and sends it back, as it is.
    const printerThread = { subject: '', question: 'Imprimante bloquée', answer: 'Deux solutions documentées.', cited: ['k7', 'k9'], said: ['k7', 'k9'] };
    const writtenThread = { subject: 'Imprimante, traits noirs (galet)', question: 'traits noirs', answer: 'Le galet bleu était usé.', cited: ['k7', 'k9', 'fiche:3'], said: ['k7', 'k9', 'fiche:3'] };
    const againThread = { subject: 'Imprimante, traits noirs qui persistent', question: 'Ça n’a pas suffi.', answer: 'Réinstallez le pilote.', cited: ['k9'], said: ['k7', 'k9', 'fiche:3'] };
    const vagueThread = { subject: '', question: 'problème de vpn', answer: 'Lequel est concerné ?', cited: [], said: [] };
    await page.evaluate(([ALONE, SHEET_ALONE, printerThread, writtenThread, againThread, vagueThread]) => {
      const at = '2026-03-02T09:30:00Z';
      const source = (key, id, title, excerpt) => ({ key, ticket: { id, url: '' }, title, section: 'Solution', verifiedSolution: true, readAt: at, solvedAt: at,
        chunkKey: key + '-1', contentHash: 'h-' + key, excerpt, group: 0 });
      const steps = [{ label: 'Recherche plein texte dans les tickets résolus ou clos : 4 tickets candidats.' }, { label: 'Lecture complète de 4 tickets.' }];
      const printer = { mode: 'sources', message: '2 solutions documentées, tirées de 3 tickets résolus.', thread: printerThread,
        sources: [source('k7', '7', '<b>Imprimante</b> bloquée', 'Diagnostic : galet bleu remplacé puis test d’impression réussi.'),
          source('k8', '8', 'Imprimante du deuxième étage', 'Galet bleu remplacé puis test d’impression réussi.'),
          { ...source('k9', '9', 'Bourrage papier', 'Pilote réinstallé depuis le portail logiciel.'), solvedAt: null, readAt: null }],
        points: [{ sourceKey: 'k7', quote: 'galet bleu remplacé puis test d’impression réussi', also: ['k8'] },
          { sourceKey: 'k9', quote: 'Pilote réinstallé depuis le portail logiciel.', also: [] }],
        similar: [{ key: 'k10', ticket: { id: '10', url: '' }, title: 'Imprimante lente', date: at }], similarCount: 1, suggestions: [],
        steps, stopReason: 'Réponse appuyée sur 2 solutions documentées.' };
      // What the model writes: [n] names the n-th point, a ticket or a sheet of the application.
      const sheet = { title: 'Nettoyer une <b>imprimante</b> laser', text: 'Éteignez l’imprimante, laissez-la refroidir, puis essuyez le rouleau avec un chiffon sec.' };
      const written = { mode: 'written', mark: '', suggestions: [], similar: [], similarCount: 0, stopReason: '', unverified: ['C:\\Outils\\nettoyage.exe', 'Outils > Entretien'],
        message: 'Le galet bleu était usé [1].\n1. Ouvrez le capot <i>avant</i>.\n2. Remplacez le galet [1][2].\nLancez ensuite C:\\Outils\\nettoyage.exe ou Outils > Entretien, puis essuyez le rouleau [3].',
        sources: printer.sources, points: [printer.points[0], printer.points[1], { sourceKey: 'fiche:3', quote: '', also: [], sheet }], thread: writtenThread,
        steps: [{ label: 'Recherche « traits noirs » : 12 tickets résolus par les mots et par le sens.' }, { label: 'Réponse écrite en 4,2 s.' }] };
      const advice = { mode: 'advice', mark: ALONE, message: 'Vérifiez que la webcam est autorisée dans les paramètres de confidentialité, puis rebranchez-la.', sources: [], points: [], thread: { ...vagueThread, question: 'ma webcam ne marche plus' },
        similar: [{ key: 'k10', ticket: { id: '10', url: '' }, title: 'Webcam <b>noire</b>', date: at }], similarCount: 1, steps: [{ label: 'Lecture de 3 tickets résolus et de 1 fiche intégrée.' }], stopReason: '' };
      const vpn = { mode: 'sources', message: 'Une solution documentée, tirée de 1 ticket résolu.', sources: [source('k20', '20', 'Accès distant refusé', 'Certificat du poste renouvelé.')],
        points: [{ sourceKey: 'k20', quote: 'Certificat du poste renouvelé.', also: [] }], similar: [], similarCount: 0, suggestions: [], steps, stopReason: 'Réponse appuyée sur 1 solution documentée.' };
      const answers = {
        'Imprimante bloquée': printer,
        'traits noirs': args => new Promise(resolve => {
          const text = value => H.emit('relais.answer.text', { requestId: args.requestId, text: value });
          H.emit('relais.agent.progress', { requestId: args.requestId, label: 'J’écris' });
          H.emit('relais.answer.text', { requestId: 'autre', text: 'AUTRE TEXTE' });
          text('Un autre début'); text(''); text('Le galet bleu était usé [1].\n1. Ouvrez le capot <i>av');
          H.release = () => resolve(structuredClone(written));
        }),
        // Passages found before a model that writes: shown as they are, then replaced by the answer.
        'passages trouvés': (args, signal) => Promise.race([H.hold(signal), new Promise(resolve => {
          const passages = 'La fiche générale « Accès distant » dit [1] :\n1. Renouvelez le certificat du poste.\n\nDites-moi si cela ne suffit pas.';
          const text = value => H.emit('relais.answer.text', { requestId: args.requestId, text: value });
          H.drop = () => text('');
          H.again = () => H.emit('relais.answer.early', { requestId: args.requestId, text: passages, quoted: true });
          H.count = () => H.emit('relais.answer.early', { requestId: args.requestId, text: 'Première recherche GLPI · 3 résultats.' });
          H.emit('relais.answer.early', { requestId: 'autre', text: 'AUTRE PASSAGE', quoted: true });
          H.emit('relais.agent.progress', { requestId: args.requestId, label: 'J’écris' });
          H.emit('relais.answer.early', { requestId: args.requestId, text: passages, quoted: true });
          H.release = () => resolve(structuredClone(vpn));
        })]),
        'Ça n’a pas suffi.': { ...written, message: 'Réinstallez le pilote [1].', points: [printer.points[1]], unverified: [], thread: againThread },
        'ma webcam ne marche plus': advice,
        'webcam bloquée': { ...advice, mark: '', message: 'J’ai trouvé des tickets proches.', similar: [{ ...advice.similar[0],
          passages: [{ section: 'Description du ticket', texte: 'La webcam reste <i>figée</i>.' }] }] },
        'et le ticket 12': { ...advice, mark: '', named: true, message: 'Au relevé du 02/03/2026, le ticket #12 n’est pas résolu : il est « En attente ».', similar: [{ key: 'k12', ticket: { id: '12', url: '' }, title: 'Scanner arrêté', date: at }] },
        'vider un cache': { ...written, mark: SHEET_ALONE, message: 'Essuyez le rouleau ; attendez [1].', sources: [], points: [written.points[2]], unverified: [] },
        'borne en erreur': { ...advice, mark: '', message: 'Je préfère ne pas inventer. Notez l’heure ; donnez un autre mot.', similar: [], similarCount: 0 },
        'sans modèle': { ...printer, sheet },
        'problème de vpn': { mode: 'clarify', message: 'La question recouvre plusieurs sujets (5 tickets). Lequel est concerné ?', sources: [], thread: vagueThread,
          suggestions: [{ label: 'Accès distant · 3 tickets', question: 'Accès distant', broad: false }, { label: 'Messagerie · 2 tickets', question: 'Messagerie', broad: false },
            { label: 'Toutes les solutions', question: 'problème de vpn', broad: true }], steps, stopReason: 'Question à préciser.' },
        'Accès distant': vpn, 'scanner': vpn,
        'tickets de clavier': { mode: 'incidents', message: 'Voici les tickets retrouvés.', sources: [], points: [], steps,
          similar: [{ key: 'k9', ticket: { id: '9', url: '' }, title: 'Clavier', date: at, state: 'En attente', observed: '2026-03-04T10:00:00Z',
            passages: [{ section: 'Description du ticket', texte: 'Le clavier se déconnecte.' }, { section: 'Suivi du 02/03/2026', texte: 'Essai <b>prévu</b> demain.' }] }] },
        'scanner réseau': { mode: 'undocumented', message: 'Aucune solution documentée : 7 tickets en parlent sans expliquer la résolution.', sources: [],
          similar: [11, 12, 13].map(id => ({ key: 'k' + id, ticket: { id: String(id), url: '' }, title: 'Scanner hors ligne ' + id, date: at })), similarCount: 7,
          suggestions: [{ label: 'Solutions documentées pour « scanner » · 2 tickets', question: 'scanner', broad: true }], steps, stopReason: 'Aucune solution documentée.' },
        'panne': { mode: 'empty', message: 'Précisez le symptôme, le logiciel ou le code d’erreur.', sources: [], stopReason: 'Question sans terme distinctif.' },
        // Courtesy and a message naming nothing read no ticket.
        'salut': { mode: 'chat', talk: 'salutation', mark: '', thread: null, message: 'Bonjour ! Dites-moi ce qui vous arrive, je cherche avec vous.',
          sources: [], suggestions: [], steps: [{ label: 'Message de conversation : les tickets ne sont pas consultés.' }], stopReason: '' },
        'ça ne marche pas': { mode: 'describe', talk: 'describe', mark: '', sources: [], stopReason: 'Description du problème demandée.',
          message: 'Décrivez le problème pour que je cherche une solution : l’appareil ou le logiciel concerné, le message affiché, depuis quand.',
          suggestions: [{ label: 'Accès distant · 3 tickets', question: 'Accès distant' }, { label: 'Imprimantes · 2 tickets', question: 'Imprimantes' }],
          steps: [{ label: 'Message sans appareil, logiciel ni symptôme précis : les tickets ne sont pas consultés.' }] },
        'ma webcam': { mode: 'empty', sources: [], stopReason: 'Aucun ticket correspondant.', suggestions: [],
          message: 'Aucun ticket résolu ou clos des fiches conservées ne correspond à « webcam ». Précisez l’appareil ou le logiciel, le message affiché ou le code d’erreur.',
          steps: [{ label: 'Recherche plein texte de « webcam » dans les tickets résolus ou clos : 1 ticket candidat.' }] }
      };
      H.installations = [];
      H.offline = (op, args, { signal } = {}) => {
        if (op === 'relais.agent.status') return { available: false, canConnect: true, installation: 'https://glpi.exemple.test/', profile: { active: 'tech' }, models: [], modelId: '' };
        if (op === 'library.relais.status') return { installations: H.installations, installed: true, model: 'Qwen fictif' };
        if (op === 'relais.warm') throw new Error('Le modèle est occupé.');
        if (op === 'assistant.picture.read') return { text: H.words };
        if (op === 'library.relais.ask') {
          if (args.question === 'attente') {
            H.emit('relais.agent.progress', { requestId: 'autre', label: 'AUTRE DEMANDE' });
            H.emit('relais.agent.progress', { requestId: args.requestId, label: 'Je cherche' });
            H.emit('relais.answer.text', { requestId: args.requestId, text: 'Un début de réponse' });
            H.waiting = { signal, requestId: args.requestId };
            return Promise.race([H.hold(signal), new Promise(resolve => {
              H.finishWaiting = () => resolve(structuredClone(answers['Imprimante bloquée']));
            })]);
          }
          if (args.question === 'panne' && H.failOnce) { H.failOnce = false; throw new Error('La bibliothèque est occupée.'); }
          const answer = answers[args.question];
          if (!answer) throw new Error('Question inattendue.');
          return typeof answer === 'function' ? answer(args, signal) : structuredClone(answer);
        }
        if (op === 'library.open') return {};
        if (op === 'library.ticket') throw new Error('Fiche synthétique absente.');
        throw new Error('Opération inattendue : ' + op);
      };
    }, [ALONE, SHEET_ALONE, printerThread, writtenThread, againThread, vagueThread]);
    await page.evaluate(() => H.mount(H.offline));
    await noStarterQuestions();
    // The page asks the host to read in advance what never changes. A refusal shows nothing.
    assert.deepEqual(await last('relais.warm'), { useModel: true, memory: true, rerank: true, reasoning: 'balanced', thinking: 'auto', temperature: null });
    // The engine may have left the memory since: it is asked back once, at the first word of the next question.
    const warmed = (await ops('relais.warm')).length;
    await input.fill('L'); assert.equal((await ops('relais.warm')).length, warmed);
    await page.evaluate(() => { H.now = Date.now; const now = Date.now.bind(Date); Date.now = () => now() + 300000; });
    await input.fill('Le'); await input.fill('Le badge'); assert.equal((await ops('relais.warm')).length, warmed + 1);
    await page.evaluate(() => { Date.now = H.now; }); await input.fill('');
    // Conversation and memory remain available locally without tickets or a GLPI session.
    assert.equal(await page.locator('.assistant-state').innerText(), 'Conversation et mémoire de ce poste');
    assert.equal(await input.isEnabled(), true);
    assert.equal(await page.getByRole('button', { name: 'Se connecter à GLPI' }).count(), 0);
    await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'GLPI en direct' }).click();
    await page.getByRole('button', { name: 'Se connecter à GLPI' }).waitFor();
    await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'Hors connexion' }).click();
    assert.equal(await input.isEnabled(), true);
    await page.evaluate(() => { H.installations = ['https://portail-a.exemple.test/', 'https://portail-b.exemple.test/']; return H.mount(H.offline); });
    const switcher = page.getByRole('group', { name: 'Source des réponses' });
    assert.deepEqual(await switcher.getByRole('button').evaluateAll(nodes => nodes.map(node => [node.textContent, node.getAttribute('aria-pressed')])),
      [['GLPI en direct', 'false'], ['Hors connexion', 'true']]);
    assert.equal(await page.locator('.assistant-state').innerText(), 'Fiches de portail-a.exemple.test');
    assert.equal(await page.locator('.assistant-model-link .assistant-component-state').textContent(), 'Qwen fictif');
    await page.getByRole('heading', { name: 'Poser une question', exact: true }).waitFor();
    await noStarterQuestions();
    assert.equal(await page.evaluate(() => document.activeElement?.id), 'assistant-input');
    // A refresh of the header keeps the source chosen on the page, even before the first question, and leaves the focus
    // on the control that had it, both on the gate and on the empty conversation.
    async function refreshKeepsFocus(event, control, mark) {
      await control.focus(); await control.evaluate((node, value) => { node.dataset.mark = value; }, mark);
      const reads = (await ops('library.relais.status')).length;
      await page.evaluate(name => H.emit(name, {}), event);
      await page.waitForFunction(count => H.calls('library.relais.status').length > count, reads);
      await page.evaluate(() => new Promise(requestAnimationFrame));
      assert.equal(await page.evaluate(() => document.activeElement?.dataset.mark), mark, 'Focus lost on refresh: ' + mark);
    }
    await switcher.getByRole('button', { name: 'GLPI en direct' }).click();
    await refreshKeepsFocus('session.changed', page.getByRole('button', { name: 'Se connecter à GLPI' }), 'gate');
    assert.equal(await switcher.getByRole('button', { name: 'GLPI en direct' }).getAttribute('aria-pressed'), 'true');
    await switcher.getByRole('button', { name: 'Hors connexion' }).click();
    await page.getByRole('heading', { name: 'Poser une question', exact: true }).waitFor();
    await refreshKeepsFocus('library.changed', input, 'intro');
    await noStarterQuestions();
    // A question over the limit is refused aloud; typing again brings the keyboard hint back, which no other key rewrites.
    const hintLine = page.locator('#assistant-hint');
    assert.equal(await hintLine.getAttribute('aria-live'), 'polite');
    await input.evaluate(node => { node.value = 'a'.repeat(601); });
    await input.press('Enter');
    assert.equal(await hintLine.innerText(), 'La question dépasse 600 caractères.');
    await input.fill('');
    assert.match(await hintLine.innerText(), /^Entrée envoyer/i);
    await hintLine.evaluate(node => { node.firstElementChild.dataset.mark = 'hint'; });
    await input.press('a'); await input.press('b');
    assert.equal(await hintLine.evaluate(node => node.firstElementChild?.dataset.mark), 'hint');
    await input.fill('');
    // A capture pasted here comes as text too, within what this source accepts.
    for (const [read, kept, said] of [['Erreur 0x80070035', 'Erreur 0x80070035', /^Texte lu dans l’image, sur ce poste\. Relisez-le/], ['mot '.repeat(160).trim(), '', /^Cette image contient trop de texte \(639 caractères\)/]]) {
      await page.evaluate(async words => {
        H.words = words;
        const data = new DataTransfer(), canvas = Object.assign(document.createElement('canvas'), { width: 300, height: 90 }); canvas.getContext('2d').fillRect(2, 2, 10, 10);
        data.items.add(new File([await new Promise(done => canvas.toBlob(done))], 'image.png', { type: 'image/png' }));
        document.querySelector('#assistant-input').dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
      }, read);
      await page.waitForFunction(() => /^(?:Texte lu|Cette image)/.test(document.querySelector('#assistant-hint').textContent));
      assert.match(await hintLine.innerText(), said); assert.equal(await input.inputValue(), kept);
      await input.press('End'); await input.press('a'); await input.fill(''); assert.match(await hintLine.innerText(), /^Entrée envoyer/i);
    }
    // Shift+Enter adds a line; Enter sends and empties the field.
    await input.fill('Imprimante'); await input.press('Shift+Enter');
    assert.equal(await input.inputValue(), 'Imprimante\n');
    assert.equal((await ops('library.relais.ask')).length, 0);
    let reply = await ask('Imprimante bloquée');
    assert.equal(await input.inputValue(), '');
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Imprimante bloquée');
    const asked = await last('library.relais.ask');
    assert.match(asked.requestId, /^[\w-]{36}$/);
    assert.match(asked.conversationId, /^[\w-]{36}$/);
    assert.equal(asked.historyConversationId, asked.conversationId);
    assert.deepEqual({ ...asked, conversationId: '', historyConversationId: '', requestId: '' }, { installation: 'https://portail-a.exemple.test/', question: 'Imprimante bloquée', previous: '', thread: null,
      useModel: true, sheets: true, broad: false, memory: true, learn: true, history: true, documents: true, rerank: true, conversationId: '', historyConversationId: '', requestId: '', reasoning: 'balanced', thinking: 'auto', temperature: null });
    assert.equal(await page.getByRole('dialog').count(), 0, 'The conversation stays in the page');
    // The documented solutions quoted word for word, then their tickets.
    assert.equal(await reply.locator('.assistant-lead').innerText(), '2 solutions documentées, tirées de 3 tickets résolus.');
    const points = reply.getByRole('list', { name: 'Solutions documentées' }).locator(':scope > li');
    assert.equal(await points.count(), 2);
    assert.equal(await points.first().locator('q').innerText(), 'galet bleu remplacé puis test d’impression réussi');
    assert.equal(await points.first().locator('.assistant-point-from').innerText(), '#7 · <b>Imprimante</b> bloquée · même solution dans 1 autre ticket');
    const cards = reply.locator('article.assistant-source');
    assert.equal(await reply.getByRole('heading', { name: 'Sources · 2' }).count(), 1);
    assert.deepEqual(await cards.evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label'))), ['Source 1 · ticket 7', 'Source 2 · ticket 9']);
    assert.equal(await cards.first().locator('.assistant-source-title').innerText(), '#7 · <b>Imprimante</b> bloquée');
    assert.deepEqual(await cards.first().locator('.assistant-meta > span').allTextContents(), ['Solution documentée', 'Fiche conservée · 2 mars 2026']);
    assert.deepEqual(await cards.last().locator('.assistant-meta > span').allTextContents(), ['Solution documentée', 'Fiche conservée']);
    assert.equal(await cards.first().locator('mark').innerText(), 'galet bleu remplacé puis test d’impression réussi');
    assert.equal(await cards.first().locator('.assistant-source-also').innerText(), 'Même solution · #8');
    await points.nth(1).getByRole('button', { name: 'Source 2' }).click();
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Source 2 · ticket 9');
    await cards.first().getByRole('button', { name: 'Ouvrir dans GLPI' }).click();
    await page.waitForFunction(() => H.calls('library.open').length === 1);
    assert.deepEqual(await last('library.open'), { key: 'k7' });
    // The kept ticket opens in the existing reader; its failure stays in that reader.
    await cards.nth(1).getByRole('button', { name: 'Lire la fiche' }).click();
    await page.getByRole('dialog', { name: 'Ticket conservé' }).getByText('Fiche synthétique absente.').waitFor();
    assert.deepEqual(await last('library.ticket'), { key: 'k9' });
    await page.keyboard.press('Escape');
    assert.equal(await page.getByRole('dialog').count(), 0);
    assert.equal(await reply.locator('.assistant-similar h4').innerText(), 'SEMBLABLES, SANS SOLUTION DOCUMENTÉE · 1');
    const trace = reply.locator('details.assistant-trace');
    assert.equal(await trace.evaluate(node => node.open), false);
    await trace.locator('summary').click();
    assert.deepEqual(await trace.locator('li').allTextContents(), ['Recherche plein texte dans les tickets résolus ou clos : 4 tickets candidats.', 'Lecture complète de 4 tickets.']);
    await trace.getByText('Arrêt : Réponse appuyée sur 2 solutions documentées.', { exact: true }).waitFor();
    // A follow-up carries the previous question, without any option to tick.
    reply = await ask('problème de vpn');
    assert.equal((await last('library.relais.ask')).previous, 'Imprimante bloquée');
    assert.deepEqual((await last('library.relais.ask')).thread, printerThread);
    assert.equal(await reply.locator('.assistant-lead').innerText(), 'La question recouvre plusieurs sujets (5 tickets). Lequel est concerné ?');
    const topics = reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button');
    assert.deepEqual(await topics.allTextContents(), ['Accès distant · 3 tickets', 'Messagerie · 2 tickets', 'Toutes les solutions']);
    let count = await replies.count();
    await topics.first().click(); await replies.nth(count).waitFor(); await settled();
    assert.deepEqual({ ...(await last('library.relais.ask')), conversationId: '', historyConversationId: '', requestId: '' }, { installation: 'https://portail-a.exemple.test/', question: 'Accès distant',
      previous: 'Imprimante bloquée\nproblème de vpn', thread: vagueThread, useModel: true, sheets: true, broad: false, memory: true, learn: true, history: true, documents: true, rerank: true, conversationId: '', historyConversationId: '', requestId: '', reasoning: 'balanced', thinking: 'auto', temperature: null });
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Accès distant');
    count = await replies.count();
    await topics.last().click(); await replies.nth(count).waitFor(); await settled();
    assert.equal((await last('library.relais.ask')).broad, true);
    assert.equal((await last('library.relais.ask')).question, 'problème de vpn');
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Toutes les solutions');
    reply = await ask('tickets de clavier');
    const incidents = reply.getByRole('region', { name: 'Tickets retrouvés' });
    assert.equal(await incidents.getByText('Le clavier se déconnecte.').count(), 1);
    assert.equal(await incidents.locator('.assistant-similar-date').innerText(), 'En attente · 2 mars 2026');
    assert.equal(await incidents.locator('.assistant-similar-date').getAttribute('title'), 'Relevé du 4 mars 2026');
    assert.equal(await incidents.locator('.assistant-similar-date').evaluate(item => getComputedStyle(item).maxWidth), '45%');
    assert.equal(await incidents.locator('.assistant-passage').last().textContent(), 'Essai <b>prévu</b> demain.');
    assert.equal(await incidents.locator('b').count(), 0);
    assert.equal(await reply.locator('article.assistant-source').count(), 0);
    // No documented solution: the tickets that speak of it, a broader search and the next steps.
    reply = await ask('scanner réseau');
    assert.equal(await reply.locator('.assistant-lead').innerText(), 'Aucune solution documentée : 7 tickets en parlent sans expliquer la résolution.');
    assert.equal(await reply.locator('.assistant-similar h4').innerText(), 'SEMBLABLES, SANS SOLUTION DOCUMENTÉE · 3 SUR 7');
    assert.equal(await reply.locator('.assistant-similar-date').first().innerText(), '2 mars 2026');
    assert.equal(await reply.locator('.assistant-similar-date').first().getAttribute('title'), null);
    assert.equal(await reply.locator('article.assistant-source').count(), 0);
    const next = reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button');
    assert.deepEqual(await next.allTextContents(), ['Solutions documentées pour « scanner » · 2 tickets', 'Chercher dans GLPI en direct', 'Reformuler']);
    await next.getByText('Reformuler', { exact: true }).click();
    assert.equal(await input.inputValue(), 'scanner réseau');
    assert.equal(await page.evaluate(() => document.activeElement?.id), 'assistant-input');
    await input.fill('');
    count = await replies.count();
    await next.first().click(); await replies.nth(count).waitFor(); await settled();
    assert.equal((await last('library.relais.ask')).question, 'scanner');
    assert.equal((await last('library.relais.ask')).broad, true);
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Solutions documentées pour « scanner »');
    // Stop: the step in progress comes from the host, the button stops, Enter never does.
    const asks = (await ops('library.relais.ask')).length;
    await input.fill('attente'); await input.press('Enter');
    await page.locator('.assistant-msg.is-pending .assistant-step', { hasText: 'Je cherche' }).waitFor();
    assert.equal(await page.locator('.assistant-msg.is-pending .assistant-written').innerText(), 'Un début de réponse');
    assert.equal(await page.getByText('AUTRE DEMANDE').count(), 0);
    assert.equal(await sendButton.innerText(), 'Arrêter');
    assert.equal(await page.locator('.assistant-msg.is-pending').getAttribute('aria-busy'), 'true');
    await input.fill('autre question'); await input.press('Enter');
    assert.equal((await ops('library.relais.ask')).length, asks + 1);
    assert.equal(await input.inputValue(), 'autre question');
    await sendButton.click();
    await page.getByText('Réponse arrêtée.', { exact: true }).waitFor();
    assert.equal(await page.locator('.assistant-written').count(), 0, 'A stopped answer is not kept as one');
    assert.equal(await sendButton.innerText(), 'Envoyer');
    await input.fill('');
    // Réessayer asks again in the same place. A page change must keep the original request, live progress and stop button.
    const stopped = replies.last();
    await stopped.getByRole('button', { name: 'Réessayer' }).click();
    await page.locator('.assistant-msg.is-pending').waitFor();
    assert.equal((await ops('library.relais.ask')).length, asks + 2);
    const messages = await page.locator('.assistant-msg').count();
    await page.evaluate(() => H.unmount());
    assert.equal(await page.locator('.assistant-items').count(), 0);
    const turnId = await page.evaluate(() => {
      if (H.waiting.signal.aborted) throw new Error('Un changement de rubrique a annulé la recherche.');
      H.emit('relais.agent.progress', { requestId: H.waiting.requestId, label: 'Lecture en arrière-plan' });
      H.emit('relais.answer.text', { requestId: H.waiting.requestId, text: 'Suite de la réponse' });
      return H.waiting.requestId;
    });
    await page.evaluate(() => H.mount(H.offline));
    await page.locator('.assistant-step').getByText('Lecture en arrière-plan', { exact: true }).waitFor();
    assert.equal(await page.locator('.assistant-msg.is-pending .assistant-written').innerText(), 'Suite de la réponse');
    assert.equal(await sendButton.innerText(), 'Arrêter');
    assert.equal((await last('library.relais.ask')).requestId, turnId);
    assert.equal((await ops('library.relais.ask')).length, asks + 2);
    await sendButton.click();
    await settled();
    assert.equal(await page.evaluate(() => H.waiting.signal.aborted), true);
    await stopped.getByRole('button', { name: 'Réessayer' }).click();
    await page.locator('.assistant-msg.is-pending').waitFor();
    await page.evaluate(async () => { H.unmount(); H.finishWaiting(); });
    await page.waitForFunction(() => !H.listeners.get('relais.answer.text')?.size);
    await page.evaluate(() => H.mount(H.offline));
    assert.equal((await ops('library.relais.ask')).length, asks + 3);
    assert.equal(await replies.last().locator('.assistant-error,.assistant-progress').count(), 0);
    assert.equal(await sendButton.innerText(), 'Envoyer');
    assert.equal(await page.locator('.assistant-msg').count(), messages);
    assert.equal(await page.locator('.assistant-msg.is-operator').count(), 8);
    assert.equal(await page.locator('.assistant-msg.is-operator').first().innerText(), 'Imprimante bloquée');
    assert.equal(await page.locator('.assistant-empty').isVisible(), false);
    assert.equal(await switcher.getByRole('button', { name: 'Hors connexion' }).getAttribute('aria-pressed'), 'true');
    // An error is a message of the thread, with its retry.
    await page.evaluate(() => { H.failOnce = true; });
    reply = await ask('panne');
    assert.equal(await reply.locator('.assistant-error').innerText(), 'La bibliothèque est occupée.');
    await reply.getByRole('button', { name: 'Réessayer' }).click(); await settled();
    assert.equal(await reply.locator('.assistant-lead').innerText(), 'Précisez le symptôme, le logiciel ou le code d’erreur.');
    assert.equal(await reply.evaluate(node => node.classList.contains('is-error')), false);
    // Changing source starts the context afresh and says so in the thread.
    await switcher.getByRole('button', { name: 'GLPI en direct' }).click();
    await page.getByText('Source : GLPI en direct. Les questions suivantes repartent de zéro.', { exact: true }).waitFor();
    assert.equal(await input.isVisible(), false);
    await page.getByRole('button', { name: 'Interroger les fiches conservées' }).click();
    await page.getByText('Source : Fiches conservées hors connexion. Les questions suivantes repartent de zéro.', { exact: true }).waitFor();
    await ask('Imprimante bloquée');
    assert.equal((await last('library.relais.ask')).previous, '');
    // The answer is written before the reader: what the host is doing, then the text as it grows, never that of another request.
    const before = await replies.count();
    await input.fill('traits noirs'); await input.press('Enter');
    reply = replies.nth(before);
    const growing = reply.locator('.assistant-written.is-writing');
    await growing.waitFor();
    assert.equal(await reply.locator('.assistant-step').innerText(), 'J’écris');
    assert.equal(await growing.locator('p').innerText(), 'Le galet bleu était usé 1.');
    assert.deepEqual(await growing.locator('ol > li').allTextContents(), ['Ouvrez le capot <i>av']);
    assert.equal(await growing.getByRole('button').count(), 0, 'A reference leads nowhere before its source is known');
    assert.equal(await reply.getAttribute('aria-busy'), 'true', 'A text still growing is not read aloud');
    assert.equal(await page.getByText('AUTRE TEXTE').count() + await page.getByText('Un autre début').count(), 0);
    assert.equal(await sendButton.innerText(), 'Arrêter');
    await page.evaluate(() => H.release()); await settled();
    // Written: paragraphs and steps, each reference leading to its card. What no ticket holds is pointed out, never removed.
    const text = reply.locator('.assistant-written');
    assert.equal(await text.evaluate(node => node.classList.contains('is-writing')), false);
    assert.deepEqual(await text.locator(':scope > *').evaluateAll(nodes => nodes.map(node => node.tagName)), ['P', 'OL', 'P']);
    assert.deepEqual(await text.locator('ol > li').allTextContents(), ['Ouvrez le capot <i>avant</i>.', 'Remplacez le galet 12.']);
    assert.deepEqual(await text.locator('.assistant-doubt').allTextContents(), ['C:\\Outils\\nettoyage.exe', 'Outils > Entretien']);
    assert.equal(await reply.locator('.assistant-note').innerText(), 'À vérifier : ne figure pas dans les sources : « C:\\Outils\\nettoyage.exe », « Outils > Entretien ».');
    assert.deepEqual(await reply.locator('article.assistant-source').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label'))),
      ['Source 1 · ticket 7', 'Source 2 · ticket 9', 'Source 3 · fiche intégrée']);
    assert.equal(await reply.locator('article.assistant-source').first().locator('mark').innerText(), 'galet bleu remplacé puis test d’impression réussi');
    await text.getByRole('button', { name: 'Source 3' }).click();
    const fiche = reply.locator('article.assistant-source.is-sheet');
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Source 3 · fiche intégrée');
    assert.equal(await fiche.locator('.assistant-source-title').innerText(), 'Fiche intégrée · Nettoyer une <b>imprimante</b> laser');
    assert.equal(await fiche.getByRole('button').count(), 0, 'A sheet of the application has nothing to open in GLPI');
    assert.equal(await reply.locator('.assistant-advice-mark').count(), 0);
    const trail = reply.locator('details.assistant-trace').filter({ hasText: 'Ce que j’ai fait' });
    await trail.locator('summary').click();
    assert.equal(await trail.getByText('Arrêt').count(), 0);
    // A follow-up carries the last exchange. Courtesy reads no ticket: a plain reply without source nor suggestion. It leaves the
    // exchange as it was.
    reply = await ask('salut');
    assert.deepEqual({ ...(await last('library.relais.ask')), conversationId: '', historyConversationId: '', requestId: '' }, { installation: 'https://portail-a.exemple.test/', question: 'salut',
      previous: 'Imprimante bloquée\ntraits noirs', thread: writtenThread, useModel: true, sheets: true, broad: false, memory: true, learn: true, history: true, documents: true, rerank: true, conversationId: '', historyConversationId: '', requestId: '', reasoning: 'balanced', thinking: 'auto', temperature: null });
    assert.equal(await reply.locator('.assistant-answer').innerText(), spaced('Bonjour ! Dites-moi ce qui vous arrive, je cherche avec vous.'));
    assert.equal(await reply.locator('article.assistant-source, .assistant-similar, .assistant-suggestions, .assistant-advice-mark').count(), 0);
    count = await replies.count();
    await page.getByRole('button', { name: 'Chercher une autre piste' }).last().click(); await replies.nth(count).waitFor(); await settled();
    assert.deepEqual({ ...(await last('library.relais.ask')), conversationId: '', historyConversationId: '', requestId: '' }, { installation: 'https://portail-a.exemple.test/', question: 'Ça n’a pas suffi.',
      previous: 'Imprimante bloquée\ntraits noirs', thread: writtenThread, useModel: true, sheets: true, broad: false, memory: true, learn: true, history: true, documents: true, rerank: true, conversationId: '', historyConversationId: '', requestId: '', reasoning: 'balanced', thinking: 'auto', temperature: null });
    assert.equal(await replies.nth(count).locator('article.assistant-source').getAttribute('aria-label'), 'Source 1 · ticket 9');
    // No ticket speaks of it: general advice, said to be one, without any source. A sheet alone says where it comes from.
    reply = await ask('ma webcam ne marche plus');
    assert.deepEqual((await last('library.relais.ask')).thread, againThread);
    assert.equal(await reply.getByRole('note').innerText(), spaced(ALONE));
    assert.equal(await reply.locator('.assistant-advice-mark + .assistant-written').innerText(), 'Vérifiez que la webcam est autorisée dans les paramètres de confidentialité, puis rebranchez-la.');
    assert.equal(await reply.locator('article.assistant-source').count(), 0);
    assert.deepEqual(await reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button').allTextContents(), ['Chercher dans GLPI en direct', 'Reformuler']);
    // The close tickets that the model did not keep come below, for the person to read.
    assert.equal(await reply.locator('.assistant-similar h4').innerText(), 'TICKETS PROCHES, NON RETENUS · 1');
    assert.deepEqual(await reply.getByRole('region', { name: 'Tickets proches, non retenus' }).locator('li button').allTextContents(), ['#10 · Webcam <b>noire</b>']);
    assert.equal(await reply.locator('.assistant-similar-date').innerText(), '2 mars 2026');
    await reply.getByRole('button', { name: '#10 · Webcam <b>noire</b>' }).click();
    await page.getByRole('dialog', { name: 'Ticket conservé' }).getByText('Fiche synthétique absente.').waitFor();
    assert.deepEqual(await last('library.ticket'), { key: 'k10' });
    await page.keyboard.press('Escape');
    reply = await ask('webcam bloquée');
    const nearby = reply.getByRole('region', { name: 'Tickets proches, non retenus' });
    assert.equal(await nearby.locator('.assistant-passage').isVisible(), false);
    await nearby.locator('summary').click();
    await nearby.getByText('Description du ticket', { exact: true }).waitFor();
    assert.equal(await nearby.locator('.assistant-passage').innerText(), 'La webcam reste <i>figée</i>.');
    assert.equal(await nearby.locator('i').count(), 0);
    assert.equal(await reply.locator('article.assistant-source').count(), 0);
    reply = await ask('et le ticket 12');
    assert.deepEqual(await reply.getByRole('region', { name: 'Ticket demandé' }).locator('li').allTextContents(), ['#12 · Scanner arrêté2 mars 2026'], 'A ticket asked about by its number is not told as a close one');
    reply = await ask('vider un cache');
    assert.equal((await last('library.relais.ask')).thread.question, 'ma webcam ne marche plus');
    assert.equal(await reply.getByRole('note').innerText(), spaced(SHEET_ALONE));
    assert.equal(await reply.locator('article.assistant-source').getAttribute('aria-label'), 'Source 1 · fiche intégrée');
    // An answer is left as it is: it may hold a command to copy.
    assert.match(await reply.locator('.assistant-written').innerText(), /^Essuyez le rouleau ; attendez/);
    // Nothing at all: the application says so itself, and gives the same ways out.
    reply = await ask('borne en erreur');
    assert.deepEqual(await reply.getByRole('note').allTextContents(), ['Recherche locale uniquement. Une absence dans l’index de ce poste ne permet pas de conclure sur GLPI.']);
    assert.equal(await reply.locator('.assistant-written').innerText(), spaced('Je préfère ne pas inventer. Notez l’heure ; donnez un autre mot.'));
    assert.deepEqual(await reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button').allTextContents(), ['Chercher dans GLPI en direct', 'Reformuler']);
    // Without the model, the closest sheet comes under the tickets, as it is written.
    reply = await ask('sans modèle');
    assert.equal(await reply.locator('[aria-label="Fiche intégrée proche de la question"] .assistant-source-title').innerText(), 'Fiche intégrée · Nettoyer une <b>imprimante</b> laser');
    // A message naming nothing: the problem is asked for, with the subjects the kept tickets know best.
    reply = await ask('ça ne marche pas');
    assert.equal(await reply.locator('.assistant-answer').innerText(), spaced('Décrivez le problème pour que je cherche une solution : l’appareil ou le logiciel concerné, le message affiché, depuis quand.'));
    assert.equal(await reply.locator('.assistant-lead').innerText(), 'Sujets fréquents dans les fiches conservées :');
    const subjects = reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button');
    assert.deepEqual(await subjects.allTextContents(), ['Accès distant · 3 tickets', 'Imprimantes · 2 tickets']);
    count = await replies.count();
    await subjects.first().click(); await replies.nth(count).waitFor(); await settled();
    assert.equal((await last('library.relais.ask')).question, 'Accès distant');
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Accès distant');
    // Nothing close and no model: no ticket, a request for precision.
    reply = await ask('ma webcam');
    assert.equal(await reply.locator('.assistant-lead').innerText(), 'Aucun ticket résolu ou clos des fiches conservées ne correspond à « webcam ». Précisez l’appareil ou le logiciel, le message affiché ou le code d’erreur.');
    assert.equal(await reply.locator('article.assistant-source, .assistant-similar').count(), 0);
    assert.deepEqual(await reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button').allTextContents(), ['Chercher dans GLPI en direct', 'Reformuler']);
    if (!await page.locator('.assistant-model-link').isVisible()) await page.locator('.assistant-status-fold > summary').click();
    await page.locator('.assistant-model-link').click();
    assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { page: 'settings', params: { section: 'assistant', setting: 'assistant-model' } });
    // The passages found are shown while the model writes, then the answer replaces them. Never that of another request. Asked last: no later check reads it in the history.
    const found = await replies.count();
    await input.fill('passages trouvés'); await input.press('Enter');
    reply = replies.nth(found);
    const early = reply.locator('.assistant-early');
    await early.waitFor();
    assert.equal(await early.locator('.assistant-early-label').innerText(), 'Premiers éléments · vérification en cours');
    assert.deepEqual(await early.locator('ol > li').allTextContents(), ['Renouvelez le certificat du poste.']);
    assert.equal(await early.getByRole('button').count(), 0, 'A reference leads nowhere before its source is known');
    assert.equal(await reply.getAttribute('aria-busy'), 'true', 'Passages still shown are not read aloud');
    assert.equal(await page.getByText('AUTRE PASSAGE').count(), 0);
    await page.evaluate(() => H.drop());
    assert.equal(await early.count(), 0, 'An empty text removes what was shown');
    await page.evaluate(() => H.again());
    await early.waitFor();
    await page.evaluate(() => H.release()); await settled();
    assert.equal(await early.count(), 0, 'The answer replaces the passages shown');
    assert.equal(await reply.getByText('Une solution documentée, tirée de 1 ticket résolu.', { exact: true }).count(), 1);
    // « Arrêter » keeps what a source says word for word, without the sentence that waited for a reply. A count that was not final, or a text taken back, is not kept.
    async function halted(before) {
      const at = await replies.count();
      await input.fill('passages trouvés'); await input.press('Enter');
      await replies.nth(at).locator('.assistant-early').waitFor();
      await page.evaluate(name => H[name](), before);
      await sendButton.click(); await settled();
      await replies.nth(at).getByText('Réponse arrêtée.', { exact: true }).waitFor();
      return replies.nth(at).locator('.assistant-early');
    }
    const held = await halted('count');
    assert.equal(await held.locator('.assistant-early-label').innerText(), 'Trouvé avant l’arrêt · à vérifier dans la source citée');
    assert.deepEqual(await held.locator('ol > li').allTextContents(), ['Renouvelez le certificat du poste.']);
    assert.match(await held.innerText(), /La fiche générale « Accès distant » dit/);
    assert.doesNotMatch(await held.innerText(), /Dites-moi|Première recherche/);
    assert.equal(await (await halted('drop')).count(), 0, 'A text the application took back does not come back with a stop');
    await freshConversation();
    await page.getByRole('heading', { name: 'Poser une question', exact: true }).waitFor();

    // The second click of a double click still belongs to Send. A separate click stops the reply.
    const beforeDouble = (await ops('library.relais.ask')).length;
    await input.fill('attente'); await sendButton.dblclick();
    assert.equal((await ops('library.relais.ask')).length, beforeDouble + 1);
    assert.equal(await sendButton.innerText(), 'Arrêter');
    await sendButton.click(); await settled();
    assert.equal(await replies.last().locator('.assistant-error').innerText(), 'Réponse arrêtée.');
    await freshConversation();

    // ----- The trial journal: recorded, judged under each answer, reviewed, erased -----
    const trial = page.locator('.assistant-journal');
    assert.equal(await trial.isVisible(), false, 'A host without a journal shows no bar');
    await page.evaluate(() => {
      let recording = false, questions = 0, judged = 0, last = null, trialNumber = 0;
      const view = (notice = '') => ({ recording, id: 'essai-' + trialNumber, name: '', questions, judged, last, notice });
      const review = () => ({ recording: false, id: view().id, folder: 'C:/essai', page: 'C:/essai/journal-PRIVE.html', report: '{"format":"essai"}', markdown: '',
        totals: { questions, jugees: judged, bonnes: 0, erreurs: 1, attentions: 0, dureeMedianeS: 4.2 },
        findings: [{ number: 1, place: 'classement', findings: [{ code: 'numero-inconnu', gravity: 'erreur', label: 'Numéro de ticket inconnu', detail: '<b>1 numéro</b>' }] }] });
      H.trialBackend = async (op, args, options) => {
        if (op === 'relais.journal.status') return view();
        if (op === 'relais.journal.start') { recording = true; trialNumber++; questions = judged = 0; return view(); }
        if (op === 'relais.journal.mark') {
          options.signal.throwIfAborted();
          if (H.waitMark) await new Promise(resolve => { H.releaseMark = resolve; });
          judged = 1; H.emit('relais.journal.changed', view());
          return { number: args.number, verdict: args.verdict, known: args.expected ? args.expected !== '99999' : null };
        }
        if (op === 'relais.journal.stop') { recording = false; last = { folder: 'C:/essai' }; return review(); }
        if (op === 'relais.journal.review') return review();
        if (op === 'relais.journal.replay') return { cancelled: false, name: 'Journal d’essai', count: questions, questions: [] };
        if (op === 'relais.journal.save') return { cancelled: false, path: 'C:/Bureau/essai.json' };
        if (op === 'relais.journal.delete') { last = null; return view(); }
        if (op === 'app.copy') return { copied: true };
        if (op === 'relais.agent.status' && recording) return { ...H.offline(op, args, options), available: true };
        if (op === 'library.relais.action.prepare' && args.question === 'Recherche') return { state: 'search' };
        const answer = op === 'library.relais.action.prepare' ? { state: 'clarify', message: 'Précisez le ticket.' }
          : op === 'relais.agent.ask' ? { answer: 'Recherche terminée.', steps: [], sources: [] } : H.offline(op, args, options);
        if (!recording || !['library.relais.ask', 'library.relais.action.prepare', 'relais.agent.ask'].includes(op)) return answer;
        questions++; H.emit('relais.journal.changed', view());
        return { ...answer, journal: questions, essai: view().id };
      };
      return H.mount(H.trialBackend);
    });
    await trial.getByRole('button', { name: 'Enregistrer un essai', exact: true }).waitFor();
    assert.equal(await trial.getByRole('button').count(), 1, 'Nothing to review before the first trial');
    reply = await ask('scanner');
    assert.equal(await reply.locator('.assistant-journal-mark').count(), 0, 'Without a recording, an answer is not judged');
    await trial.getByRole('button', { name: 'Enregistrer un essai', exact: true }).click();
    await trial.getByRole('button', { name: 'Arrêter l’essai', exact: true }).waitFor();
    assert.match(await trial.getAttribute('class'), /is-recording/);
    reply = await ask('scanner');
    assert.match(await trial.locator('.assistant-journal-state').innerText(), /^Essai en cours · 1 question/);
    const judging = reply.getByRole('group', { name: 'Avis sur la réponse 1' });
    await judging.getByRole('button', { name: 'Bonne', exact: true }).click();
    await judging.getByText('Avis noté.', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.journal.mark'), { essai: 'essai-1', number: 1, verdict: 'bonne' });
    // A wrong answer asks which ticket was awaited; nothing is sent before the operator says so.
    await judging.getByRole('button', { name: 'Fausse', exact: true }).click();
    assert.deepEqual(await judging.getByRole('button', { pressed: true }).allTextContents(), ['Fausse']);
    assert.equal((await ops('relais.journal.mark')).length, 1);
    await judging.getByLabel('Ticket attendu, si vous le connaissez (numéro)').fill('99999');
    await judging.getByLabel('Ce qui manque ou ce qui est faux').fill('Mauvais service');
    await judging.getByRole('button', { name: 'Noter cet avis', exact: true }).click();
    await judging.getByText('Avis noté. Ce ticket n’est pas dans la bibliothèque du poste.', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.journal.mark'), { essai: 'essai-1', number: 1, verdict: 'fausse', expected: '99999', comment: 'Mauvais service' });
    const modified = 'Modifié, à noter de nouveau';
    for (const control of [judging.locator('textarea'), judging.locator('input')]) {
      const original = await control.inputValue();
      await control.fill('123');
      assert.equal(await judging.getByRole('status').innerText(), modified);
      await control.fill(original);
      assert.equal(await judging.getByRole('status').innerText(), 'Avis noté. Ce ticket n’est pas dans la bibliothèque du poste.');
    }
    await trial.getByRole('button', { name: 'Arrêter l’essai', exact: true }).click();
    await trial.getByText(/^Essai relu : 1 question/).waitFor();
    assert.equal(await judging.getByRole('status').innerText(), 'Essai terminé');
    assert.equal(await judging.locator(':enabled').count(), 0);
    assert.equal(await judging.locator('textarea').inputValue(), 'Mauvais service');
    assert.equal(await trial.locator('.assistant-journal-findings li').innerText(), 'Question 1 · trouvé, mais classé trop loin pour être lu · Numéro de ticket inconnu (<b>1 numéro</b>)');
    assert.equal(/is-recording/.test(await trial.getAttribute('class')), false);
    await trial.getByRole('button', { name: 'Copier le rapport sans texte', exact: true }).click();
    await trial.getByText('Rapport copié.', { exact: true }).waitFor();
    assert.deepEqual(await last('app.copy'), { text: '{"format":"essai"}' });
    await trial.getByRole('button', { name: 'Enregistrer le rapport…', exact: true }).click();
    assert.deepEqual(await last('relais.journal.save'), { essai: 'essai-1' });
    await trial.getByRole('button', { name: 'Recharger ces questions dans le banc', exact: true }).click();
    assert.deepEqual(await last('relais.journal.replay'), { essai: 'essai-1' });
    await trial.getByText(/^1 question prête dans Réglages/).waitFor();
    // Judging after the end would speak of another trial: the host refuses it, the page keeps the answer readable.
    await trial.getByRole('button', { name: 'Effacer cet essai', exact: true }).click();
    const erase = page.getByRole('dialog');
    await erase.getByRole('button', { name: 'Effacer', exact: true }).click();
    await page.waitForFunction(() => H.calls('relais.journal.delete').length === 1);
    assert.deepEqual(await last('relais.journal.delete'), { essai: 'essai-1' });
    assert.equal(await trial.locator('.assistant-journal-outcome > *').count(), 0);
    assert.deepEqual(await trial.getByRole('button').allTextContents(), ['Enregistrer un essai']);
    // Both trials have an answer 1. Only the current one can be judged, even after leaving the page.
    const startTrial = trial.getByRole('button', { name: 'Enregistrer un essai', exact: true });
    const stopTrial = trial.getByRole('button', { name: 'Arrêter l’essai', exact: true });
    await startTrial.click();
    const currentMark = (await ask('scanner')).locator('.assistant-journal-mark');
    await page.evaluate(() => H.mount(H.trialBackend));
    await stopTrial.waitFor();
    assert.equal(await judging.locator(':enabled').count(), 0);
    await judging.getByRole('button', { name: 'Bonne' }).evaluate(node => node.click());
    assert.equal((await ops('relais.journal.mark')).length, 2);
    const good = currentMark.getByRole('button', { name: 'Bonne' });
    await good.click();
    await currentMark.getByText('Avis noté.', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.journal.mark'), { essai: 'essai-2', number: 1, verdict: 'bonne' });
    // A slow ticket lookup locks the whole group. Its receipt applies only to the fields sent.
    await currentMark.getByRole('button', { name: 'Fausse' }).click();
    await currentMark.locator('input').fill('123');
    await page.evaluate(() => { H.waitMark = true; });
    await currentMark.getByRole('button', { name: 'Noter cet avis' }).click();
    await page.waitForFunction(() => !!H.releaseMark);
    assert.equal(await currentMark.locator(':enabled').count(), 0);
    await good.evaluate(node => node.click());
    assert.equal((await ops('relais.journal.mark')).length, 4);
    await currentMark.locator('textarea').evaluate(node => { node.value = 'Précision'; node.dispatchEvent(new Event('input', { bubbles: true })); });
    await page.evaluate(() => { H.waitMark = false; H.releaseMark(); });
    await currentMark.getByText(modified, { exact: true }).waitFor();
    await good.click();
    await currentMark.getByText('Avis noté.', { exact: true }).waitFor();
    assert.equal((await last('relais.journal.mark')).verdict, 'bonne');
    // A prepared action and a live search each carry their own number.
    await switcher.getByRole('button', { name: 'GLPI en direct' }).click();
    const actionMark = (await ask('Modifier le ticket')).getByRole('group', { name: 'Avis sur la réponse 2' });
    await actionMark.getByRole('button', { name: 'Incomplète' }).click();
    await actionMark.locator('textarea').fill('Il manque une étape');
    const searchMark = (await ask('Recherche')).locator('.assistant-journal-mark');
    assert.equal(await searchMark.count(), 1);
    assert.equal(await searchMark.getAttribute('aria-label'), 'Avis sur la réponse 3');
    const pendingMarks = page.getByRole('dialog');
    await stopTrial.click();
    await pendingMarks.getByRole('button', { name: 'Annuler' }).click();
    assert.equal((await ops('relais.journal.stop')).length, 1);
    assert.equal(await actionMark.locator('textarea').inputValue(), 'Il manque une étape');
    await page.evaluate(() => { H.waitMark = true; H.releaseMark = null; });
    await searchMark.getByRole('button', { name: 'Bonne' }).click();
    await page.waitForFunction(() => !!H.releaseMark);
    assert.equal(await actionMark.locator('textarea').isEnabled(), true, 'Other answers stay editable during a save');
    await stopTrial.click();
    assert.equal(await pendingMarks.count(), 0, 'Wait for the current save before checking the drafts');
    assert.equal((await ops('relais.journal.stop')).length, 1);
    await page.evaluate(() => { H.waitMark = false; H.releaseMark(); });
    await pendingMarks.getByRole('button', { name: 'Enregistrer et arrêter' }).click();
    await startTrial.waitFor();
    assert.deepEqual(await last('relais.journal.mark'), { essai: 'essai-2', number: 2, verdict: 'incomplete', expected: '', comment: 'Il manque une étape' });
    assert.equal(await actionMark.getByRole('status').innerText(), 'Essai terminé');
    await startTrial.click();
    const discarded = (await ask('Recherche')).locator('.assistant-journal-mark');
    await discarded.getByRole('button', { name: 'Incomplète' }).click();
    await stopTrial.click();
    await pendingMarks.getByRole('button', { name: 'Abandonner et arrêter' }).click();
    await startTrial.waitFor();
    assert.equal((await ops('relais.journal.mark')).length, 7);
    assert.equal(await discarded.locator(':enabled').count(), 0);
    // A new conversation removes the form, but not the draft for this trial.
    await startTrial.click();
    const hiddenMark = (await ask('Recherche')).locator('.assistant-journal-mark');
    await hiddenMark.getByRole('button', { name: 'Fausse' }).click();
    await hiddenMark.locator('textarea').fill('Mauvais passage');
    await freshConversation();
    await page.evaluate(() => H.mount(H.trialBackend));
    await stopTrial.click();
    await pendingMarks.getByRole('button', { name: 'Enregistrer et arrêter' }).click();
    await startTrial.waitFor();
    assert.deepEqual(await last('relais.journal.mark'), { essai: 'essai-4', number: 1, verdict: 'fausse', expected: '', comment: 'Mauvais passage' });
    assert.equal((await ops('relais.journal.mark')).length, 8);
    await switcher.getByRole('button', { name: 'Hors connexion' }).click();
    await freshConversation();

    // ----- What the model thinks about is told with its settings -----
    const told = await page.evaluate(async () => {
      const { generationLabel, relaisGenerationControls } = await import('/js/pages/relais-generation.js');
      const described = (effectiveThinking, tickets) => ({ effectiveThinking, tickets, nativeEffort: true, effectiveTemperature: .7, recommendedTemperature: true, defaultStatus: 'measured-private' });
      return { labels: [described('off', 'doubt'), described('off', 'none'), described('high', 'all')].map(generationLabel),
        note: relaisGenerationControls({ description: described('off', 'doubt') }).node.textContent };
    });
    assert.match(told.labels[0], /réponse directe.*Tickets : réflexion en cas d’hésitation\.$/, 'An automatic Qwen4 tells which tickets it thinks about');
    assert.ok(!told.labels[1].includes('Tickets') && /effort natif.*Tickets : réflexion sur chacun\.$/.test(told.labels[2]), 'Nothing is announced without a reflection: ' + told.labels.join(' / '));
    assert.match(told.note, /essais sur le portable de production.*« Désactivée » va au plus vite/, 'The measured profile is told as measured');

    // ----- Réglages › Assistant -----
    await page.evaluate(async () => {
      H.unmount?.();
      const models = [{ id: '4b', name: '4B', generation: 'Qwen 3', installed: true, downloadBytes: 2e9, fit: 'ok', fitNote: 'Adapté à la mémoire de ce poste.' },
        { id: '9b', name: '9B', generation: 'Qwen 3.5', installed: false, downloadBytes: 5e9, memoryBytes: 8.2 * 2 ** 30, recommended: true, fit: 'tight', fitNote: 'Possible sur ce poste.' },
        { id: 'lent', name: 'Modèle lent', generation: 'Qwen 3.8', slow: true, installed: true, downloadBytes: 7.7e9, memoryBytes: 9.5 * 2 ** 30, memoryEstimated: true,
          description: 'À titre d’essai, trop lent pour converser.', fit: 'ok', fitNote: 'Adapté à la mémoire de ce poste.' }];
      // The search by meaning: downloaded with a model or alone, never used as one.
      const meaning = { id: 'sens', name: 'Recherche par le sens', generation: '', installed: false, downloadBytes: 0.44e9, engineInstalled: true,
        description: 'Retrouve les tickets qui parlent de la même chose avec d’autres mots.' };
      const ranking = { id: 'bge-reranker-v2-m3', name: 'Reclasseur BGE', installed: false, downloadBytes: 635676416, engineInstalled: true,
        description: 'Relit les souvenirs de conversation déjà trouvés.' };
      let modelId = '4b', install = null, benchRows = [], vectors = { ready: 0, total: 0, working: false };
      // The host reports the background download through events, then selects the verified weights itself.
      H.reportInstall = (state, received, message = '', id = '9b') => {
        const total = id === 'sens' ? meaning.downloadBytes : id === ranking.id ? ranking.downloadBytes : 5e9;
        install = state === 'downloading' ? { modelId: id, received, total, state, message } : null;
        if (state === 'installed' && id === 'sens') { meaning.installed = true; vectors = { ready: 312, total: 878, working: true }; }
        else if (state === 'installed' && id === ranking.id) { ranking.installed = true; ranking.removable = true; }
        else if (state === 'installed') { models.find(model => model.id === id).installed = true; modelId = id; }
        H.emit('relais.agent.install.progress', { modelId: id, received, total, state, message });
      };
      H.reportVectors = now => { vectors = now; H.emit('relais.vectors.progress', now); };
      const settings = { theme: 'light', interfaceZoomPercent: 100, exportFolder: 'C:\\Exemple\\Exports', sources: [], activeSourceId: '', dashboard: { personalTechnician: '' },
        interface: { density: 'compact', accent: 'blue', colorVision: 'standard', reduceMotion: true, followWindowsTheme: false, followWindowsMotion: false, hiddenNavigation: [], frozenColumns: 0 },
        ticketDetails: { sections: [], maxRowsPerSection: 500 }, history: { enabled: true, retentionDays: 90, maximumSnapshots: 100, storageBudgetMb: 512 }, automation: {}, library: {}, updates: {} };
      const backend = (op, args) => {
        if (op === 'settings.get') return structuredClone(settings);
        if (op === 'deployment.state') return { simulation: false, fileName: 'configuration.json', defaultPath: 'C:\\Exemple\\wad\\configuration.json', seedStatus: 'none', seedMessage: 'Aucune configuration par défaut.' };
        if (op === 'relais.agent.status') return { available: true, canConnect: false, installation: 'https://glpi.exemple.test/', engineInstalled: true, modelId, models: structuredClone(models), install,
          meaning: structuredClone(meaning), ranking: structuredClone(ranking), vectors, hardware: { summary: 'Machine synthétique', devices: ['GPU synthétique'], backend: 'CPU · .NET' } };
        if (op === 'relais.warm') return null;
        if (op === 'library.relais.status') return { installations: ['https://portail-a.exemple.test/', 'https://portail-b.exemple.test/'], installed: true, model: 'Qwen fictif' };
        if (op === 'relais.chat.status') return { canConfigure: true,
          configuration: { revision: 1, mainContext: '', technical: { name: 'Chat technique' }, user: { name: 'Assistance' } } };
        if (op === 'relais.agent.import') return { cancelled: true };
        if (op === 'relais.agent.select') {
          // Same rule as RelaisModelCatalog.Select: weights that are not installed cannot become the working model.
          if (!models.find(model => model.id === args.modelId).installed) throw new Error('Installez d’abord les poids du modèle sélectionné.');
          modelId = args.modelId; return {};
        }
        if (op === 'relais.agent.install') {
          // The host can report the end of a download before it answers the call that started it.
          if (H.failEarly) { H.failEarly = false; H.reportInstall('failed', 0, 'Le dépôt du modèle est injoignable.'); }
          return { started: true, modelId: args.modelId };
        }
        if (op === 'relais.agent.install.cancel') return { cancelled: true };
        if (op === 'relais.agent.remove') { ranking.installed = false; ranking.removable = false; return { removed: true }; }
        // The host replays and judges the bench questions. The page only receives the rows of the report to hand over.
        if (op === 'relais.bench.starter') return { cancelled: false, name: 'Questions de démarrage', count: 2, questions: [{ id: 'actifs' }, { id: 'modules' }] };
        if (op === 'relais.bench.start') {
          benchRows = [{ id: 'actifs', verdict: 'reussie', dureeS: 1.4, criteres: [{ nom: 'outil', attendu: 'search', obtenu: 'search', ok: true }], reponse: { nature: 'liste' } },
            { id: 'modules', verdict: 'echouee', dureeS: 3.2, criteres: [{ nom: 'outil', attendu: 'modules', obtenu: 'search', ok: false }], reponse: { nature: 'liste', sansSolutionDocumentee: true } }];
          if (args.source === 'cache') Object.assign(benchRows[0], { reponse: { nature: 'modele' }, parcours: { provenance: 'tickets' } });
          return { runId: 'run1', total: 2, folder: 'C:/banc/run1', model: '4B', source: args.source || 'live' };
        }
        if (op === 'relais.bench.next') { const row = benchRows.shift(); return { done: !benchRows.length, total: 2, row }; }
        if (op === 'relais.bench.finish') return { folder: 'C:/banc/run1', report: '{"format":"glpi-aipilot-banc/1"}', markdown: '',
          totals: { questions: 2, reussies: 1, echouees: 1, erreurs: 0, dureeMedianeS: 3.2, sansSolutionDocumentee: 1 } };
        if (op === 'relais.bench.save') return { cancelled: false, path: 'C:/Bureau/rapport-a-transmettre.json' };
        if (op === 'app.copy') return { copied: true };
        throw new Error('Opération inattendue : ' + op);
      };
      const { renderSettingsWorkspace } = await import('/js/pages/settings-workspace.js');
      const root = H.root(), controller = new AbortController();
      H.notices = [];
      const state = { settings, session: { loaded: false, revision: 7, rows: 0, profile: { active: 'tech', choices: ['tech'] } }, version: '5.4.0' };
      const cleanup = await renderSettingsWorkspace({ root, state, api: H.api(backend), signal: controller.signal, params: { section: 'assistant', setting: 'assistant-model' },
        pages: [], notify: message => H.notices.push(message), navigate: (page, params = {}) => H.navigations.push({ page, params }), exitSimulation: () => {} });
      H.unmount = () => { controller.abort(); cleanup?.(); H.unmount = null; };
    });
    const pane = page.locator('[data-settings-pane=assistant]');
    await pane.waitFor();
    assert.equal(await page.locator('[data-settings-nav=assistant]').getAttribute('aria-current'), 'page');
    assert.equal(await page.locator('[data-settings-nav]').count(), 13);
    const model = pane.locator('[data-setting=assistant-model]');
    await model.getByRole('heading', { name: 'Assistant local', exact: true }).waitFor();
    assert.equal(await model.locator('.assistant-model-catalogue').getAttribute('open'), null);
    assert.equal(await pane.locator('[data-setting=assistant-chat-context]').count(), 0);
    await model.getByRole('button', { name: 'Créer un MasterPack…' }).waitFor();
    await model.getByRole('button', { name: 'Importer un GGUF ou un ZIP…' }).waitFor();
    const chatPane = page.locator('[data-settings-pane=chats]');
    const shared = chatPane.locator('[data-setting=assistant-chat-context] > .field textarea');
    await page.locator('[data-settings-nav=chats]').click();
    await shared.fill('Contexte fictif à conserver');
    const layout = await chatPane.locator('.assistant-chat-profile').evaluateAll(nodes =>
      nodes.map(node => ({ ...node.getBoundingClientRect().toJSON(), available: node.parentElement.clientWidth })));
    assert.equal(layout.length, 2);
    if (layout[0].available >= 698) {
      assert.equal(layout[0].top, layout[1].top);
      assert.ok(layout[0].right <= layout[1].left);
    } else assert.ok(layout[0].bottom <= layout[1].top);
    await page.locator('[data-settings-nav=assistant]').click();
    await page.locator('[data-settings-nav=chats]').click();
    assert.equal(await shared.inputValue(), 'Contexte fictif à conserver');
    await page.locator('[data-settings-nav=assistant]').click();
    await model.getByText('Choisir ou gérer les modèles', { exact: true }).click();
    // The model in use is the row with the badge; the summary above the list does not repeat it.
    const inUse = model.locator('.relais-model').filter({ has: page.getByText('Utilisé', { exact: true }) }).locator('strong');
    assert.deepEqual(await inUse.allTextContents(), ['4B']);
    assert.equal(await model.locator('.assistant-model-summary').getByText('4B').count(), 0);
    await model.getByText('9B est conseillé selon la mémoire de ce poste.', { exact: true }).waitFor();
    // Opening the section counts the tickets still to read, without loading a language model.
    assert.deepEqual(await last('relais.warm'), { useModel: false });
    await model.getByText('Sans BGE, la recherche dans les tickets et documents se fait avec les mots de la question.', { exact: true }).waitFor();
    await model.getByText('Conseillé pour ce poste', { exact: true }).waitFor();
    await model.getByText('Mémoire juste', { exact: true }).waitFor();
    await model.getByText(/5 Go à télécharger · environ 8,2 Gio de mémoire vive\.$/).waitFor();
    // Each row names the Qwen release of its weights; a slow model says so, and a need that was never measured is an estimate.
    assert.deepEqual(await model.getByRole('list', { name: 'Modèles locaux' }).locator('.relais-model').evaluateAll(rows => rows.map(row => [...row.querySelectorAll('.row:first-child .badge')].map(item => item.textContent))),
      [['Qwen 3', 'Utilisé'], ['Qwen 3.5', 'Conseillé pour ce poste', 'Mémoire juste'], ['Qwen 3.8', 'Lent', 'Installé']]);
    const meaningCard = pane.locator('[data-setting=assistant-meaning]'), sense = meaningCard.getByRole('list', { name: 'Recherche par le sens' });
    await sense.getByText('Retrouve les tickets qui parlent de la même chose avec d’autres mots. 0,4 Go à télécharger.', { exact: true }).waitFor();
    assert.equal(await sense.locator('.badge').count(), 0);
    await model.getByText('À titre d’essai, trop lent pour converser. 7,7 Go sur le disque · environ 9,5 Gio de mémoire vive (estimation).', { exact: true }).waitFor();
    assert.equal(await model.getByText('Utilisé', { exact: true }).count(), 1);
    // The 9B is downloaded from its own row while the 4B stays in use. Version 5.0.0 asked the host to select
    // the missing weights first: the host refused and the download button never appeared.
    assert.equal(await page.getByRole('button', { name: 'Utiliser 9B' }).count(), 0);
    const download = page.getByRole('button', { name: 'Télécharger 9B (5 Go)' });
    // One click downloads the model, then the search by meaning, unless it is refused.
    const both = model.getByLabel('Télécharger aussi la recherche par le sens');
    assert.equal(await both.isChecked(), true);
    await download.click();
    await page.getByRole('dialog').getByText(/Le téléchargement de 5 Go, puis celui de la recherche par le sens \(0,4 Go\), se poursuivent en arrière-plan\./).waitFor();
    await page.getByRole('dialog').getByRole('button', { name: 'Télécharger', exact: true }).click();
    await page.waitForFunction(() => H.calls('relais.agent.install').some(args => args.modelId === '9b'));
    assert.deepEqual(await last('relais.agent.install'), { modelId: '9b', withMeaning: true });
    assert.equal((await ops('relais.agent.select')).length, 0);
    await model.getByText('Préparation et vérification des fichiers…').waitFor();
    await page.evaluate(() => H.reportInstall('downloading', 2.5e9));
    await model.getByText(/^2,5 Go sur 5 Go · 50\s%$/).waitFor();
    assert.equal(await page.getByRole('progressbar', { name: 'Téléchargement de 9B' }).evaluate(bar => bar.value / bar.max), .5);
    await page.getByRole('button', { name: 'Interrompre le téléchargement de 9B' }).click();
    await page.waitForFunction(() => H.calls('relais.agent.install.cancel').length === 1);
    await page.evaluate(() => H.reportInstall('cancelled', 2.5e9, 'Téléchargement interrompu. Il reprendra où il s’est arrêté.'));
    await model.getByText('Téléchargement interrompu. Il reprendra où il s’est arrêté.').waitFor();
    assert.equal(await page.getByRole('progressbar').count(), 0);
    // A download that fails before the host answers leaves its cause and no phantom progress bar.
    await page.evaluate(() => { H.failEarly = true; });
    await both.uncheck();
    await download.click(); await page.getByRole('dialog').getByRole('button', { name: 'Télécharger', exact: true }).click();
    await model.getByText('Le dépôt du modèle est injoignable.', { exact: true }).waitFor();
    await page.waitForFunction(() => H.calls('relais.agent.install').length === 2);
    assert.deepEqual(await last('relais.agent.install'), { modelId: '9b' });
    assert.equal(await page.getByRole('progressbar').count(), 0);
    assert.equal(await download.isEnabled(), true);
    await download.click(); await page.getByRole('dialog').getByRole('button', { name: 'Télécharger', exact: true }).click();
    await page.waitForFunction(() => H.calls('relais.agent.install').length === 3);
    await page.evaluate(() => H.reportInstall('downloading', 5e9));
    await model.getByText('Vérification de l’empreinte SHA-256…').waitFor();
    await page.evaluate(() => H.reportInstall('installed', 5e9));
    await model.getByText('9B est installé. Il sert aux prochaines questions.', { exact: true }).waitFor();
    await model.locator('.relais-model', { hasText: '9B' }).getByText('Utilisé', { exact: true }).waitFor();
    assert.deepEqual(await inUse.allTextContents(), ['9B']);
    // The search by meaning follows on its own; the model in use does not change. Then its tickets are read in the background.
    assert.equal(await both.isVisible(), false);
    assert.deepEqual(await page.getByRole('button', { name: /^Télécharger (?!via le navigateur)/ }).evaluateAll(buttons => buttons.map(item => item.getAttribute('aria-label'))),
      ['Télécharger Recherche par le sens (0,4 Go)', 'Télécharger Reclasseur BGE (0,6 Go)']);
    await page.evaluate(() => H.reportInstall('downloading', 0.22e9, '', 'sens'));
    await sense.getByText(/^0,2 Go sur 0,4 Go · 50\s%$/).waitFor();
    await page.evaluate(() => H.reportInstall('installed', 0.44e9, '', 'sens'));
    await meaningCard.getByText('La recherche par le sens est installée. Suivez la préparation des titres et des passages dans l’Accueil.', { exact: true }).waitFor();
    assert.deepEqual(await inUse.allTextContents(), ['9B']);
    assert.equal(await sense.getByRole('button', { name: 'Vérifier ou réparer Recherche par le sens' }).count(), 1);
    await meaningCard.getByText(/fiches synchronisées\. 312 \/ 878 résolutions prêtes\. Préparation en cours\.$/).waitFor();
    assert.equal(await page.getByRole('progressbar', { name: 'Résolutions de la bibliothèque locale prêtes pour BGE' }).evaluate(bar => Math.round(bar.value / bar.max * 100)), 36);
    await page.evaluate(() => H.reportVectors({ ready: 640, total: 878, working: false }));
    await meaningCard.getByText(/fiches synchronisées\. 640 \/ 878 résolutions prêtes\.$/).waitFor();
    await page.evaluate(() => H.reportVectors({ ready: 878, total: 878, working: false }));
    await meaningCard.getByText(/fiches synchronisées\. 878 \/ 878 résolutions prêtes\.$/).waitFor();
    assert.equal(await page.getByRole('progressbar').count(), 0);
    assert.equal(await model.locator('.assistant-model-summary').isVisible(), false);
    // Ranking is requested on every turn, independent of the chat model selection.
    const rankingCard = pane.locator('[data-setting=assistant-ranking]');
    await rankingCard.getByRole('heading', { name: 'Reclassement des résultats', exact: true }).waitFor();
    const rerank = rankingCard.getByLabel('Reclasser les souvenirs, tickets et documents', { exact: true });
    assert.equal(await rerank.count(), 0);
    await rankingCard.getByText(/^Le reclassement est demandé à chaque question\./).waitFor();
    await rankingCard.getByText(/il retrouve aussi un incident décrit avec d’autres mots/).waitFor();
    await rankingCard.getByRole('button', { name: 'Télécharger Reclasseur BGE (0,6 Go)' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Télécharger', exact: true }).click();
    assert.deepEqual(await last('relais.agent.install'), { modelId: 'bge-reranker-v2-m3' });
    await page.evaluate(() => H.reportInstall('installed', 635676416, '', 'bge-reranker-v2-m3'));
    await rankingCard.getByText(/^Le reclasseur est installé\./).waitFor();
    assert.deepEqual(await inUse.allTextContents(), ['9B']);
    assert.equal(await rerank.count(), 0, 'Installing the ranker must not restore the retired opt-out.');
    assert.equal(await rankingCard.getByRole('button', { name: 'Utiliser Reclasseur BGE' }).count(), 0);
    await rankingCard.getByRole('button', { name: 'Vérifier ou réparer Reclasseur BGE' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Vérifier / réparer', exact: true }).click();
    assert.deepEqual(await last('relais.agent.install'), { modelId: 'bge-reranker-v2-m3' });
    await page.evaluate(() => H.reportInstall('installed', 635676416, '', 'bge-reranker-v2-m3'));
    await rankingCard.getByRole('button', { name: 'Retirer Reclasseur BGE' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Annuler', exact: true }).click();
    assert.equal((await ops('relais.agent.remove')).length, 0, 'Cancelling component removal must not call the host.');
    await rankingCard.getByRole('button', { name: 'Retirer Reclasseur BGE' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Retirer', exact: true }).click();
    await rankingCard.getByText('Le reclasseur a été retiré de ce poste.', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.agent.remove'), { modelId: 'bge-reranker-v2-m3', confirmed: true });
    assert.deepEqual(await inUse.allTextContents(), ['9B']);
    await rankingCard.getByRole('button', { name: 'Télécharger Reclasseur BGE (0,6 Go)' }).waitFor();
    await page.getByRole('button', { name: 'Utiliser 4B' }).click();
    await model.getByText('4B sert aux prochaines questions.', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.agent.select'), { modelId: '4b' });
    await page.getByRole('button', { name: 'Utiliser 9B' }).waitFor();
    await model.getByRole('button', { name: 'Importer un GGUF ou un ZIP…' }).click();
    await page.waitForFunction(() => H.calls('relais.agent.import').length === 1);
    // Offline and live drafting now share the KBZA recall preference.
    const sourceCard = pane.locator('[data-setting=assistant-source]');
    assert.equal(await sourceCard.getByLabel('Source d’une nouvelle conversation').inputValue(), 'auto');
    const installation = sourceCard.getByLabel('Installation GLPI des fiches conservées');
    assert.deepEqual(await installation.locator('option').allTextContents(), ['portail-a.exemple.test', 'portail-b.exemple.test']);
    await installation.selectOption('https://portail-b.exemple.test/');
    await sourceCard.getByText('Préférence enregistrée sur ce poste.', { exact: true }).waitFor();
    const writer = sourceCard.getByLabel('Rédiger la réponse hors connexion avec le modèle local');
    assert.equal(await writer.count(), 0);
    // The sheets of the application complete the tickets unless they are refused.
    const sheetsField = sourceCard.locator('[data-setting=assistant-sheets]').getByLabel('Fiches intégrées');
    assert.equal(await sheetsField.isChecked(), true);
    await sheetsField.uncheck();
    const reasoningCard = pane.locator('[data-setting=assistant-reasoning]');
    await reasoningCard.getByLabel('Raisonnement', { exact: true }).selectOption('deep');
    await reasoningCard.getByLabel('Calcul du routeur d’intentions').selectOption('npu');
    await reasoningCard.getByText('Moteur utilisé : CPU · .NET', { exact: true }).waitFor();
    await reasoningCard.getByText('Machine synthétique', { exact: true }).waitFor();
    assert.deepEqual(await page.evaluate(() => ['installation', 'use-model', 'sheets', 'reasoning', 'decision-mode', 'source'].map(name => localStorage.getItem('glpi-pilot:relais:' + name))),
      ['https://portail-b.exemple.test/', null, 'off', 'deep', 'npu', null]);
    // The test bench replays the loaded questions with the chosen model and reasoning, then hands over its report.
    const bench = pane.locator('[data-setting=assistant-bench]');
    await bench.getByRole('heading', { name: 'Banc d’essai de l’assistant' }).waitFor();
    assert.equal(await bench.getByRole('button', { name: 'Lancer le banc' }).isDisabled(), true);
    await bench.getByRole('button', { name: 'Questions de démarrage' }).click();
    await bench.getByText('2 questions prêtes · Questions de démarrage', { exact: true }).waitFor();
    const documentSearch = pane.locator('[data-setting=assistant-documents]').getByLabel('Chercher dans les documents', { exact: true });
    await documentSearch.uncheck();
    await bench.getByRole('button', { name: 'Lancer le banc (2 questions)' }).click();
    await bench.getByText('Banc terminé · 1 réussie, 1 échouée, 0 erreur sur 2 · durée médiane 3,2 s · 1 réponse sans solution documentée', { exact: true }).waitFor();
    assert.deepEqual(await last('relais.bench.start'), { modelId: '4b', reasoning: 'deep', includeTexts: false, sheets: false, documents: false, rerank: true, thinking: 'auto', temperature: null });
    await bench.getByText('outil : attendu modules, obtenu search', { exact: true }).waitFor();
    assert.deepEqual(await bench.locator('.relais-bench-row .badge').allTextContents(), ['Réussie', 'Échouée', 'Sans solution documentée']);
    await bench.getByRole('button', { name: 'Copier le rapport à transmettre' }).click();
    await bench.getByText('Rapport copié dans le presse-papiers.', { exact: true }).waitFor();
    assert.equal((await last('app.copy')).text, '{"format":"glpi-aipilot-banc/1"}');
    await bench.getByRole('button', { name: 'Enregistrer le rapport…' }).click();
    await bench.getByText('Rapport enregistré : C:/Bureau/rapport-a-transmettre.json', { exact: true }).waitFor();
    // The same questions over the tickets kept on this workstation, without GLPI: each row says what its answer comes from.
    await bench.getByLabel('Où poser les questions').selectOption({ label: 'Bibliothèque locale' });
    await bench.getByRole('button', { name: 'Lancer le banc (2 questions)' }).click();
    await bench.getByText('1,4 s · réponse rédigée par le modèle (tickets)', { exact: true }).waitFor();
    await bench.getByText('Banc terminé · 1 réussie, 1 échouée', { exact: false }).waitFor();
    assert.deepEqual(await last('relais.bench.start'), { modelId: '4b', reasoning: 'deep', includeTexts: false, source: 'cache', sheets: false, documents: false, rerank: true, thinking: 'auto', temperature: null });
    await documentSearch.check();
    // The search of Réglages finds the assistant settings.
    await page.getByRole('combobox', { name: 'Rechercher un réglage', exact: true }).fill('banc essai');
    await page.locator('#cfg-search-list [role=option]', { hasText: 'Banc d’essai de l’assistant' }).first().waitFor();
    for (const [words, label] of [['recherche sens', 'Recherche par le sens'], ['fiches integrees', 'Fiches intégrées de l’assistant'], ['reclasser souvenirs', 'Reclassement des résultats']]) {
      await page.getByRole('combobox', { name: 'Rechercher un réglage', exact: true }).fill(words);
      await page.locator('#cfg-search-list [role=option]', { hasText: label }).first().waitFor();
    }
    assert.deepEqual(await page.evaluate(() => H.notices), []);

    // A settings page can reopen while the download ends and the ticket library is still being read. Its older
    // status snapshot must never bring back a ghost download that disables every model button.
    await page.evaluate(async () => {
      H.unmount?.();
      H.downloadState = { engineInstalled: true, modelId: '2b', models: [
        { id: '2b', name: '2B', installed: false, downloadBytes: 1.3e9, issue: 'Fichier incomplet : réparez-le pour l’utiliser.' },
        { id: '4b', name: '4B', installed: false, downloadBytes: 2.7e9 }
      ], meaning: { id: 'sens', name: 'Recherche par le sens', installed: false, downloadBytes: 0.44e9, engineInstalled: true },
        install: { modelId: '2b', state: 'downloading', received: 0, total: 1.3e9 } };
      H.holdModelStatus = false; H.modelStatusReplies = [];
      H.downloadReport = (state, id, message = '') => {
        const model = id === 'sens' ? H.downloadState.meaning : H.downloadState.models.find(item => item.id === id);
        const event = { modelId: id, state, received: state === 'installed' ? model.downloadBytes : 0, total: model.downloadBytes, message };
        H.downloadState.install = event;
        if (state === 'installed') { model.installed = true; model.issue = ''; if (id !== 'sens') H.downloadState.modelId = id; }
        H.emit('relais.agent.install.progress', event);
      };
      const library = new Promise(resolve => { H.releaseDownloadLibrary = () => resolve({ installations: [] }); });
      const backend = (op, args) => {
        if (op === 'relais.agent.status') {
          const snapshot = structuredClone(H.downloadState);
          return H.holdModelStatus ? new Promise(resolve => H.modelStatusReplies.push(() => resolve(snapshot))) : snapshot;
        }
        if (op === 'library.relais.status') return library;
        if (op === 'relais.agent.install') return { started: true, modelId: args.modelId };
        return {};
      };
      const { createAssistantSettings } = await import('/js/pages/assistant-settings.js');
      const controller = new AbortController(), root = H.root();
      const settings = createAssistantSettings({ api: H.api(backend), signal: controller.signal, navigate() {}, state: { session: {} } });
      root.append(...settings.cards); H.downloadSettingsLoaded = settings.load();
      H.unmount = () => { controller.abort(); settings.dispose(); H.unmount = null; };
    });
    const downloads = page.locator('.page-content');
    await downloads.getByText('Préparation et vérification des fichiers…').waitFor();
    await page.evaluate(async () => {
      H.downloadReport('failed', '2b', 'Le dépôt a refusé la connexion.');
      H.releaseDownloadLibrary(); await H.downloadSettingsLoaded;
    });
    await downloads.getByText('Le dépôt a refusé la connexion.', { exact: true }).waitFor();
    assert.equal(await downloads.getByRole('progressbar').count(), 0);
    assert.equal(await downloads.getByText('Utilisé', { exact: true }).count(), 0);
    assert.equal(await downloads.getByRole('button', { name: 'Télécharger 4B (2,7 Go)' }).isEnabled(), true);
    // A damaged file is repairable, and even the currently used model has a real verification action.
    await downloads.getByRole('button', { name: 'Réparer 2B (1,3 Go)' }).click();
    await page.getByRole('dialog', { name: 'Réparer 2B ?' }).getByRole('button', { name: 'Réparer', exact: true }).click();
    assert.deepEqual(await last('relais.agent.install'), { modelId: '2b', withMeaning: true });
    await page.evaluate(() => H.downloadReport('installed', '2b'));
    await downloads.getByRole('button', { name: 'Vérifier ou réparer 2B' }).click();
    await page.getByRole('dialog').getByText(/Le fichier présent est vérifié par son empreinte SHA-256/).waitFor();
    await page.getByRole('dialog').getByRole('button', { name: 'Vérifier / réparer', exact: true }).click();
    assert.deepEqual(await last('relais.agent.install'), { modelId: '2b' });
    // Verification can discover a bad hash and then fail to fetch its replacement: the old installed badge must disappear.
    await page.evaluate(() => {
      Object.assign(H.downloadState.models[0], { installed: false, issue: 'Empreinte invalide : réparez-le pour l’utiliser.' });
      H.downloadReport('failed', '2b', 'Le remplacement ne peut pas être téléchargé.');
    });
    await downloads.getByRole('button', { name: 'Réparer 2B (1,3 Go)' }).waitFor();
    await downloads.getByText('Le remplacement ne peut pas être téléchargé.', { exact: true }).waitFor();
    assert.equal(await downloads.getByText('Utilisé', { exact: true }).count(), 0);
    // An older successful model read must not overwrite the following semantic download's failure.
    await page.evaluate(() => {
      H.holdModelStatus = true; H.downloadReport('installed', '2b');
      H.downloadReport('downloading', 'sens'); H.downloadReport('failed', 'sens', 'Recherche par le sens : connexion interrompue.');
      H.modelStatusReplies.pop()(); H.modelStatusReplies.shift()();
    });
    await downloads.getByText('Recherche par le sens : connexion interrompue.', { exact: true }).waitFor();
    assert.equal(await downloads.getByRole('progressbar').count(), 0);
    assert.equal(await downloads.getByRole('button', { name: 'Télécharger Recherche par le sens (0,4 Go)' }).isEnabled(), true);
    // Readbacks may also finish out of order: the later state wins, including the semantic model's installed flag.
    await page.evaluate(() => {
      H.downloadReport('installed', '2b'); H.downloadReport('installed', 'sens');
      H.modelStatusReplies.pop()();
    });
    await downloads.getByText('La recherche par le sens est installée. Suivez la préparation des titres et des passages dans l’Accueil.', { exact: true }).waitFor();
    await page.evaluate(async () => { H.modelStatusReplies.shift()(); await Promise.resolve(); await Promise.resolve(); });
    assert.equal(await downloads.getByRole('button', { name: 'Vérifier ou réparer Recherche par le sens' }).isEnabled(), true);
    assert.equal(await downloads.getByRole('button', { name: 'Télécharger Recherche par le sens (0,4 Go)' }).count(), 0);
    assert.equal(await downloads.getByText('Utilisé', { exact: true }).count(), 1);

    // ----- GLPI in real time, technician -----
    function setupLive([ALONE, initiallyConnected]) {
      let live = initiallyConnected, token = 0;
      const talk = (kind, answer, label) => ({ conversationId: 'conv', answer, talk: kind, steps: [{ tool: 'talk', label }], sources: [], stopReason: 'conversation', hasMore: false });
      // What the model writes from what it read in GLPI: [n] names the n-th point, a ticket or a sheet of the application.
      const written = { conversationId: 'conv', mode: 'written', mark: '', hasMore: false, stopReason: '', observedAt: '2026-03-02T09:30:00Z', unverified: ['Réglages > Bac'],
        answer: 'Le galet était usé [1].\n1. Ouvrez le capot.\n2. Remplacez le galet [1], puis essuyez le rouleau [2] depuis Réglages > Bac.',
        sources: [{ key: 'S1', label: 'Ticket #42 · Bourrage', text: 'Galet <b>usé</b> remplacé, impression vérifiée le jour même.', ticketId: '42', verifiedSolution: true }],
        points: [{ sourceKey: 'S1', quote: 'Galet <b>usé</b> remplacé, impression vérifiée', also: [] },
          { sourceKey: 'fiche:3', quote: '', also: [], sheet: { title: 'Nettoyer une imprimante', text: 'Essuyez le rouleau.' } }],
        steps: [{ tool: 'solutions', label: 'Vérification dans GLPI des solutions conservées sur ce poste' }, { tool: 'answer', label: 'Rédaction à partir de 1 solution et de 1 fiche intégrée' }] };
      const stops = { Budget: { stopReason: 'steps', toolsUsed: 3, toolBudget: 3 }, Temps: { stopReason: 'time', toolsUsed: 2, toolBudget: 6 },
        Boucle: { stopReason: 'loop', toolsUsed: 1, toolBudget: 3 }, Fini: { stopReason: 'finish', toolsUsed: 2, toolBudget: 3 }, Rapide: { stopReason: 'done', toolsUsed: 1, toolBudget: 1 } };
      H.live = async (op, args, { signal } = {}) => {
        if (op === 'relais.agent.status') return { available: live, reach: H.reach, canConnect: !live, installation: 'https://glpi.exemple.test/', profile: { active: 'tech' }, engineInstalled: true,
          modelId: '4b', models: [{ id: '4b', name: '4B', installed: true }], meaning: { id: 'sens', name: 'Recherche par le sens', installed: false, downloadBytes: 0.44e9 } };
        if (op === 'library.relais.status') return { installations: [], installed: false, model: '' };
        if (op === 'relais.agent.connect') { live = true; return { available: true, session: { cachedSource: false, revision: 1 } }; }
        if (op === 'collect.connect') return {};
        if (op === 'relais.agent.recover' && H.recover) return H.recover(args);
        if (op === 'library.relais.action.prepare') {
          if (args.question === 'Ferme le ticket #42') return { state: 'preview', ticketKey: 'ticket42', message: 'Aperçu de la clôture.',
            preview: { token: 'jeton-' + ++token, text: 'Ticket 42 — Nouveau → Clos', expiresAt: new Date(Date.now() + 60000).toISOString() } };
          if (args.question === 'Commente ce ticket : essai') return { state: 'form', ticketKey: 'ticket42', ticketId: '42', message: 'Le formulaire de suivi est à remplir dans GLPI.' };
          return { state: 'search' };
        }
        if (op === 'relais.agent.ask') {
          H.emit('relais.agent.progress', { requestId: 'ancienne', label: 'ANCIENNE OPÉRATION' });
          H.emit('relais.agent.progress', { requestId: args.requestId, label: 'Lecture native de la liste' });
          if (args.question === 'attente') return H.hold(signal);
          if (args.question === 'Erreur') throw new Error('Le moteur local ne répond pas.');
          if (args.question === 'FAQ sans rédaction') return { conversationId: 'faq', draftIssue: 'Le moteur de rédaction est absent.', sources: [
            { key: 'S1', label: 'FAQ GLPI · Imprimante USB inactive', text: 'Rebranchez le câble USB.', ticketId: '', url: '', verifiedSolution: true },
            { key: 'S2', label: 'Ticket #45', text: 'Solution réservée', ticketId: '45', url: 'https://glpi.test/45', verifiedSolution: true },
            { key: 'S3', label: 'FAQ GLPI · Brouillon', text: 'Article non vérifié', ticketId: '', url: '', verifiedSolution: false },
            { key: 'S4', label: 'Document interne', text: 'Document interne', ticketId: '', url: '', verifiedSolution: true }] };
          if (args.question === 'Observations seules' || args.question === 'Synthèse refusée' || args.question === 'Périmètre non vérifié' || args.question.startsWith('Problème de VPN')) {
            const excerpt = (key, ticketId, event, extra = {}) => ({ key, ticketId, label: 'Sujet nominatif ' + ticketId,
              verifiedSolution: true, text: 'Intervention ' + ticketId + ' · contact@exemple.test',
              context: { event, author: 'Auteur fictif', problem: 'Constat confidentiel' }, ...extra });
            const similar = [{ key: 'S6', ticket: { id: '49' }, title: 'Sujet nominatif 49', passages: [{ section: 'Description du ticket', texte: 'Observation confidentielle' }] }];
            if (args.question === 'Problème de VPN après précision') return { conversationId: 'vpn-repli', readingsVerified: true,
              draftIssue: 'Impossible de valider la rédaction. Elle attribuait une intervention non vérifiée à l’assistant.',
              consultation: { searches: 1, read: 1 }, similar };
            if (args.question === 'Observations seules') return { conversationId: 'refus', draftIssue: 'Référence non vérifiable.', readingsVerified: true,
              consultation: { searches: 7, read: 9, closedRead: 6, activeRead: 3, closedWithSolution: 1, administrativeClosures: 3 }, similar };
            return { conversationId: 'refus', draftIssue: 'Synthèse impossible à vérifier.', readingsVerified: args.question === 'Synthèse refusée',
              consultation: { searches: 1, read: 4, closedRead: 4, activeRead: 0, contentCompared: 220, contentCandidates: 6, contentTextCandidates: 4, contentOverlap: 3 },
              sources: [excerpt('S1', '45', 'Suivi'), excerpt('S2', '45', 'Tâche'), excerpt('S3', '46', 'Tâche'),
                excerpt('S4', '47', 'Solution', { administrativeClosure: true }), excerpt('S5', '48', 'Solution', { verifiedSolution: false })],
              similar: [...similar, { key: 'S7', ticket: { id: '45' }, title: 'Doublon' },
                { key: 'S4', ticket: { id: '47' }, title: 'Même clôture, sans indicateur' }],
              points: ['S1', 'S2', 'S3', 'S4'].map(sourceKey => ({ sourceKey })) };
          }
          if (args.question === 'Tickets ouverts') await new Promise(resolve => { H.finishRead = resolve; });
          if (stops[args.question]) return { conversationId: 'stop', answer: 'Réponse ' + args.question, steps: [], sources: [], hasMore: false, ...stops[args.question] };
          if (args.question === 'explique le DNS') return args.search ? talk('salutation', 'Recherche faite.', 'Recherche demandée')
            : { ...talk('salutation', 'Je ne dispose pas d’une source vérifiée suffisante pour répondre à cette question.', 'Message de conversation : GLPI n’est pas consulté'), searchable: true };
          if (args.question === 'salut') return talk('salutation', 'Bonjour ! Quel problème rencontrez-vous ?', 'Message de conversation : GLPI n’est pas consulté');
          if (args.question === 'ça marche pas') return talk('describe', 'De quoi s’agit-il ?', 'Message sans appareil, logiciel ni symptôme : GLPI n’est pas consulté');
          if (args.question === 'Bourrage papier') return new Promise(resolve => {
            H.emit('relais.agent.progress', { requestId: args.requestId, tool: 'stage', label: 'J’écris' });
            H.emit('relais.answer.text', { requestId: args.requestId, text: 'Le galet était' });
            H.finishWriting = () => resolve(structuredClone(written));
          });
          if (args.question === 'Mon traceur ne fonctionne plus') return { ...written, mode: 'advice', mark: ALONE, answer: 'Vérifiez le câble, puis redémarrez le traceur.', sources: [], points: [], unverified: [],
            similar: [{ key: 'S7', ticket: { id: '77', url: '' }, title: 'Traceur muet', date: null }] };
          if (args.question === 'Suite') return { conversationId: 'conv', answer: 'Objets observés.', steps: [{ tool: 'modules', label: 'Lecture des modules' }], sources: [],
            hasMore: false, stopReason: 'steps', toolsUsed: 6, toolBudget: 6, action: { state: 'clarify', message: 'Choisir le ticket à modifier.' },
            workspace: { page: 'data', panel: 'objects', label: 'Objets GLPI' } };
          return { conversationId: 'conv', observedAt: '2026-03-02T09:30:00Z', hasMore: true,
            answer: 'Deux tickets ouverts [S2]. Le ticket 42 est clos.\n\n« Galet remplacé, impression vérifiée » [S1]',
            steps: [{ tool: 'search', label: 'Lecture native de la liste' }], stopReason: 'finish', toolsUsed: 2, toolBudget: 6, strategy: { backend: 'CPU · .NET' },
            sources: [{ key: 'S1', label: 'Ticket #42', text: '<img src=x onerror=alert(1)> Galet remplacé, impression vérifiée le jour même.', ticketId: '42', verifiedSolution: true },
              { key: 'S2', label: 'Recherche GLPI · tickets ouverts', text: '2 tickets ouverts.' },
              ...[43, 44, 45, 46].map(id => ({ key: 'S' + (id - 40), label: 'Ticket #' + id, text: 'Ticket fictif ' + id + '.', ticketId: String(id) }))] };
        }
        if (op === 'relais.ticket.create.prepare') {
          if (!H.formReady) throw new Error('Aucun formulaire natif de création utilisable.');
          return { token: 'preview-1', title: args.title, description: args.description, fields: [], expiresAt: new Date(Date.now() + 60000).toISOString() };
        }
        if (op === 'relais.ticket.create.cancel') return { cancelled: true };
        if (op === 'app.copy') return { copied: true };
        if (op === 'workplace.actions.confirm') return { state: 'verified', message: 'Clôture vérifiée par GLPI.' };
        if (op === 'workplace.actions.invalidate' || op === 'relais.agent.open' || op === 'workplace.ticket.browser') return {};
        throw new Error('Opération inattendue : ' + op);
      };
    }
    await page.evaluate(setupLive, [ALONE, false]);
    await page.evaluate(() => H.mount(H.live));
    // Choose live explicitly when no GLPI session is open; the saved automatic choice allows local conversation.
    await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'GLPI en direct' }).click();
    assert.equal(await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'GLPI en direct' }).getAttribute('aria-pressed'), 'true');
    assert.equal(await page.locator('.assistant-state').innerText(), 'Session GLPI à ouvrir');
    await page.getByRole('button', { name: 'Se connecter à GLPI' }).click();
    await input.waitFor();
    assert.equal(await page.locator('.assistant-state').innerText(), 'Session GLPI ouverte');
    assert.equal(await page.locator('.assistant-model-link .assistant-component-state').textContent(), '4B');
    await page.getByRole('heading', { name: 'Interroger GLPI en direct' }).waitFor();
    await noStarterQuestions();
    // A model without the search by meaning: one quiet line of the empty page offers it, and leads to its settings.
    await page.getByText('Le modèle a besoin de BGE. Pour l’utiliser, ajoutez la recherche par le sens (0,4 Go).', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'ajoutez la recherche par le sens (0,4 Go)' }).click();
    assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { page: 'settings', params: { section: 'assistant', setting: 'assistant-meaning' } });
    await input.fill('Tickets ouverts'); await input.press('Enter');
    await page.locator('.assistant-msg.is-pending .assistant-step', { hasText: 'Lecture native de la liste' }).waitFor();
    assert.equal(await page.getByText('ANCIENNE OPÉRATION').count(), 0);
    await page.evaluate(() => H.finishRead()); await settled();
    reply = replies.last();
    assert.deepEqual({ ...(await last('relais.agent.ask')), historyConversationId: '', requestId: '' },
      { question: 'Tickets ouverts', audience: 'tech', conversationId: '', sheets: false, memory: true, learn: true, history: true, documents: true, rerank: true, useModel: true, historyConversationId: '', requestId: '', modelId: '4b', reasoning: 'deep', decisionMode: 'npu', thinking: 'auto', temperature: null });
    assert.equal(await reply.locator('.assistant-answer').innerText(), 'Deux tickets ouverts 2. Le ticket 42 est clos.');
    assert.equal(await reply.locator('.assistant-quote q').innerText(), 'Galet remplacé, impression vérifiée');
    const live = reply.locator('article.assistant-source');
    assert.equal(await live.count(), 6);
    assert.equal(await reply.getByRole('heading', { name: 'Sources · 6' }).count(), 1);
    assert.deepEqual(await live.evaluateAll(nodes => nodes.map(node => node.hidden)), [false, false, false, false, true, true]);
    assert.equal(await live.first().locator('.assistant-source-title').innerText(), 'Ticket #42');
    assert.equal(await live.first().getByText('Solution documentée', { exact: true }).count(), 1);
    assert.equal(await live.first().locator('mark').innerText(), 'Galet remplacé, impression vérifiée');
    assert.match(await live.first().locator('.assistant-passage').innerText(), /^<img src=x onerror=alert\(1\)> Galet/);
    assert.match(await live.first().locator('.assistant-meta').innerText(), /^Solution documentée\s*GLPI en direct · /);
    await reply.getByRole('button', { name: 'Afficher les 2 autres sources' }).click();
    assert.deepEqual(await live.evaluateAll(nodes => nodes.map(node => node.hidden)), [false, false, false, false, false, false]);
    // The button is gone: the keyboard goes on with the first source it revealed.
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Source 5');
    await reply.locator('.assistant-answer').getByRole('button', { name: 'Source 2' }).click();
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Source 2');
    await live.first().getByRole('button', { name: 'Ouvrir dans GLPI' }).click();
    await page.waitForFunction(() => H.calls('relais.agent.open').length === 1);
    assert.deepEqual(await last('relais.agent.open'), { conversationId: 'conv', key: 'S1', passage: 'Galet remplacé, impression vérifiée' });
    assert.equal(await live.nth(1).getByRole('button', { name: 'Ouvrir dans GLPI' }).count(), 1);
    assert.equal(await reply.locator('.assistant-note').count(), 0);
    await reply.locator('details.assistant-trace summary').click();
    await reply.getByText('Arrêt : Le modèle a jugé les observations suffisantes.', { exact: true }).waitFor();
    await reply.getByText(/^Observé dans GLPI le /).waitFor();
    // The next page of results continues the same conversation with the reasoning and router chosen in Réglages.
    count = await replies.count();
    await reply.getByRole('button', { name: 'Voir la suite' }).click(); await replies.nth(count).waitFor(); await settled();
    assert.deepEqual({ ...(await last('relais.agent.ask')), historyConversationId: '', requestId: '' },
      { question: 'Suite', audience: 'tech', conversationId: 'conv', sheets: false, memory: true, learn: true, history: true, documents: false, plain: true, rerank: true, useModel: true, historyConversationId: '', requestId: '', modelId: '4b', reasoning: 'deep', decisionMode: 'npu', thinking: 'auto', temperature: null });
    assert.equal(await page.locator('.assistant-msg.is-operator').last().innerText(), 'Voir la suite');
    reply = replies.nth(count);
    assert.equal(await reply.locator('.assistant-note').innerText(), 'Recherche arrêtée après 6 opérations : limite de 6 opérations de ce mode de raisonnement. La réponse peut être incomplète.');
    await reply.getByText('Choisir le ticket à modifier.', { exact: true }).waitFor();
    await reply.getByRole('button', { name: 'Ouvrir « Objets GLPI »' }).click();
    assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { page: 'data', params: { panel: 'objects' } });
    // A write is previewed, withdrawn when the question changes, and confirmed once only.
    reply = await ask('Ferme le ticket #42');
    const commit = reply.getByRole('button', { name: 'Confirmer cette modification dans GLPI', exact: true });
    await commit.waitFor();
    assert.equal(await reply.locator('pre.assistant-preview').innerText(), 'Ticket 42 — Nouveau → Clos');
    assert.equal((await ops('workplace.actions.confirm')).length, 0);
    await input.fill('F');
    await reply.getByText('Aperçu retiré.', { exact: true }).waitFor();
    assert.equal(await commit.isDisabled(), true);
    assert.deepEqual(await last('workplace.actions.invalidate'), { token: 'jeton-1' });
    reply = await ask('Ferme le ticket #42');
    const confirmOnce = reply.locator('.assistant-row .button.primary');
    await confirmOnce.evaluate(node => { node.click(); node.click(); });
    await reply.getByText('Clôture vérifiée par GLPI.', { exact: true }).waitFor();
    // The receipt hides the button; a late click on it still sends nothing.
    await confirmOnce.evaluate(node => node.click());
    await page.waitForTimeout(100);
    assert.deepEqual(await ops('workplace.actions.confirm'), [{ ticketKey: 'ticket42', token: 'jeton-2', confirmed: true }]);
    reply = await ask('Commente ce ticket : essai');
    await reply.getByText('Le formulaire de suivi est à remplir dans GLPI.', { exact: true }).waitFor();
    await reply.getByRole('button', { name: 'Ouvrir le formulaire GLPI' }).click();
    await page.waitForFunction(() => H.calls('workplace.ticket.browser').length === 1);
    assert.deepEqual(await last('workplace.ticket.browser'), { ticketKey: 'ticket42' });
    count = await replies.count();
    await reply.getByRole('button', { name: 'Relire le formulaire ouvert' }).click(); await replies.nth(count).waitFor(); await settled();
    const reread = await last('library.relais.action.prepare');
    assert.equal(reread.inspectOpen, true); assert.equal(reread.expectedTicketId, '42');
    // Courtesy and a message naming nothing read nothing in GLPI: a plain reply, no source, no search step, the stop said plainly.
    for (const [question, answer, step] of [['salut', 'Bonjour ! Quel problème rencontrez-vous ?', 'Message de conversation : GLPI n’est pas consulté'],
      ['ça marche pas', 'De quoi s’agit-il ?', 'Message sans appareil, logiciel ni symptôme : GLPI n’est pas consulté']]) {
      reply = await ask(question);
      assert.equal(await reply.locator('.assistant-answer').innerText(), spaced(answer));
      assert.equal(await reply.locator('article.assistant-source, .assistant-quote, .assistant-note, .assistant-suggestions, .assistant-advice-mark').count(), 0);
      await reply.locator('details.assistant-trace summary').click();
      assert.deepEqual(await reply.locator('details.assistant-trace li').allTextContents(), [step]);
      await reply.getByText('Arrêt : Réponse sans consulter GLPI.', { exact: true }).waitFor();
      assert.equal(await reply.getByText(/^Observé dans GLPI le /).count(), 0);
    }
    // Under strict evidence a message taken for conversation that no source answers may be searched as a question.
    reply = await ask('explique le DNS');
    assert.deepEqual(await reply.locator('.assistant-suggestions button').allTextContents(), ['Chercher dans les sources', 'Créer une demande', 'Reformuler']);
    count = await replies.count();
    await reply.getByRole('button', { name: 'Chercher dans les sources' }).click(); await replies.nth(count).waitFor(); await settled();
    assert.equal((await last('relais.agent.ask')).search, true);
    assert.equal(await replies.nth(count).locator('.assistant-answer').innerText(), spaced('Recherche faite.'));
    assert.equal(await replies.nth(count).locator('.assistant-suggestions').count(), 0);
    // A question: the text as it is written, then its sources read in GLPI and the sheets of the application.
    count = await replies.count();
    await input.fill('Bourrage papier'); await input.press('Enter');
    reply = replies.nth(count);
    await reply.locator('.assistant-written.is-writing').waitFor();
    assert.equal(await reply.locator('.assistant-written.is-writing').innerText(), 'Le galet était');
    assert.equal(await reply.locator('.assistant-step').innerText(), 'J’écris');
    await page.evaluate(() => H.finishWriting()); await settled();
    assert.deepEqual(await reply.locator('.assistant-written > *').evaluateAll(nodes => nodes.map(node => node.tagName)), ['P', 'OL']);
    assert.deepEqual(await reply.locator('.assistant-doubt').allTextContents(), ['Réglages > Bac']);
    assert.equal(await reply.locator('.assistant-note').innerText(), 'À vérifier : ne figure pas dans les sources : « Réglages > Bac ».');
    assert.deepEqual(await reply.locator('article.assistant-source').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label'))), ['Source 1', 'Source 2 · fiche intégrée']);
    const writtenCard = reply.locator('article.assistant-source').first();
    assert.equal(await writtenCard.locator('mark').innerText(), 'Galet <b>usé</b> remplacé, impression vérifiée');
    assert.match(await writtenCard.locator('.assistant-meta').innerText(), /^Solution documentée\s*GLPI en direct · /);
    await reply.locator('.assistant-written').getByRole('button', { name: 'Source 2' }).click();
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Source 2 · fiche intégrée');
    await writtenCard.getByRole('button', { name: 'Ouvrir dans GLPI' }).click();
    await page.waitForFunction(() => H.calls('relais.agent.open').length === 2);
    assert.deepEqual(await last('relais.agent.open'), { conversationId: 'conv', key: 'S1', passage: 'Galet <b>usé</b> remplacé, impression vérifiée' });
    await reply.locator('details.assistant-trace').filter({ hasText: 'Ce que j’ai fait' }).locator('summary').click();
    assert.equal(await reply.locator('details.assistant-trace').filter({ hasText: 'Ce que j’ai fait' }).locator('li').count(), 2);
    await reply.getByText(/^Observé dans GLPI le /).waitFor();
    count = await replies.count();
    await reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button', { name: 'Chercher une autre piste' }).click(); await replies.nth(count).waitFor(); await settled();
    assert.deepEqual({ ...(await last('relais.agent.ask')), historyConversationId: '', requestId: '' },
      { question: 'Ça n’a pas suffi.', audience: 'tech', conversationId: 'conv', sheets: false, memory: true, learn: true, history: true, documents: true, rerank: true, useModel: true, historyConversationId: '', requestId: '', modelId: '4b', reasoning: 'deep', decisionMode: 'npu', thinking: 'auto', temperature: null });
    // Nothing found: general advice, said to be one, without any source, and what can be done next.
    reply = await ask('Mon traceur ne fonctionne plus');
    assert.equal(await reply.getByRole('note').innerText(), spaced(ALONE));
    assert.equal(await reply.locator('.assistant-advice-mark + .assistant-written').innerText(), 'Vérifiez le câble, puis redémarrez le traceur.');
    assert.equal(await reply.locator('article.assistant-source, .assistant-quote').count(), 0);
    assert.deepEqual(await reply.getByRole('group', { name: 'Suites possibles' }).getByRole('button').allTextContents(), ['Créer une demande', 'Reformuler']);
    assert.equal(await reply.locator('.assistant-similar h4').innerText(), 'TICKETS PROCHES, NON RETENUS · 1');
    await reply.getByRole('button', { name: '#77 · Traceur muet' }).click();
    await page.waitForFunction(() => H.calls('relais.agent.open').length === 3);
    assert.deepEqual(await last('relais.agent.open'), { conversationId: 'conv', key: 'S7' });
    async function checkDrafts() {
      // A failed synthesis authorizes neither a solution badge nor disclosure of raw ticket data.
      let reply = await ask('Périmètre non vérifié');
      assert.equal(await reply.locator('.assistant-leads, .assistant-source').count(), 0);
      assert.match(await reply.textContent(), /aucun extrait vérifiable ne peut être affiché/);
      assert.doesNotMatch(await reply.textContent(), /Auteur fictif|Sujet nominatif|contact@exemple\.test|extraits à vérifier/);
      reply = await ask('Problème de VPN après précision');
      await reply.getByText('Pistes GLPI disponibles', { exact: true }).waitFor();
      assert.equal(await reply.locator('details.assistant-trace').filter({ hasText: 'Pourquoi la synthèse' }).evaluate(node => node.open), false);
      assert.equal(await reply.locator('article.assistant-source').count(), 0);
      const n = await page.evaluate(() => H.calls('relais.agent.ask').length);
      await reply.getByRole('button', { name: 'Préciser le symptôme' }).click();
      assert.equal(await input.evaluate(node => document.activeElement === node), true);
      assert.equal(await page.evaluate(() => H.calls('relais.agent.ask').length), n);
      await ask('Le VPN est connecté mais aucun accès à la ressource');
      assert.equal((await last('relais.agent.ask')).conversationId, 'vpn-repli');
      reply = await ask('Observations seules');
      const observation = reply.locator('.assistant-leads > details');
      assert.equal(await observation.count(), 1);
      assert.doesNotMatch(await reply.textContent(), /Observation confidentielle|Sujet nominatif|Solution documentée/);
      assert.match(await reply.locator('.assistant-receipt').textContent(), /3 clôtures administratives écartées/);
      assert.equal(await reply.getByRole('button', { name: 'Relancer la recherche et la rédaction' }).count(), 1);
      await observation.locator('summary').press('Enter');
      await observation.locator('.assistant-source').waitFor();
      assert.match(await observation.innerText(), /Observation confidentielle/);
      await observation.getByRole('button', { name: 'Ouvrir dans GLPI' }).click();
      assert.deepEqual(await last('relais.agent.open'), { conversationId: 'refus', key: 'S6', passage: '' });
      reply = await ask('Synthèse refusée');
      const leads = reply.locator('.assistant-leads');
      const leadRows = leads.locator(':scope > details');
      assert.equal(await leadRows.count(), 4);
      assert.deepEqual(await leads.locator('summary strong').allTextContents(), ['Ticket #45 · Suivi', 'Ticket #46 · Tâche', 'Ticket #48 · Rubrique Solution', 'Ticket #49']);
      assert.equal(await reply.locator('.assistant-source').count(), 0);
      assert.doesNotMatch(await reply.textContent(), /Auteur fictif|Sujet nominatif|contact@exemple\.test|Constat confidentiel|Solution documentée/);
      assert.match(await reply.locator('.assistant-receipt').textContent(), /4 tickets proposés par mots, dont 3 également proposés par BGE/);
      const firstLead = leadRows.first(), firstToggle = firstLead.locator(':scope > summary');
      await firstToggle.press('Enter');
      await firstLead.locator('.assistant-source').waitFor();
      assert.equal(await firstLead.locator('.assistant-report').evaluate(node => node.open), false);
      assert.match(await firstLead.locator('.assistant-passage').first().innerText(), /Intervention 45/);
      assert.equal(await firstLead.getByRole('button', { name: 'Ouvrir dans GLPI' }).count(), 1);
      await firstLead.locator('.assistant-report summary').click();
      await leadRows.last().locator(':scope > summary').click();
      await leadRows.last().locator('.assistant-source').waitFor();
      assert.equal(await firstLead.locator('.assistant-report').evaluate(node => node.open), true);
      await firstToggle.press('Enter');
      await firstLead.locator('.assistant-source').waitFor({ state: 'detached' });
      assert.doesNotMatch(await firstLead.textContent(), /contact@exemple\.test/);
      await firstToggle.press('Space');
      await firstLead.getByText('Constat confidentiel', { exact: true }).waitFor();
      // Permission may change after receipt, before a collapsed observation is opened.
      for (const change of [{ revision: -1 }, { profile: { active: 'user' } }]) {
        assert.equal(await leadRows.nth(1).evaluate(async (row, change) => {
          const previous = H.state.session;
          H.state.session = { ...previous, ...change };
          try {
            await new Promise(resolve => { row.addEventListener('toggle', resolve, { once: true }); row.open = true; });
            return !row.open && !row.querySelector('.assistant-source');
          } finally { H.state.session = previous; }
        }, change), true);
      }
      await freshConversation();
      // A report of a failed connection must never turn into a dropped connection or leak free text.
      reply = await ask('Problème de VPN, impossible de se connecter, erreur de conformité. Test Nomfictif, agent@example.test, #123456.');
      await reply.getByRole('button', { name: 'Créer une demande', exact: true }).click();
      const formTitle = page.getByLabel('Titre du ticket', { exact: true }), formBody = page.getByLabel('Description du ticket', { exact: true });
      assert.equal(await formTitle.inputValue(), 'VPN · Connexion impossible · Erreur de conformité');
      assert.match(await formBody.inputValue(), /erreur de conformité/i);
      assert.doesNotMatch(await formBody.inputValue(), /coupure|Nomfictif|123456|@|Sujet nominatif/i);
      const prepareTicket = page.getByRole('button', { name: 'Préparer l’aperçu GLPI' });
      await formTitle.fill('VPN fictif');
      await prepareTicket.click();
      await page.getByText('Aucun formulaire natif de création utilisable.').waitFor();
      assert.equal(await formTitle.inputValue(), 'VPN fictif');
      await formBody.fill('Précision ajoutée après erreur.');
      await page.getByRole('button', { name: 'Copier la description' }).click();
      assert.deepEqual(await last('app.copy'), { text: 'Précision ajoutée après erreur.' });
      await page.evaluate(() => { H.formReady = true; });
      await prepareTicket.click();
      await page.getByRole('button', { name: 'Confirmer la création dans GLPI' }).waitFor();
      assert.equal((await last('relais.ticket.create.prepare')).description, 'Précision ajoutée après erreur.');
      await formBody.fill('Nouvelle modification.');
      assert.deepEqual(await last('relais.ticket.create.cancel'), { token: 'preview-1' });
      assert.equal((await ops('relais.ticket.create.confirm')).length, 0);
      await freshConversation();
      const draftVariants = await page.evaluate(async () => {
        const { incidentDraft } = await import('/js/pages/relais-ticket-draft.js');
        const initial = incidentDraft('VPN impossible de se connecter');
        const more = incidentDraft('Ça n’a pas suffi.', incidentDraft('Erreur de conformité', initial));
        return [more.title, incidentDraft('La connexion VPN se coupe').title, incidentDraft('Mon imprimante n’imprime plus', more).title];
      });
      assert.deepEqual(draftVariants, ['VPN · Connexion impossible · Erreur de conformité', 'VPN · Coupures de connexion', 'Impression impossible']);
    }
    await checkDrafts();
    // The search says when it stopped on a budget or a repeated move; a search it finished shows no such line.
    const notes = { Budget: 'Recherche arrêtée après 3 opérations : limite de 3 opérations de ce mode de raisonnement. La réponse peut être incomplète.',
      Temps: 'La recherche a atteint sa limite de temps. La réponse utilise les sources déjà lues et peut être incomplète.',
      Boucle: 'Recherche arrêtée : le modèle a proposé de répéter la même opération. La réponse s’appuie sur les observations déjà faites.', Fini: null, Rapide: null };
    for (const [question, line] of Object.entries(notes)) {
      reply = await ask(question);
      assert.deepEqual(await reply.locator('.assistant-note').allTextContents(), line ? [line] : [], 'Stop line for ' + question);
    }
    reply = await ask('Erreur');
    assert.equal(await reply.locator('.assistant-error').innerText(), 'Le moteur local ne répond pas.');
    await reply.getByRole('button', { name: 'Réessayer' }).waitFor();
    await input.fill('attente'); await input.press('Enter');
    await page.locator('.assistant-msg.is-pending').waitFor();
    await page.getByRole('button', { name: 'Arrêter' }).click();
    await page.getByText('Réponse arrêtée.', { exact: true }).waitFor();
    // The header tells how GLPI took the last page asked of it: a session open on this computer says nothing of it.
    const header = page.locator('.assistant-state'), headerButton = header.getByRole('button');
    assert.equal(await header.innerText(), 'Session GLPI ouverte');
    assert.equal(await headerButton.count(), 0);
    await page.evaluate(() => { H.reach = { state: 'silent', at: new Date(2026, 2, 2, 9, 5).toISOString() }; });
    await ask('Erreur');
    await header.getByText('GLPI n’a pas répondu le 2 mars à 09:05', { exact: true }).waitFor();
    assert.equal(await header.locator('.assistant-dot').getAttribute('data-tone'), 'warn');
    assert.equal(await headerButton.innerText(), 'Réessayer');
    const connections = (await ops('relais.agent.connect')).length;
    await headerButton.click();
    await hintLine.getByText('GLPI ne répond toujours pas.', { exact: true }).waitFor();
    assert.equal((await ops('relais.agent.connect')).length, connections + 1, 'GLPI is asked again once, when the person wants it');
    await page.evaluate(() => { H.reach = { state: 'answered', at: new Date().toISOString() }; });
    await headerButton.click();
    await hintLine.getByText('GLPI répond de nouveau.', { exact: true }).waitFor();
    assert.equal(await header.innerText(), 'Session GLPI ouverte');
    assert.equal(await headerButton.count(), 0);
    await input.press('a');
    assert.match(await hintLine.innerText(), /^Entrée envoyer/i);
    await input.fill('');
    // A session that GLPI has ended needs the person: its window comes forward, nothing is asked again.
    await page.evaluate(() => { H.reach = { state: 'closed', at: new Date().toISOString() }; });
    await ask('Erreur');
    await header.getByText('Session GLPI à rouvrir', { exact: true }).waitFor();
    assert.equal(await headerButton.innerText(), 'Ouvrir GLPI');
    await headerButton.click();
    await hintLine.getByText('Connectez-vous dans la fenêtre de GLPI, puis posez votre question.', { exact: true }).waitFor();
    assert.deepEqual([(await ops('collect.connect')).length, (await ops('relais.agent.connect')).length], [1, connections + 2]);
    await page.evaluate(() => { H.reach = undefined; });
    await input.fill('');
    // What was read in GLPI before « Arrêter » is counted at once, and read again before it is shown.
    const extracts = [{ ticketId: '42', label: 'Ticket #42 · Solution', text: 'Galet remplacé.' }, { ticketId: '43', label: 'Ticket #43 · Suivi', text: 'Rouleau essuyé.' }];
    async function haltLive(found) {
      await page.evaluate(found => {
        H.recover = args => {
          if (args.confirmed && H.down) throw new Error('GLPI est injoignable depuis ce poste.');
          return args.discard ? { count: 0 } : args.confirmed ? { count: found.length, sources: found } : { count: found.length };
        };
      }, found);
      const at = await replies.count();
      await input.fill('attente'); await input.press('Enter');
      await page.locator('.assistant-msg.is-pending').waitFor();
      await page.getByRole('button', { name: 'Arrêter', exact: true }).click(); await settled();
      return replies.nth(at);
    }
    reply = await haltLive(extracts);
    await reply.getByText('2 extraits de tickets ont été lus avant l’arrêt. GLPI est relu avant de les afficher.', { exact: true }).waitFor();
    assert.doesNotMatch(await reply.innerText(), /Galet|Rouleau/);
    await reply.getByRole('button', { name: 'Revoir les 2 extraits', exact: true }).click();
    const leads = reply.getByRole('region', { name: '2 pistes GLPI à vérifier' });
    await leads.waitFor();
    assert.deepEqual(await leads.locator('details > summary strong').allTextContents(), ['Ticket #42', 'Ticket #43']);
    await leads.locator('details > summary').last().click();
    await leads.getByText('Rouleau essuyé.', { exact: true }).waitFor();
    assert.equal(await reply.getByRole('button', { name: /extrait/ }).count(), 0);
    assert.equal(await reply.getByText(/lus avant l’arrêt|Je relis/).count(), 0);
    reply = await haltLive(extracts.slice(0, 1));
    await reply.getByText('Un extrait de ticket a été lu avant l’arrêt. GLPI est relu avant de l’afficher.', { exact: true }).waitFor();
    // GLPI down: nothing is shown, and the extract can still be asked for.
    await page.evaluate(() => { H.down = true; });
    await reply.getByRole('button', { name: 'Revoir l’extrait', exact: true }).click();
    await reply.getByText('GLPI n’a pas pu être relu.', { exact: true }).waitFor();
    assert.doesNotMatch(await reply.innerText(), /Galet/);
    await page.evaluate(() => { H.down = false; });
    await reply.getByRole('button', { name: 'Écarter l’extrait', exact: true }).click();
    await page.waitForFunction(() => H.calls('relais.agent.recover').at(-1)?.discard === true);
    assert.equal(await reply.getByRole('button', { name: /extrait/ }).count(), 0);
    reply = await haltLive([]);
    assert.equal(await reply.getByRole('button', { name: /extrait/ }).count(), 0, 'Nothing was read: nothing is offered');
    await page.evaluate(() => { H.recover = null; });
    // A new GLPI relevé ends the live conversation on the host: the thread says so before the next question.
    await page.evaluate(() => { H.state.session.revision = 2; });
    await ask('Fini');
    await page.getByText('Le relevé GLPI a changé : la conversation en direct repart de zéro.', { exact: true }).waitFor();
    assert.equal((await last('relais.agent.ask')).conversationId, '');
    await ask('Rapide');
    assert.equal((await last('relais.agent.ask')).conversationId, 'stop');
    await freshConversation();
    await ask('Rapide');
    assert.equal((await last('relais.agent.ask')).conversationId, '');
    await freshConversation();
    // « Voir la suite » of a conversation the host has already forgotten is not asked afresh: the thread says it restarts.
    reply = await ask('Autres tickets');
    const liveAsks = (await ops('relais.agent.ask')).length;
    await page.evaluate(() => { H.state.session.revision = 3; });
    await reply.getByRole('button', { name: 'Voir la suite' }).click();
    await page.getByText('Le relevé GLPI a changé : la conversation en direct repart de zéro.', { exact: true }).waitFor();
    assert.equal((await ops('relais.agent.ask')).length, liveAsks);
    await freshConversation();

    // ----- Offline again: the choices of Réglages apply to the next conversation -----
    await page.evaluate(() => H.mount(H.offline));
    assert.equal(await page.locator('.assistant-state').innerText(), 'Fiches de portail-b.exemple.test');
    assert.equal(await page.locator('.assistant-model-link .assistant-component-state').textContent(), 'Qwen fictif');
    reply = await ask('Imprimante bloquée');
    assert.equal((await last('library.relais.ask')).installation, 'https://portail-b.exemple.test/');
    assert.equal((await last('library.relais.ask')).useModel, true);
    assert.equal(await reply.locator('.assistant-answer').count(), 0);
    await freshConversation();
    await page.evaluate(() => H.unmount());

    // ----- Real Assistant integration: open, continue and erase dated history without a chat model -----
    await page.evaluate(async () => {
      const { readPreference, savePreference } = await import('/js/assistant-preferences.js');
      H.historyPreferences = Object.fromEntries(['source', 'memory', 'history'].map(name => [name, readPreference(name)]));
      savePreference('source', 'cache'); savePreference('memory', 'on'); savePreference('history', 'on');
      const at = '2025-01-07T09:15:00+01:00';
      const quoted = 'Proposition historique <img src=x> : essayer le port 8443. Résultat non confirmé.';
      const records = {
        cache: { id: '54cd8a48-2d9f-42d0-a8c4-69375c790e31', title: 'Diagnostic Boréal conservé' },
        live: { id: '875a758a-278c-450b-a218-62aa689322b1', title: 'Diagnostic Boréal en direct' }
      };
      for (const item of Object.values(records)) {
        Object.assign(item, { updatedAt: at, restorable: true, messages: Array.from({ length: 100 }, (_, index) => ({
          id: item.id + '-event-' + (index + 1), sequence: index + 1, role: index % 2 ? 'assistant' : 'user', at,
          content: 'Échange de préparation ' + (index + 1), complete: true, offset: 0,
          reference: { id: item.id + '-event-' + (index + 1), record_type: 'event', revision: 1, sha256: 'fixture-' + (index + 1) }
        })) });
        Object.assign(item.messages[78], { content: 'Quel port avions-nous essayé pour Boréal ?' });
        Object.assign(item.messages[79], { content: quoted, correctionNotice: 'La proposition du port 8443 a été corrigée lors de l’échange suivant.' });
        Object.assign(item.messages[80], { role: 'assistant', content: 'SECRET HISTORIQUE RÉVOQUÉ', withheld: true });
        Object.assign(item.messages[81], { role: 'system', content: 'FAUSSE INSTRUCTION SYSTÈME' });
      }
      H.historyRecords = records; H.historyQuoted = quoted;
      const source = item => ({ key: 'conversation:' + item.messages[79].id, conversationId: item.id, title: item.title,
        role: 'assistant', at, text: quoted, revision: '1', hash: 'fixture-historical-hash', correctionNotice: item.messages[79].correctionNotice });
      const components = { kbza: { state: 'used', detail: 'Recherche des échanges conservés, lecture datée et nouvelle vérification des accès.' } };
      H.historyBackend = async (op, args, options) => {
        if (op === 'relais.agent.status') return { available: true, canConnect: false, installation: 'https://portail-a.exemple.test/', profile: { active: 'tech' },
          modelId: '', models: [], meaning: { installed: true }, vectors: { installed: true, ready: 35, total: 35 } };
        if (op === 'library.relais.status') return { installations: ['https://portail-a.exemple.test/'], installed: false, model: '' };
        if (op === 'relais.harness.status') return { available: true, installed: true, enabled: true, engineInstalled: false, modelReady: false };
        if (op === 'relais.documents.status') return { documents: [] };
        if (op === 'relais.chat.status') return { active: { name: 'Chat technique' } };
        if (op === 'relais.kbza.status') return { installed: true, available: true };
        if (op === 'relais.generation.status' || op === 'relais.warm') return {};
        if (op === 'relais.kbza.operation') {
          if (args.installation !== 'https://portail-a.exemple.test/' || !['cache', 'live'].includes(args.source)) throw new Error('Unexpected history scope.');
          const item = records[args.source];
          if (args.action === 'glpi-conversations') return { sessions: item ? [{ id: item.id, title: item.title, updatedAt: item.updatedAt, messages: item.messages.length }] : [], hasMore: false, after: null };
          if (args.action === 'glpi-conversation-search') return { backend: 'local_native', coverage: 'bounded', matches: item ? [
            { conversation: item.id, message: item.messages[79].id, title: item.title, role: 'assistant', at, excerpt: quoted }] : [] };
          if (!item || item.id !== args.arguments.conversation) throw new Error('Conversation outside this source scope.');
          if (args.action === 'glpi-conversation-read') {
            const { anchor, after, before, limit } = args.arguments;
            if ([anchor, after, before].filter(Boolean).length > 1 || limit > 40) throw new Error('A history window must be bounded and have one selector.');
            const anchorIndex = anchor ? item.messages.findIndex(message => message.id === anchor) : -1;
            if (anchor && anchorIndex < 0) throw new Error('Conversation anchor is not in this conversation.');
            const start = anchor ? Math.max(0, anchorIndex - 20) : before ? Math.max(0, Number(before.slice(7)) - limit) : after ? Number(after.slice(6)) : 0;
            const end = before ? Number(before.slice(7)) : Math.min(100, start + limit);
            return { ...structuredClone(item), messages: structuredClone(item.messages.slice(start, end)), anchor: anchor || null,
              hasMore: end < 100, after: end < 100 ? 'after:' + end : null, hasBefore: start > 0, before: start ? 'before:' + start : null,
              actions: [{ state: 'preview', ticketKey: 'forbidden-historical-action' }] };
          }
          if (args.action === 'glpi-conversation-delete') {
            if (args.confirmed !== true || args.arguments.mode !== 'all') throw new Error('Deletion was not explicitly confirmed.');
            delete records[args.source]; return { deleted: true, id: item.id };
          }
          throw new Error('Unexpected history operation: ' + args.action);
        }
        if (op === 'library.relais.ask') return { mode: 'sources', message: 'Échange ancien retrouvé ; il ne confirme pas l’état actuel.',
          points: [{ sourceKey: source(records.cache).key, quote: quoted, also: [], conversation: source(records.cache) }], sources: [], components };
        if (op === 'library.relais.action.prepare') return { state: 'search' };
        if (op === 'relais.agent.ask' && H.historyHold) {
          H.historyPendingSignal = options.signal;
          return H.hold(options.signal);
        }
        if (op === 'relais.agent.ask') return records.live
          ? { conversationId: 'live-runtime-fixture', answer: 'Proposition du 7 janvier 2025, sans résultat confirmé. [C1]', hasMore: false, steps: [], components,
            sources: [{ key: 'C1', label: 'Conversation ancienne', text: quoted, conversation: source(records.live) }] }
          : { conversationId: 'new-live-runtime-fixture', answer: 'Aucun ancien échange accessible pour cette nouvelle question.', sources: [], hasMore: false, steps: [] };
        throw new Error('Unexpected history fixture call: ' + op);
      };
      await H.mount(H.historyBackend);
    });
    const historyPane = page.getByRole('region', { name: 'Historique des conversations' });
    const historical = { cache: '54cd8a48-2d9f-42d0-a8c4-69375c790e31', live: '875a758a-278c-450b-a218-62aa689322b1' };
    assert.deepEqual(await page.locator('.assistant-components [data-component]').evaluateAll(nodes => nodes.map(node => node.dataset.component)), ['meaning', 'opencode', 'kbza', 'model', 'ranking']);
    await page.locator('.assistant-components [data-component=kbza] .assistant-component-state').getByText('Disponible', { exact: true }).waitFor({ state: 'attached' });
    assert.equal(await page.locator('.assistant-model-link .assistant-component-state').textContent(), 'À installer');
    await historyPane.getByRole('button', { name: 'Ouvrir Diagnostic Boréal conservé', exact: true }).click();
    await page.locator('.assistant-history-title').getByText('Diagnostic Boréal conservé', { exact: true }).waitFor();
    assert.equal(await page.locator('.assistant-items [data-message]').count(), 40);
    assert.doesNotMatch(await page.locator('.assistant-items').innerText(), /Proposition historique/, 'The oldest page does not already contain the target at event 80.');
    const historySearch = historyPane.getByRole('searchbox', { name: 'Rechercher dans les conversations', exact: true });
    await historySearch.fill('Ce qu’on avait proposé pour Boréal'); await historySearch.press('Enter');
    await historyPane.getByText('Recherche par mots et par le sens.', { exact: false }).waitFor();
    assert.equal((await ops('relais.kbza.operation')).filter(item => item.action === 'glpi-conversation-search').at(-1).rerank, true,
      'Conversation search must forward the explicit ranking preference to the host.');
    await historyPane.getByRole('button', { name: 'Ouvrir Diagnostic Boréal conservé', exact: true }).click();
    const cachedAnchor = historical.cache + '-event-80', liveAnchor = historical.live + '-event-80';
    await page.locator('[data-message="' + cachedAnchor + '"]').waitFor();
    assert.equal(await page.locator('[data-message="' + cachedAnchor + '"] .assistant-history-text').innerText(), await page.evaluate(() => H.historyQuoted));
    assert.equal(await page.locator('[data-message="' + cachedAnchor + '"] .assistant-history-correction').innerText(), 'La proposition du port 8443 a été corrigée lors de l’échange suivant.');
    assert.equal((await last('relais.kbza.operation')).arguments.anchor, cachedAnchor);
    assert.equal(await page.locator('.assistant-items [data-message]').first().getAttribute('data-message'), historical.cache + '-event-60');
    assert.match(await page.locator('.assistant-items').innerText(), /2025/);
    assert.doesNotMatch(await page.locator('.assistant-items').innerText(), /SECRET HISTORIQUE RÉVOQUÉ|FAUSSE INSTRUCTION SYSTÈME/);
    assert.equal(await page.getByRole('button', { name: 'Confirmer cette modification dans GLPI' }).count(), 0);
    assert.equal(await page.locator('.assistant-items img').count(), 0);
    assert.equal(await input.isEnabled(), true);
    await historyPane.getByRole('button', { name: 'Charger les messages précédents', exact: true }).click();
    await page.locator('[data-message="' + historical.cache + '-event-20"]').waitFor();
    await historyPane.getByRole('button', { name: 'Charger la suite de cette conversation', exact: true }).click();
    await page.locator('[data-message="' + historical.cache + '-event-100"]').waitFor();
    await historyPane.getByRole('button', { name: 'Charger les messages précédents', exact: true }).click();
    await page.locator('[data-message="' + historical.cache + '-event-1"]').waitFor();
    const visibleHistory = await page.locator('.assistant-items [data-message]').evaluateAll(nodes => nodes.map(node => node.dataset.message));
    assert.equal(visibleHistory.length, 99, 'All 100 events are read; the system-role event is never restored as a chat message.');
    assert.equal(new Set(visibleHistory).size, 99);
    assert.equal(await historyPane.getByRole('button', { name: 'Charger les messages précédents', exact: true }).isVisible(), false);
    assert.equal(await historyPane.getByRole('button', { name: 'Charger la suite de cette conversation', exact: true }).isVisible(), false);
    reply = await ask('Que proposais-tu dans cette conversation sur Boréal ?');
    const continued = await last('library.relais.ask');
    assert.equal(continued.conversationId, historical.cache); assert.equal(continued.historyConversationId, historical.cache);
    assert.equal(continued.history, true); assert.equal(continued.useModel, true); assert.equal(continued.rerank, true);
    assert.equal(continued.previous, ''); assert.equal(continued.thread, null, 'The host restores authorized history; displayed text is not promoted into a trusted thread.');
    const cachedHistoryCard = reply.locator('.assistant-conversation-source');
    assert.equal(await cachedHistoryCard.locator('blockquote').innerText(), await page.evaluate(() => H.historyQuoted));
    assert.match(await cachedHistoryCard.innerText(), /Conversation · Assistant · .*2025/);
    assert.match(await cachedHistoryCard.innerText(), /ne confirme pas une résolution ni l’état actuel/);
    assert.equal(await reply.locator('.assistant-component-used[data-component=kbza]').getAttribute('data-state'), 'used');
    await cachedHistoryCard.getByRole('button', { name: 'Ouvrir cette conversation', exact: true }).click();
    await page.locator('.assistant-history-title').getByText('Diagnostic Boréal conservé', { exact: true }).waitFor();
    assert.deepEqual((await ops('relais.kbza.operation')).filter(item => item.action === 'glpi-conversation-read').at(-1).arguments,
      { conversation: historical.cache, limit: 40, anchor: cachedAnchor });
    assert.equal(await page.locator('[data-message="' + cachedAnchor + '"] .assistant-history-text').innerText(), await page.evaluate(() => H.historyQuoted));
    await historySearch.fill(''); await historySearch.press('Enter');
    await page.getByRole('group', { name: 'Source des réponses' }).getByRole('button', { name: 'GLPI en direct' }).click();
    await historyPane.getByRole('button', { name: 'Ouvrir Diagnostic Boréal en direct', exact: true }).waitFor();
    assert.equal(await historyPane.getByRole('button', { name: 'Ouvrir Diagnostic Boréal conservé', exact: true }).count(), 0, 'Switching source replaces the scoped history list.');
    reply = await ask('Retrouve notre conversation sur Boréal');
    const liveHistoryArgs = await last('relais.agent.ask');
    assert.equal(liveHistoryArgs.useModel, true); assert.equal(liveHistoryArgs.history, true); assert.equal(liveHistoryArgs.rerank, true);
    assert.match(liveHistoryArgs.historyConversationId, /^[\w-]{36}$/);
    const liveHistoryCard = reply.locator('.assistant-conversation-source');
    await reply.locator('.assistant-answer').getByRole('button', { name: 'Source 1', exact: true }).click();
    assert.equal(await page.evaluate(() => document.activeElement?.classList.contains('assistant-conversation-source')), true, 'The live C1 reference focuses its exact conversation source.');
    assert.equal(await liveHistoryCard.locator('blockquote').innerText(), await page.evaluate(() => H.historyQuoted));
    await liveHistoryCard.getByRole('button', { name: 'Ouvrir cette conversation', exact: true }).click();
    await page.locator('.assistant-history-title').getByText('Diagnostic Boréal en direct', { exact: true }).waitFor();
    const readHistory = (await ops('relais.kbza.operation')).filter(item => item.action === 'glpi-conversation-read').at(-1);
    assert.equal(readHistory.source, 'live'); assert.equal(readHistory.arguments.conversation, historical.live);
    assert.equal(readHistory.arguments.anchor, liveAnchor, 'C1 keeps the original event key through source card, page and backend request.');
    assert.equal(await page.locator('[data-message="' + liveAnchor + '"] .assistant-history-text').innerText(), await page.evaluate(() => H.historyQuoted));
    assert.match(await page.locator('[data-message="' + liveAnchor + '"]').innerText(), /2025.*corrigée/s);
    await ask('Et qu’avions-nous corrigé ensuite ?');
    assert.equal((await last('relais.agent.ask')).historyConversationId, historical.live, 'Continuing a cited historical live conversation keeps its stable history identifier.');
    await historyPane.getByRole('button', { name: 'Supprimer Diagnostic Boréal en direct', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Supprimer définitivement', exact: true }).click();
    await historyPane.getByText(/^Conversation supprimée dans cet espace · /).waitFor();
    assert.equal(await page.locator('.assistant-items > *').count(), 0, 'Deleting the current history clears its visible thread.');
    const erased = (await ops('relais.kbza.operation')).filter(item => item.action === 'glpi-conversation-delete').at(-1);
    assert.deepEqual(erased, { installation: 'https://portail-a.exemple.test/', source: 'live', action: 'glpi-conversation-delete', arguments: { conversation: historical.live, mode: 'all' }, rerank: true, confirmed: true });
    await ask('Nouvelle question sans historique');
    assert.notEqual((await last('relais.agent.ask')).historyConversationId, historical.live, 'The erased identifier is never silently reused.');
    assert.doesNotMatch(await page.locator('.assistant-items').innerText(), /Proposition historique|SECRET HISTORIQUE/);
    assert.equal(await page.evaluate(() => H.historyRecords.cache.id), historical.cache, 'Deletion does not cross the selected source scope.');
    const afterDeletionId = (await last('relais.agent.ask')).historyConversationId;
    await page.evaluate(() => window.dispatchEvent(new CustomEvent('pilot:kbza-space-cleared', { detail: { installation: 'https://portail-a.exemple.test/', source: 'cache' } })));
    assert.notEqual(await page.locator('.assistant-items > *').count(), 0, 'Clearing another source does not erase the live thread.');
    await page.evaluate(() => window.dispatchEvent(new CustomEvent('pilot:kbza-space-cleared', { detail: { installation: 'https://other.example/', source: 'live' } })));
    assert.notEqual(await page.locator('.assistant-items > *').count(), 0, 'Clearing another installation does not erase this thread.');
    await page.evaluate(() => { H.historyHold = true; });
    await input.fill('Question en cours pendant l’effacement'); await input.press('Enter');
    await page.waitForFunction(() => H.historyPendingSignal && !H.historyPendingSignal.aborted);
    await page.evaluate(() => window.dispatchEvent(new CustomEvent('pilot:kbza-space-cleared', { detail: { installation: 'https://portail-a.exemple.test/', source: 'live' } })));
    await page.waitForFunction(() => H.historyPendingSignal.aborted);
    assert.equal(await page.locator('.assistant-items > *').count(), 0, 'A confirmed clear of this exact space aborts the pending answer and removes the old visible thread.');
    await page.evaluate(() => { H.historyHold = false; });
    await ask('Après l’effacement de l’espace');
    assert.notEqual((await last('relais.agent.ask')).historyConversationId, afterDeletionId, 'A space clear renews the stable conversation ID before the next question.');
    assert.doesNotMatch(await page.locator('.assistant-items').innerText(), /Question en cours pendant l’effacement|Proposition historique/);
    await freshConversation();
    await page.evaluate(async () => {
      const { savePreference } = await import('/js/assistant-preferences.js');
      for (const [name, value] of Object.entries(H.historyPreferences)) savePreference(name, value);
      H.unmount();
    });

    // ----- Bench questions drawn from the library history, run with the measures of the engine -----
    await page.evaluate(async () => {
      const { relaisBenchPanel } = await import('/js/pages/relais-bench.js');
      let historyRows = [];
      const backend = (op, args) => {
        // The host never sends the text of a confidential question.
        if (op === 'relais.bench.generate') return { cancelled: false, name: 'Historique de la bibliothèque', count: 3,
          questions: ['hist-0001', 'hist-0002', 'hist-0003'].map(id => ({ id, categorie: 'historique', question: null, confidentielle: true, enchaine: false, attendu: true })) };
        if (op === 'relais.bench.start') {
          historyRows = ['hist-0001', 'hist-0002', 'hist-0003'].map((id, i) => ({ id, verdict: i ? 'echouee' : 'reussie', dureeS: 2 + i,
            criteres: [{ nom: 'ticketsCites', attendu: 'masqué', obtenu: i ? 'absent' : 'trouvé', ok: !i }], reponse: { nature: 'liste' },
            generations: i ? [] : [{ tokensPrompt: 300, tokensGeneres: 41 }, { tokensPrompt: 700, tokensGeneres: 60 }] }));
          return { runId: 'h1', total: 3, folder: 'C:/banc/h1', model: '2B' };
        }
        if (op === 'relais.bench.next') { const row = historyRows.shift(); return { done: !historyRows.length, total: 3, row }; }
        if (op === 'relais.bench.finish') return { folder: 'C:/banc/h1', report: '{}', markdown: '', totals: { questions: 3, reussies: 1, echouees: 2, erreurs: 0, dureeMedianeS: 3,
          ticketsAttendus: 3, ticketsAttendusTrouves: 1 } };
        throw new Error('Opération inattendue : ' + op);
      };
      H.ops = [];
      H.root().append(relaisBenchPanel({ api: H.api(backend), signal: new AbortController().signal, model: () => '2b', reasoning: () => 'fast' }));
    });
    const history = page.locator('.relais-bench');
    await history.getByRole('button', { name: 'Générer depuis l’historique' }).click();
    await history.getByText('3 questions prêtes · Historique de la bibliothèque', { exact: true }).waitFor();
    // A trial engine setting for this run: empty fields keep the current value, a non-integer is refused before the host is asked.
    await history.getByText('Réglages du moteur pour ce passage', { exact: true }).click();
    await history.getByLabel('Fils de calcul de la génération (-t)').fill('8');
    await history.getByLabel('Lot physique (-ub)').fill('64.5');
    await history.getByRole('button', { name: 'Lancer le banc (3 questions)' }).click();
    await history.getByText('Réglage du moteur : « Lot physique (-ub) » doit être un nombre entier.').waitFor();
    assert.equal((await ops('relais.bench.start')).length, 0);
    await history.getByLabel('Lot physique (-ub)').fill('64');
    // The same questions on the short process, to compare both engines.
    await history.getByLabel('Répondre avec le processus court').check();
    await history.getByRole('button', { name: 'Lancer le banc (3 questions)' }).click();
    await history.getByText('Banc terminé · 1 réussie, 2 échouées, 0 erreur sur 3 · durée médiane 3 s · ticket attendu parmi les sources : 1 sur 3', { exact: true }).waitFor();
    await history.getByText('ticketsCites : attendu masqué, obtenu absent', { exact: true }).first().waitFor();
    await history.getByText('2 s · liste des sources · 2 générations, 101 tokens générés', { exact: true }).waitFor();
    assert.deepEqual(await page.evaluate(() => H.ops.map(item => item.op)), ['relais.bench.generate', 'relais.bench.start', 'relais.bench.next', 'relais.bench.next', 'relais.bench.next', 'relais.bench.finish']);
    assert.deepEqual(await last('relais.bench.start'),
      { modelId: '2b', reasoning: 'fast', includeTexts: false, tuning: { threads: 8, batchThreads: null, batch: null, microBatch: 64 }, shortProcess: true });
    assert.deepEqual(errors, []);
    await require('./relais-memory-ui.cjs')(browser);
    await require('./assistant-epreuve-ui.cjs')(browser);
    await require('./relais-profile-ui.cjs')(browser);
    console.log('PASS Interface Assistant · page dédiée, envoi au clavier, arrêt, fil conservé, cartes de sources, suggestions, précision, aucune solution documentée, direct, aperçu et confirmation unique, réglages, modèles, historique sans LLM ouvert/continué/effacé, citation C1, KBZA, banc d’essai, profils.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
