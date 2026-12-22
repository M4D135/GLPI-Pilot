'use strict';
// OpenCode and BGE: availability, actual request-scoped use, fallbacks and interruption in both sources.
// Every reply is synthetic: no GLPI data, no host, no component.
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
    await page.evaluate(async () => {
      const H = window.H = { ops: [], listeners: new Map(), reasoning: 'balanced' };
      H.calls = op => H.ops.filter(item => item.op === op).map(item => item.args);
      H.emit = (name, data) => { for (const fn of [...(H.listeners.get(name) || [])]) fn(data); };
      H.api = backend => ({
        on(name, fn) { if (!H.listeners.has(name)) H.listeners.set(name, new Set()); H.listeners.get(name).add(fn); return () => H.listeners.get(name).delete(fn); },
        async call(op, args = {}, options = {}) { H.ops.push({ op, args }); return backend(op, args, options); }
      });
      H.root = () => { const root = document.createElement('div'); root.className = 'page-content'; document.querySelector('.page-content').replaceWith(root); return root; };

      // ----- The card of Réglages -----
      H.status = { available: true, name: 'OpenCode fictif', downloadBytes: 132591756, installed: false, enabled: false, running: false, suspended: false, engineInstalled: true, modelReady: true, install: null };
      H.progress = install => { H.status.install = install; H.emit('relais.harness.progress', install); };
      const { relaisHarnessCard } = await import('/js/pages/relais-harness-settings.js');
      H.controller = new AbortController();
      H.card = relaisHarnessCard({ signal: H.controller.signal, reasoning: () => H.reasoning, api: H.api((op, args) => {
        if (H.broken) throw new Error(H.broken);
        if (op === 'relais.harness.enable') H.status = { ...H.status, enabled: args.on, suspended: false };
        if (op === 'relais.harness.remove') H.status = { ...H.status, installed: false, enabled: false };
        if (op === 'relais.harness.import') { H.status.installed = !H.refuseImport; return { cancelled: !!H.refuseImport }; }
        if (op === 'relais.harness.install') return { started: true };
        if (op === 'relais.harness.install.cancel') return { cancelled: true };
        return structuredClone(H.status);
      }) });
      H.root().append(H.card.node);
      await H.card.load();
    });
    const card = page.locator('section.card'), actions = () => card.locator(':scope > div:last-child button').allTextContents(), badges = () => card.locator('.badge').allTextContents();
    const said = card.locator('[role=status]');
    const ops = op => page.evaluate(name => H.calls(name), op);
    const reload = change => page.evaluate(async given => { Object.assign(H.status, given); await H.card.load(); }, change);
    await card.getByRole('heading', { name: 'OpenCode · Recherche et lecture' }).waitFor();
    assert.deepEqual(await badges(), ['Non installé']);
    assert.deepEqual(await actions(), ['Télécharger (133 Mo)', 'Importer l’archive…']);
    await card.getByText('Archive publiée par son éditeur (133 Mo, licence MIT).', { exact: false }).waitFor();
    // Downloaded only once confirmed, in the background, and never turned on by it.
    await card.getByRole('button', { name: 'Télécharger' }).click();
    await page.getByRole('button', { name: 'Annuler' }).click();
    assert.equal((await ops('relais.harness.install')).length, 0);
    await card.getByRole('button', { name: 'Télécharger' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Télécharger' }).click();
    await card.getByText('Connexion au dépôt du composant…', { exact: true }).waitFor();
    assert.deepEqual(await actions(), []);
    await page.evaluate(() => H.progress({ state: 'downloading', received: 66e6, total: 132591756, message: '' }));
    await card.getByText('66 Mo sur 133 Mo', { exact: true }).waitFor();
    await card.getByRole('button', { name: 'Interrompre le téléchargement de OpenCode fictif' }).click();
    assert.equal((await ops('relais.harness.install.cancel')).length, 1);
    await page.evaluate(() => H.progress({ state: 'cancelled', received: 66e6, total: 132591756, message: 'Téléchargement interrompu. Il reprendra où il s’est arrêté.' }));
    await page.waitForFunction(() => document.querySelector('section.card [role=status]').textContent.startsWith('Téléchargement interrompu'));
    assert.deepEqual(await actions(), ['Télécharger (133 Mo)', 'Importer l’archive…']);
    await page.evaluate(() => { H.status.installed = true; H.progress({ state: 'installed', received: 132591756, total: 132591756, message: '' }); });
    await page.waitForFunction(() => document.querySelector('section.card [role=status]').textContent === 'Composant installé.');
    assert.deepEqual([await badges(), await actions(), await ops('relais.harness.enable')], [['Installé, désactivé'], ['Activer'], []]);
    // Turned on by the person; what it still lacks is said.
    await card.getByRole('button', { name: 'Activer' }).click();
    await card.getByText('OpenCode est activé pour les questions avec un modèle compatible, dans chaque mode de raisonnement.', { exact: true }).waitFor();
    assert.equal(await card.getByText('Pour qu’il serve, choisissez', { exact: false }).count(), 0);
    assert.deepEqual([await ops('relais.harness.enable'), await badges(), await actions()], [[{ on: true }], ['Prêt pour les questions'], []]);
    await page.evaluate(() => { H.reasoning = 'deep'; });
    await reload({ engineInstalled: false, modelReady: false, running: true });
    assert.deepEqual(await badges(), ['Activé, à compléter', 'Moteur chargé']);
    await card.getByText('Le serveur de modèle manque dans l’installation de l’application : réparez-la ou réinstallez-la.', { exact: false }).waitFor();
    await card.getByText('Le modèle compatible n’est pas prêt : choisissez et installez un modèle de conversation adapté au poste dans le catalogue.', { exact: false }).waitFor();
    // Suspended after its failures: the person starts it again.
    await reload({ engineInstalled: true, modelReady: true, running: false, suspended: true });
    assert.deepEqual([await badges(), await actions()], [['Suspendu'], ['Relancer']]);
    await card.getByRole('button', { name: 'Relancer' }).click();
    await card.getByText('Prêt pour les questions', { exact: true }).waitFor();
    assert.deepEqual(await ops('relais.harness.enable'), [{ on: true }, { on: true }]);
    // The model cannot do without it: the card offers neither to turn it off nor to remove it.
    assert.deepEqual(await actions(), []);
    // Missing again: an archive refused or not chosen changes nothing.
    await reload({ installed: false, enabled: false });
    await card.getByText('Non installé', { exact: true }).waitFor();
    await page.evaluate(() => { H.refuseImport = true; });
    await card.getByRole('button', { name: 'Importer l’archive…' }).click();
    await page.waitForFunction(() => H.calls('relais.harness.import').length === 1);
    assert.deepEqual(await badges(), ['Non installé']);
    await page.evaluate(() => { H.refuseImport = false; });
    await card.getByRole('button', { name: 'Importer l’archive…' }).click();
    await card.getByText('Installé, désactivé', { exact: true }).waitFor();
    // A failed download of another visit, an unavailable workstation, an unreadable state.
    await reload({ installed: false, install: { state: 'failed', received: 0, total: 132591756, message: 'Le dépôt du composant est injoignable.' } });
    assert.equal(await said.textContent(), 'Le dépôt du composant est injoignable.');
    await reload({ available: false, install: null });
    assert.deepEqual([await badges(), await actions()], [['Indisponible'], []]);
    await page.evaluate(async () => { H.broken = 'La session est verrouillée.'; await H.card.load(); });
    assert.equal(await said.textContent(), 'La session est verrouillée.');
    assert.equal(await page.evaluate(() => { H.card.dispose(); return H.listeners.get('relais.harness.progress').size; }), 0);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth), false);

    // ----- The page of the assistant -----
    const FAILED = 'L’assistant approfondi n’a pas abouti (trop long). Le parcours habituel a répondu.';
    await page.evaluate(async failed => {
      const { savePreference } = await import('/js/assistant-preferences.js');
      for (const [name, value] of [['reasoning', 'deep'], ['source', 'live'], ['model', 'on']]) savePreference(name, value);
      const source = { key: 'S1', label: 'Ticket #42 · VPN coupé', text: 'Relancer le client.', ticketId: '42', url: 'https://glpi.exemple.test/front/ticket.form.php?id=42', verifiedSolution: true };
      const steps = { before: [{ tool: 'harness-failed', label: failed }], none: [{ tool: 'harness', label: 'Je cherche « vpn »' }, { tool: 'harness', label: 'Je lis le ticket 42' }] };
      const { renderRelais } = await import('/js/pages/relais.js');
      const api = H.api((op, args, options) => {
        if (op === 'relais.harness.status') return { available: true, installed: true, enabled: true, engineInstalled: true, modelReady: true, suspended: !!H.harnessSuspended };
        if (op === 'relais.agent.status') return { meaning: { id: 'bge', installed: true }, vectors: { ready: 35, total: 140, working: true }, available: true, canConnect: true, installation: 'https://glpi.exemple.test/', engineInstalled: true, installed: true, modelId: '4b', models: [{ id: '4b', name: '4B', installed: true }], profile: { active: 'tech', choices: ['tech'] } };
        if (op === 'library.relais.status') return { installations: ['https://portail-a.exemple.test/'], installed: true, model: 'Qwen fictif', tickets: 4 };
        if (op === 'library.relais.action.prepare') return { state: 'search' };
        if (op === 'relais.agent.ask' && args.question.includes('attends')) return new Promise((resolve, reject) => { H.pendingAsk = { args, resolve }; options.signal.addEventListener('abort', () => reject(new DOMException('Interrompu', 'AbortError')), { once: true }); });
        const components = { meaning: { state: 'used', detail: 'BGE a comparé 5 tickets et 2 fiches intégrées.' },
          opencode: args.question?.includes('panne') ? { state: 'fallback', detail: 'OpenCode a dépassé son délai ; le parcours habituel a répondu.' } : { state: 'used', detail: 'OpenCode a recherché puis lu le ticket 42.', calls: 2 } };
        if (op === 'relais.agent.ask' && args.question.includes('panne')) H.harnessSuspended = true;
        if (op === 'relais.agent.ask') return { components, conversationId: 'c1', mode: 'written', answer: 'Relancez le client [1].', points: [{ sourceKey: 'S1', quote: '', also: [] }], sources: [source], unverified: [], mark: '', similar: [],
          steps: args.question.includes('panne') ? steps.before : steps.none, stopReason: '', hasMore: false, observedAt: '2026-01-05T09:00:00Z', action: args.question.includes('ferme') ? { state: 'empty', message: 'Action fictive.' } : null };
        if (op === 'library.relais.ask') return { components, mode: 'advice', message: 'Vérifiez le câble.', sources: [], points: [], similar: [], steps: [], unverified: [], mark: 'À vérifier.', notice: args.question.includes('panne') ? failed : '' };
        return null;
      });
      const state = { session: { revision: 1, connected: true } };
      H.resume = async () => {
        const controller = new AbortController();
        const cleanup = await renderRelais({ root: H.root(), api, state, signal: controller.signal, navigate() {} });
        H.leave = () => { controller.abort(); cleanup?.(); };
      };
      await H.resume();
    }, FAILED);
    const replies = page.locator('.assistant-msg.is-assistant');
    async function ask(text) {
      const before = await replies.count(), input = page.getByLabel('Question à l’assistant', { exact: true });
      await input.fill(text); await input.press('Enter');
      await replies.nth(before).waitFor();
      await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
      return replies.nth(before);
    }
    assert.deepEqual((await ops('relais.warm')).at(-1), { useModel: true, memory: true, rerank: true, reasoning: 'deep', thinking: 'auto', temperature: null });
    // The engines stay folded on a small screen: their state is read without opening them.
    const stack = page.locator('.assistant-components');
    await stack.getByText('Prêt pour les questions', { exact: true }).waitFor({ state: 'attached' });
    await stack.getByText(/35 \/ 140 résolutions prêtes\./).waitFor({ state: 'attached' });
    assert.equal(await stack.getByText('Utilisé', { exact: true }).count(), 0, 'Installed and enabled must not be presented as used for a question.');
    let reply = await ask('mon VPN coupe');
    assert.equal((await ops('relais.agent.ask')).at(-1).reasoning, 'deep');
    assert.equal(await reply.locator('.assistant-note').count(), 0);
    assert.equal(await reply.locator('.assistant-source').count(), 1);
    assert.equal(await reply.getByText('Je lis le ticket 42', { exact: true }).count(), 1);
    assert.equal(await reply.locator('[data-component=meaning][data-state=used]').count(), 1);
    assert.equal(await reply.locator('[data-component=opencode][data-state=used]').count(), 1);
    assert.equal(await reply.evaluate(node => !!(node.querySelector('.assistant-components-used').compareDocumentPosition(node.querySelector('.assistant-written')) & Node.DOCUMENT_POSITION_FOLLOWING)), true);
    reply = await ask('mon VPN en panne');
    assert.equal(await reply.locator('[data-component=opencode][data-state=fallback]').count(), 1);
    await stack.getByText('Suspendu', { exact: true }).waitFor({ state: 'attached' });
    assert.equal(await stack.getByText('Prêt pour les questions', { exact: true }).count(), 0, 'Availability must be reread after a failed question.');
    assert.equal(await reply.locator('.assistant-note[role=note]').first().textContent(), FAILED);
    assert.equal(await reply.evaluate(node => !!(node.querySelector('.assistant-note').compareDocumentPosition(node.querySelector('.assistant-written')) & Node.DOCUMENT_POSITION_FOLLOWING)), true);
    // The kept tickets: the same choice, the same note.
    await page.getByRole('button', { name: 'Hors connexion', exact: true }).click();
    const LOCAL = 'Recherche locale uniquement. Une absence dans l’index de ce poste ne permet pas de conclure sur GLPI.';
    reply = await ask('imprimante en panne');
    assert.equal((await ops('library.relais.ask')).at(-1).reasoning, 'deep');
    assert.equal(await reply.locator('.assistant-note[role=note]').first().textContent(), FAILED + ' ' + LOCAL);
    reply = await ask('imprimante');
    assert.deepEqual(await reply.locator('.assistant-note').allTextContents(), [LOCAL]);
    assert.equal(await reply.locator('[data-component=opencode][data-state=used]').count(), 1);
    // Balanced mode reaches the host too: OpenCode is no longer a hidden deep-only choice.
    await page.evaluate(async () => { const { savePreference } = await import('/js/assistant-preferences.js'); savePreference('reasoning', 'balanced'); });
    await ask('imprimante');
    assert.equal((await ops('library.relais.ask')).at(-1).reasoning, 'balanced');
    // Global index progress updates availability, never the evidence retained with an old reply.
    await page.evaluate(() => H.emit('relais.vectors.progress', { ready: 80, total: 140, working: false }));
    await stack.getByText(/80 \/ 140 résolutions prêtes\./).waitFor({ state: 'attached' });
    await reply.getByText('BGE a comparé 5 tickets et 2 fiches intégrées.', { exact: true }).waitFor({ state: 'attached' });
    await page.evaluate(() => H.emit('relais.vectors.progress', { ready: 80, total: 140, working: true, paused: true, state: 'paused', detail: 'Préparation en pause pendant la question.' }));
    await stack.getByText('Indexation en pause', { exact: true }).waitFor({ state: 'attached' });
    await stack.getByText(/80 \/ 140 résolutions prêtes\..*Préparation en pause pendant la question\./).waitFor({ state: 'attached' });
    await page.evaluate(() => H.emit('relais.vectors.progress', { ready: 80, total: 140, working: false, state: 'failed', detail: 'La préparation a échoué ; les tickets prêts restent disponibles.' }));
    await stack.getByText('Indexation interrompue', { exact: true }).waitFor({ state: 'attached' });
    assert.equal(await stack.getByText('Moteur indisponible', { exact: true }).count(), 0);
    await page.evaluate(() => { H.harnessSuspended = false; H.emit('relais.vectors.progress', { ready: 80, total: 140, working: false, state: 'partial' }); });
    await page.getByRole('button', { name: 'GLPI en direct', exact: true }).click();
    await page.locator('.assistant-bar').getByRole('button', { name: 'Nouvelle conversation', exact: true }).click();
    // Only the matching request can change activity. Cancellation preserves completed BGE work but stops OpenCode.
    const input = page.getByLabel('Question à l’assistant', { exact: true });
    await input.fill('attends avant de répondre'); await input.press('Enter');
    await page.waitForFunction(() => !!H.pendingAsk);
    const liveCount = (await ops('relais.agent.ask')).length;
    await page.evaluate(async () => {
      H.leave();
      H.emit('relais.components', { requestId: H.pendingAsk.args.requestId, components: {
        rerank: { state: 'skipped', detail: 'Aucune source à reclasser pour cette question.' }
      } });
      await H.resume();
    });
    assert.equal((await ops('relais.agent.ask')).length, liveCount);
    reply = replies.last();
    // Skipped is said by the final receipt only: until then the engine is still awaited.
    assert.equal(await reply.locator('[data-component=rerank][data-state=waiting]').count(), 1);
    await page.evaluate(() => H.emit('relais.components', { requestId: 'another-question', components: { opencode: { state: 'used', detail: 'État périmé' } } }));
    assert.equal(await reply.getByText('État périmé').count(), 0);
    await page.evaluate(() => H.emit('relais.components', { requestId: H.pendingAsk.args.requestId, components: {
      meaning: { state: 'used', detail: 'BGE a comparé 5 tickets.' }, opencode: { state: 'working', detail: 'OpenCode lit le ticket 42.' } } }));
    await reply.locator('.assistant-component-used').getByText('OpenCode lit le ticket 42.', { exact: true }).waitFor({ state: 'attached' });
    assert.equal(await reply.locator('[data-component=opencode][data-state=working]').count(), 1);
    await page.getByRole('button', { name: 'Arrêter', exact: true }).click();
    await reply.getByText('Réponse arrêtée.', { exact: true }).waitFor();
    assert.equal(await reply.locator('[data-component=meaning][data-state=used]').count(), 1);
    assert.equal(await reply.locator('[data-component=opencode][data-state=stopped]').count(), 1);
    assert.equal(await reply.locator('.assistant-acp-metrics').getAttribute('data-clock-state'), 'stopped');
    const stoppedText = await reply.locator('.assistant-acp-metrics').textContent();
    await page.evaluate(() => H.emit('relais.components', { requestId: H.pendingAsk.args.requestId, components: { opencode: { state: 'used', detail: 'Arrivé après l’arrêt' } } }));
    await page.evaluate(() => H.emit('relais.opencode', { requestId: H.pendingAsk.args.requestId, phase: 'answer.first' }));
    await page.waitForTimeout(1200);
    assert.equal(await reply.getByText('Arrivé après l’arrêt').count(), 0);
    assert.equal(await reply.locator('.assistant-acp-metrics').textContent(), stoppedText, 'Le chrono UI doit rester figé après abandon.');

    // Cas complémentaire 38 min 28 : veille/reprise pendant une attente, puis refus du composant.
    // Vérifie séparément le temps réel côté hôte (4 s) et le compteur UI (38 min 28 s), puis remise à zéro sur relance.
    await page.locator('.assistant-bar').getByRole('button', { name: 'Nouvelle conversation', exact: true }).click();
    await page.evaluate(() => {
      H.realDateNow = Date.now;
      H.wallOffset = 0;
      Date.now = () => H.realDateNow() + H.wallOffset;
      H.pendingAsk = null;
    });
    await input.fill('attends cas 38m28'); await input.press('Enter');
    await page.waitForFunction(() => !!H.pendingAsk);
    await page.evaluate(async () => {
      H.leave();
      // Simule 38 min 28 s de veille/reprise sur l'horloge système alors que le traitement hôte dure 4,2 s.
      H.wallOffset = (38 * 60 + 28) * 1000;
      await H.resume();
    });
    reply = replies.last();
    await page.waitForFunction(() => document.querySelector('.assistant-elapsed')?.textContent?.includes('38 min 28 s'));
    assert.match(await reply.locator('.assistant-elapsed').textContent(), /38 min 28 s[\s\S]*reprise après pause/);
    await page.evaluate(() => {
      H.pendingAsk.resolve({
        conversationId: 'c38',
        answer: '',
        draftIssue: 'Le composant a refusé la demande.',
        readingsVerified: true,
        consultation: { searches: 1, read: 1, elapsedMs: 4200, firstUsefulMs: 1800, phases: { startMs: 900, searchMs: 800, readMs: 900, rerankMs: 200, draftMs: 1400, finalPassMs: 1400, finalPassTimedOut: false } },
        components: { meaning: { state: 'used', detail: 'BGE a comparé 2 passages.' }, opencode: { state: 'fallback', detail: 'Le composant a refusé la demande.' } },
        sources: [{ key: 'S1', label: 'Ticket #42 · VPN coupé', text: 'Relancer le client.', ticketId: '42', url: 'https://glpi.exemple.test/front/ticket.form.php?id=42', verifiedSolution: true }],
        similar: [], steps: []
      });
    });
    await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    const metrics = reply.locator('.assistant-acp-metrics');
    assert.equal(await metrics.getAttribute('data-clock-state'), 'error');
    assert.equal(await metrics.getAttribute('data-elapsed-host'), '4200');
    const finalClock = await metrics.textContent();
    assert.match(finalClock, /Traitement 4 s · compteur UI 38 min 28 s/);
    await page.waitForTimeout(1200);
    assert.equal(await metrics.textContent(), finalClock, 'Le chrono UI reste figé en état final après refus du composant.');
    // Relance : le compteur repart à zéro, sans hériter des 38 min 28 s.
    await page.evaluate(() => { Date.now = H.realDateNow; H.wallOffset = 0; H.pendingAsk = null; });
    await reply.getByRole('button', { name: 'Relancer la recherche et la rédaction', exact: true }).click();
    await page.waitForFunction(() => !!H.pendingAsk);
    const restartedClock = await reply.locator('.assistant-elapsed').textContent();
    assert.doesNotMatch(restartedClock, /38 min/, 'Une relance remet le compteur UI à zéro.');
    await page.getByRole('button', { name: 'Arrêter', exact: true }).click();
    await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    // Trente secondes passées dans une autre rubrique : les deux horloges ont avancé ensemble, le poste n’a pas dormi.
    await page.evaluate(() => {
      H.pendingAsk = null; H.perfOffset = 0;
      const now = performance.now.bind(performance);
      performance.now = () => now() + H.perfOffset;
      H.restorePerf = () => { delete performance.now; };
      Date.now = () => H.realDateNow() + H.wallOffset;
    });
    await input.fill('attends autre rubrique'); await input.press('Enter');
    await page.waitForFunction(() => !!H.pendingAsk);
    await page.evaluate(async () => { H.leave(); H.wallOffset = 30000; H.perfOffset = 30000; await H.resume(); });
    reply = replies.last();
    await page.waitForFunction(() => /\b3\d s/.test([...document.querySelectorAll('.assistant-elapsed')].at(-1)?.textContent || ''));
    assert.doesNotMatch(await reply.locator('.assistant-elapsed').textContent(), /reprise après pause/, 'Changer de rubrique n’est pas une mise en veille.');
    await page.getByRole('button', { name: 'Arrêter', exact: true }).click();
    await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    await page.evaluate(() => { Date.now = H.realDateNow; H.wallOffset = 0; H.perfOffset = 0; H.restorePerf(); H.pendingAsk = null; });
    await page.locator('.assistant-bar').getByRole('button', { name: 'Nouvelle conversation', exact: true }).click();
    reply = await ask('mon VPN coupe');
    if (process.env.GLPI_TEST_SCREENSHOTS) {
      await fs.mkdir(process.env.GLPI_TEST_SCREENSHOTS, { recursive: true });
      await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-components-desktop.png'), fullPage: true });
    }
    await page.setViewportSize({ width: 430, height: 900 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth), false);
    if (!await stack.isVisible()) await page.locator('.assistant-status-fold > summary').click();
    await reply.locator('.assistant-engine-summary > summary').click();
    assert.equal(await stack.getByText('OpenCode', { exact: true }).isVisible(), true);
    assert.equal(await reply.getByText('BGE a comparé 5 tickets et 2 fiches intégrées.', { exact: true }).isVisible(), true);
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-components-narrow.png'), fullPage: true });
    await page.evaluate(() => H.leave());
    assert.equal(await page.evaluate(() => H.listeners.get('relais.components').size), 0);
    // The main chat context precedes the model card; BGE and OpenCode remain immediately beside its collapsed catalogue.
    await page.setViewportSize({ width: 1280, height: 1000 });
    await page.evaluate(async () => {
      const { createAssistantSettings } = await import('/js/pages/assistant-settings.js');
      const api = H.api(op => {
        if (op === 'relais.agent.status') return { available: true, modelId: '9b', engineInstalled: true,
          models: [{ id: '9b', name: 'Qwen3.5-9B · Q4_K_M', installed: true, downloadBytes: 5.7e9, recommended: true }],
          meaning: { id: 'bge', name: 'bge-m3 Q4_K_M', installed: true, downloadBytes: 437778496, engineInstalled: true }, vectors: { ready: 35, total: 140, working: true } };
        if (op === 'relais.harness.status') return { available: true, name: 'OpenCode 2.4.2', installed: true, enabled: true, engineInstalled: true, modelReady: true };
        if (op === 'library.relais.status') return { installations: ['https://glpi.exemple.test/'] };
        return {};
      });
      H.settingsController = new AbortController();
      H.settings = createAssistantSettings({ api, signal: H.settingsController.signal, navigate() {}, state: { session: {} } });
      H.root().append(...H.settings.cards.slice(0, 4));
      await H.settings.load();
    });
    assert.deepEqual(await page.locator('.page-content > section.card > .card-heading > h2').allTextContents(), ['Assistant local', 'BGE · Recherche par le sens', 'Reclassement des résultats', 'OpenCode · Recherche et lecture']);
    assert.equal(await page.locator('.assistant-model-catalogue').getAttribute('open'), null);
    await page.locator('[data-setting=assistant-meaning]').getByRole('button', { name: 'Vérifier ou réparer bge-m3 Q4_K_M' }).waitFor();
    await page.locator('[data-setting=assistant-harness]').getByText('Prêt pour les questions', { exact: true }).waitFor();
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-settings-desktop.png'), fullPage: true });
    await page.setViewportSize({ width: 430, height: 900 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth), false);
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-settings-narrow.png'), fullPage: true });
    await page.evaluate(() => { H.settingsController.abort(); H.settings.dispose(); });
    assert.deepEqual(errors, []);
    console.log('PASS Interface OpenCode et BGE · carte des réglages, téléchargement, activation, suspension, retrait, repli dit avant la réponse, en direct et hors connexion.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
