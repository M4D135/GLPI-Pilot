'use strict';
// Document management and citations use synthetic text only. No user file or GLPI session is read.
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
    page.setDefaultTimeout(8000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
    const styles = [...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => `<link rel="stylesheet" href="/${match[1]}">`).join('');
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'https://documents.test') return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">'
        + styles + '</head><body><main class="workspace"><div class="page-content"></div></main></body></html>' });
      if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
      return route.fulfill({ contentType: url.pathname.endsWith('.css') ? 'text/css' : 'text/javascript', body: await fs.readFile(path.join(web, url.pathname)) });
    });
    async function setup() {
      await page.goto('https://documents.test/');
      await page.evaluate(() => {
        const H = window.H = { ops: [], listeners: new Map(), controller: new AbortController(), live: false, hasTickets: false, profile: 'tech' };
        H.calls = op => H.ops.filter(item => item.op === op).map(item => item.args);
        H.emit = (name, value) => { if (name === 'relais.vectors.progress') H.vectors = value;
          for (const fn of [...H.listeners.get(name) || []]) fn(value); };
        H.document = (id, format, name) => ({ id, format, name, bytes: 18200, importedAt: '2026-12-08T10:00:00Z', enabled: true,
          passages: 2, indexed: 2, analyzed: 2, analysisState: 'ready', analysisDetail: 'Résumé préparé sur ce poste.', indexState: 'ready', indexDetail: '',
          summary: 'Procédure locale de connexion VPN.', modelId: 'qwen3.5-9b', warnings: [] });
        H.status = { formats: ['pdf', 'docx', 'md', 'txt', 'xlsx'], modelAvailable: true, meaningAvailable: true, job: { state: 'idle' }, documents: [
          H.document('d1', 'pdf', 'Procédure VPN.pdf'), H.document('d2', 'docx', 'Accueil.docx'), H.document('d3', 'md', 'Équipe.md'),
          H.document('d4', 'txt', 'Notes.txt'), H.document('d5', 'xlsx', 'Parc.xlsx')] };
        H.citation = { documentId: 'd1', passageId: 'p2', name: 'Procédure VPN.pdf', location: 'Page 2', documentHash: 'doc-sha', contentHash: 'passage-sha',
          excerpt: 'Fermez le client VPN puis ouvrez-le de nouveau.', key: 'document:p2' };
        H.api = {
          on(name, fn) { if (!H.listeners.has(name)) H.listeners.set(name, new Set()); H.listeners.get(name).add(fn); return () => H.listeners.get(name).delete(fn); },
          async call(op, args = {}) {
            H.ops.push({ op, args });
            if (op.startsWith('relais.documents.') && H.profile === 'user') throw new Error('Un profil Utilisateur ne doit jamais lire les documents privés.');
            if (op === 'relais.documents.status') {
              if (H.deferStatus) { H.deferStatus = false; const old = structuredClone(H.status); return new Promise(resolve => H.resolveStatus = () => resolve(old)); }
              return structuredClone(H.status);
            }
            if (op === 'relais.documents.import') {
              if (H.cancelImport) return { cancelled: true };
              if (H.importWorking) H.status.job = { state: 'working', phase: 'import', message: 'Import en cours.' };
              H.status.documents.push(H.document('d6', 'txt', 'Nouvelle notice.txt')); return { started: true };
            }
            if (op === 'relais.documents.enable') { H.status.documents.find(item => item.id === args.id).enabled = args.enabled; return { enabled: args.enabled }; }
            if (op === 'relais.documents.process') {
              H.status.job = { state: 'working', phase: 'analysis', documentId: args.id, completed: 1, total: 2, message: 'Analyse locale du document en cours.' };
              H.emit('relais.documents.progress', H.status.job); return { started: true };
            }
            if (op === 'relais.documents.cancel') {
              H.status.job = { state: 'cancelled', message: 'Préparation interrompue ; les passages prêts sont conservés.' };
              H.emit('relais.documents.progress', H.status.job); return { cancelled: true };
            }
            if (op === 'relais.documents.remove') {
              H.status.documents = H.status.documents.filter(item => item.id !== args.id); return { removed: true };
            }
            if (op === 'relais.documents.read' && H.longDocument && !args.passageId) {
              const all = Array.from({ length: 42 }, (_, index) => ({ id: 'cell-' + index, location: 'Feuille Inventaire · A' + (index + 1) + ':D' + (index + 1), text: 'Matériel ' + (index + 1) }));
              const offset = args.offset || 0; return { document: H.status.documents.find(item => item.id === args.id), summary: 'Liste du parc.',
                passages: all.slice(offset, offset + 40), offset, total: 42, more: offset + 40 < 42 };
            }
            if (op === 'relais.documents.read') return { document: H.status.documents.find(item => item.id === args.id), summary: '<script>window.documentInjected = true</script>',
              passages: args.passageId ? [{ id: args.passageId, location: 'Page 2', text: H.citation.excerpt }]
                : [{ id: 'p1', location: 'Page 1', text: '<img src=x onerror="window.documentInjected = true">\nfile:///private/secret.txt' }, { id: 'p2', location: 'Page 2', text: H.citation.excerpt }] };
            if (op === 'relais.agent.status') return { available: H.live || H.profile === 'user', canConnect: false, installation: 'https://glpi.exemple.test/',
              engineInstalled: true, installed: true, modelId: '9b', models: [{ id: '9b', name: 'Qwen3.5-9B', installed: true }],
              meaning: { id: 'bge', name: 'BGE-M3', installed: true, downloadBytes: 437000000 }, vectors: H.vectors || { ready: 0, total: 0, installed: true }, profile: { active: H.profile, choices: [H.profile] } };
            if (op === 'library.relais.status') return { installations: H.hasTickets ? ['https://glpi.exemple.test/'] : [], installed: true, model: 'Qwen3.5-9B', documentsAvailable: true };
            if (op === 'relais.harness.status') return { available: true, name: 'OpenCode 2.4.2', installed: true, enabled: true, engineInstalled: true, modelReady: true };
            if (op === 'library.relais.action.prepare') return { state: 'search' };
            if (op === 'library.relais.ask' || op === 'relais.agent.ask') {
              if (!args.documents) return { mode: 'chat', conversationId: 'chat-only', answer: 'Bonjour.', message: 'Bonjour.', sources: [], points: [] };
              return { mode: H.excerpts ? 'sources' : 'written', conversationId: 'documents-live', answer: 'Relancez le client VPN [1].', message: 'Relancez le client VPN [1].',
                points: [{ sourceKey: 'document:p2', document: H.citation, quote: H.citation.excerpt, also: [] }],
                sources: op === 'relais.agent.ask' ? [{ key: 'document:p2', document: H.citation, label: 'Procédure VPN.pdf · Page 2', text: H.citation.excerpt, verifiedSolution: false, ticketId: '', url: '' }] : [],
                components: { meaning: { state: 'used', detail: '1 document comparé par BGE.', documents: 1 }, opencode: { state: 'used', detail: 'OpenCode a cherché et lu le document.', calls: 2 } },
                steps: [], similar: [], unverified: [], mark: '' };
            }
            return {};
          }
        };
      });
    }
    const ops = name => page.evaluate(name => H.calls(name), name);
    await setup();
    await page.evaluate(async () => {
      const { relaisDocumentsCard } = await import('/js/pages/relais-documents.js');
      H.card = relaisDocumentsCard({ api: H.api, signal: H.controller.signal });
      document.querySelector('.page-content').append(H.card.node); await H.card.load();
    });
    const card = page.locator('[data-setting=assistant-documents]');
    assert.equal(await card.locator('.assistant-document').count(), 5);
    assert.match(await card.textContent(), /PDF, DOCX, Markdown, TXT et XLSX/);
    assert.equal(await card.getByLabel('Chercher dans les documents', { exact: true }).isChecked(), true);
    await page.evaluate(async () => { H.status.modelAvailable = false; H.status.meaningAvailable = false; await H.card.load(); });
    assert.match(await card.textContent(), /Modèle local absent/); assert.match(await card.textContent(), /BGE absent/);
    await page.evaluate(() => { H.cancelImport = true; });
    await card.getByRole('button', { name: 'Importer des documents…', exact: true }).click();
    assert.equal(await card.locator('.assistant-document').count(), 5);
    await page.evaluate(() => { H.cancelImport = false; H.importWorking = true; H.status.modelAvailable = true; H.status.meaningAvailable = true; });
    await card.getByRole('button', { name: 'Importer des documents…', exact: true }).click();
    await card.getByRole('list', { name: 'Documents de l’assistant' }).getByText('Nouvelle notice.txt', { exact: true }).waitFor();
    await page.waitForFunction(() => { const button = document.querySelector('.assistant-documents > .toolbar button'); return button.disabled && !button.hasAttribute('aria-busy'); });
    await page.evaluate(() => { H.status.job = { state: 'idle' }; H.emit('relais.documents.progress', H.status.job); });
    await card.getByLabel('Utiliser Accueil.docx', { exact: true }).uncheck();
    await page.waitForFunction(() => H.status.documents.find(item => item.id === 'd2').enabled === false);
    assert.deepEqual((await ops('relais.documents.enable')).at(-1), { id: 'd2', enabled: false });
    await card.getByRole('button', { name: 'Préparer ou reprendre Procédure VPN.pdf', exact: true }).click();
    await card.getByRole('button', { name: 'Arrêter la préparation', exact: true }).waitFor();
    assert.deepEqual((await ops('relais.documents.process')).at(-1), { id: 'd1' });
    await card.getByRole('button', { name: 'Arrêter la préparation', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('.assistant-documents-progress').textContent.includes('Préparation interrompue'));
    assert.equal((await ops('relais.documents.cancel')).length, 1);
    await card.getByRole('button', { name: 'Consulter Procédure VPN.pdf', exact: true }).click();
    let viewer = page.getByRole('dialog', { name: 'Procédure VPN.pdf', exact: true });
    await viewer.waitFor();
    assert.match(await viewer.textContent(), /Page 1/); assert.match(await viewer.textContent(), /<img src=x/);
    assert.equal(await viewer.locator('img,script,iframe,a[href^="file:"]').count(), 0);
    assert.equal(await page.evaluate(() => !!window.documentInjected), false);
    await viewer.getByRole('button', { name: 'Fermer', exact: true }).click();
    await page.evaluate(() => { H.longDocument = true; });
    await card.getByRole('button', { name: 'Consulter Parc.xlsx', exact: true }).click();
    viewer = page.getByRole('dialog', { name: 'Parc.xlsx', exact: true }); await viewer.waitFor();
    assert.equal(await viewer.locator('.assistant-document-passage').count(), 40);
    await viewer.getByRole('button', { name: 'Afficher les passages suivants', exact: true }).click();
    await viewer.getByText('Feuille Inventaire · A42:D42', { exact: true }).waitFor();
    assert.equal(await viewer.locator('.assistant-document-passage').count(), 42);
    assert.deepEqual((await ops('relais.documents.read')).at(-1), { id: 'd5', offset: 40 });
    assert.equal(await viewer.getByRole('button', { name: 'Afficher les passages suivants', exact: true }).isVisible(), false);
    await viewer.getByRole('button', { name: 'Fermer', exact: true }).click();
    await page.evaluate(() => { H.longDocument = false; H.status.job = { state: 'done', message: 'Import terminé avec un élément à vérifier.',
      issues: [{ name: 'Archive protégée.pdf', message: 'Le fichier est protégé par un mot de passe.' }] }; H.emit('relais.documents.progress', H.status.job); });
    assert.match(await card.getByRole('list', { name: 'Documents à vérifier', exact: true }).textContent(), /Archive protégée.pdf : Le fichier est protégé/);
    await card.getByRole('button', { name: 'Retirer Accueil.docx', exact: true }).click();
    await page.getByRole('dialog', { name: 'Retirer ce document ?' }).getByRole('button', { name: 'Annuler', exact: true }).click();
    assert.equal((await ops('relais.documents.remove')).length, 0);
    await card.getByRole('button', { name: 'Retirer Accueil.docx', exact: true }).click();
    await page.getByRole('dialog', { name: 'Retirer ce document ?' }).getByRole('button', { name: 'Retirer le document', exact: true }).click();
    await card.getByText('Accueil.docx', { exact: true }).waitFor({ state: 'detached' });
    assert.deepEqual((await ops('relais.documents.remove')).at(-1), { id: 'd2' });
    // A snapshot read before progress must not erase the newer activity when it returns.
    await page.evaluate(() => { H.deferStatus = true; void H.card.load(); });
    await page.waitForFunction(() => typeof H.resolveStatus === 'function');
    await page.evaluate(() => { H.status.job = { state: 'working', documentId: 'd1', completed: 1, total: 3, message: 'BGE prépare le deuxième passage.' };
      H.emit('relais.documents.progress', H.status.job); H.resolveStatus(); });
    assert.match(await card.locator('.assistant-documents-progress').textContent(), /BGE prépare le deuxième passage/);
    await page.setViewportSize({ width: 430, height: 900 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    if (process.env.GLPI_TEST_SCREENSHOTS) { await fs.mkdir(process.env.GLPI_TEST_SCREENSHOTS, { recursive: true });
      await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-documents-narrow.png'), fullPage: true }); }
    await page.evaluate(() => H.controller.abort());
    assert.equal(await page.evaluate(() => H.listeners.get('relais.documents.progress').size), 0);

    // A document-only workstation can ask locally, with no installation GLPI selected.
    await setup(); await page.setViewportSize({ width: 1280, height: 900 });
    await page.evaluate(async () => {
      const { savePreference } = await import('/js/assistant-preferences.js');
      for (const [name, value] of [['source', 'auto'], ['documents', 'on'], ['memory', 'off'], ['model', 'on']]) savePreference(name, value);
      const { renderRelais } = await import('/js/pages/relais.js');
      H.leave = await renderRelais({ root: document.querySelector('.page-content'), api: H.api, state: { session: { profile: { active: 'tech' } } }, signal: H.controller.signal, navigate: () => {} });
    });
    const input = page.getByLabel('Question à l’assistant', { exact: true });
    await input.waitFor();
    const replies = page.locator('.assistant-msg.is-assistant');
    async function ask(text) { const before = await replies.count(); await input.fill(text); await page.getByRole('button', { name: 'Envoyer', exact: true }).click();
      await page.waitForFunction(count => document.querySelectorAll('.assistant-msg.is-assistant').length > count && !document.querySelector('.assistant-msg.is-pending'), before); return replies.last(); }
    let reply = await ask('Quelle est la procédure VPN dans mes documents ?');
    assert.deepEqual([(await ops('library.relais.ask')).at(-1).installation, (await ops('library.relais.ask')).at(-1).documents], ['', true]);
    assert.equal(await reply.locator('.assistant-source.is-document').count(), 1);
    assert.match(await reply.textContent(), /Procédure VPN.pdf/); assert.match(await reply.textContent(), /Page 2/);
    assert.match(await reply.locator('.assistant-components-used').textContent(), /1 document comparé par BGE/);
    await reply.getByRole('button', { name: 'Lire le passage', exact: true }).click();
    viewer = page.getByRole('dialog', { name: 'Procédure VPN.pdf', exact: true }); await viewer.waitFor();
    assert.deepEqual((await ops('relais.documents.read')).at(-1), { id: 'd1', passageId: 'p2' });
    assert.equal(await viewer.locator('.assistant-document-passage').count(), 1);
    await viewer.getByRole('button', { name: 'Fermer', exact: true }).click();
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-documents-conversation.png'), fullPage: true });
    // Document indexing changes BGE availability even when all ticket vectors are ready.
    const bge = page.locator('.assistant-components [data-component=meaning]');
    // The page folds its engines in a narrow window, which this one has just been.
    if (!await bge.isVisible()) await page.locator('.assistant-status-fold > summary').click();
    await page.evaluate(() => {
      H.emit('relais.vectors.progress', { installed: true, ready: 4, total: 4, state: 'ready', working: false });
      Object.assign(H.status.documents[0], { indexed: 1, indexState: 'partial' }); H.emit('relais.documents.progress', H.status.job);
    });
    await bge.getByText('Index partiel', { exact: true }).waitFor();
    assert.match(await bge.textContent(), /4 \/ 4 résolutions prêtes/);
    assert.match(await bge.textContent(), /9 \/ 10 passages de documents prêts/);
    await page.evaluate(() => { H.status.job = { state: 'working', phase: 'embedding', documentId: 'd1', message: 'BGE prépare le dernier passage.' };
      H.emit('relais.documents.progress', H.status.job); });
    await bge.getByText('Indexation en cours', { exact: true }).waitFor();
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-documents-indexing.png'), fullPage: true });
    await page.evaluate(() => { H.status.job.state = 'paused'; H.emit('relais.documents.progress', H.status.job); });
    await bge.getByText('Indexation en pause', { exact: true }).waitFor();
    await page.evaluate(() => { H.status.job.state = 'done'; Object.assign(H.status.documents[0], { indexState: 'failed', indexDetail: 'Le lot BGE a échoué.' });
      H.emit('relais.documents.progress', H.status.job); });
    await bge.getByText('Index partiel', { exact: true }).waitFor();
    await bge.getByText(/Le lot BGE a échoué/).waitFor();
    assert.match(await bge.textContent(), /Le lot BGE a échoué/);
    assert.match(await bge.textContent(), /4 \/ 4 résolutions prêtes/);
    assert.match(await bge.textContent(), /Les tickets et passages déjà prêts restent disponibles/);
    await page.evaluate(() => H.emit('relais.vectors.progress', { installed: false, state: 'unavailable' }));
    await bge.getByText('À installer', { exact: true }).waitFor();
    await page.evaluate(() => H.emit('relais.vectors.progress', { installed: true, state: 'unavailable' }));
    await bge.getByText('Moteur indisponible', { exact: true }).waitFor();
    await page.evaluate(() => { H.emit('relais.vectors.progress', { installed: true, ready: 0, total: 0, state: 'ready', working: false });
      Object.assign(H.status.documents[0], { indexed: 2, indexState: 'ready', indexDetail: '' }); H.status.job = { state: 'idle' };
      H.emit('relais.documents.progress', H.status.job); });
    await bge.getByText('Disponible', { exact: true }).waitFor();
    const firstConversation = (await ops('library.relais.ask')).at(-1).conversationId;
    await page.getByLabel('Chercher dans les documents', { exact: true }).uncheck();
    // Conversation and memory remain available even with no tickets or enabled documents.
    assert.equal(await input.isVisible(), true);
    reply = await ask('Bonjour.');
    assert.equal((await ops('library.relais.ask')).at(-1).documents, false);
    assert.equal(await reply.locator('.assistant-source.is-document').count(), 0);
    await page.getByLabel('Chercher dans les documents', { exact: true }).check();
    reply = await ask('Retrouve le passage de la procédure.');
    assert.notEqual((await ops('library.relais.ask')).at(-1).conversationId, firstConversation);
    assert.equal((await ops('library.relais.ask')).at(-1).previous, '');
    await page.evaluate(() => { H.excerpts = true; });
    reply = await ask('Cite exactement le document.');
    assert.equal(await reply.locator('.assistant-source.is-document').count(), 1);
    assert.equal(await reply.locator('.assistant-points li').count(), 1);
    // Same citation in a live conversation, then no document route once the choice is disabled.
    await page.evaluate(() => { H.live = true; H.excerpts = false; H.hasTickets = true; H.emit('session.changed', {}); });
    await page.getByText(/^Fiches de glpi\.exemple\.test( · |$)/).waitFor();
    await page.getByRole('button', { name: 'GLPI en direct', exact: true }).click();
    reply = await ask('Cherche la procédure VPN.');
    assert.equal((await ops('relais.agent.ask')).at(-1).documents, true);
    assert.equal(await reply.locator('.assistant-source.is-document').count(), 1);
    await page.getByLabel('Chercher dans les documents', { exact: true }).uncheck();
    reply = await ask('Bonjour');
    assert.equal((await ops('relais.agent.ask')).at(-1).documents, false);
    assert.equal(await reply.locator('.assistant-source.is-document').count(), 0);
    await page.getByRole('button', { name: 'Documents', exact: true }).click();
    const manager = page.getByRole('dialog', { name: 'Documents de l’assistant', exact: true }); await manager.waitFor();
    await manager.getByRole('list', { name: 'Documents de l’assistant' }).getByText('Parc.xlsx', { exact: true }).waitFor();
    assert.equal(await manager.getByLabel('Chercher dans les documents', { exact: true }).isChecked(), false);
    await manager.getByRole('button', { name: 'Fermer', exact: true }).click();
    await page.evaluate(() => H.controller.abort());

    // The full settings screen keeps document management near BGE and OpenCode, with the same preference.
    await setup();
    await page.evaluate(async () => {
      const { savePreference } = await import('/js/assistant-preferences.js'); savePreference('documents', 'on');
      const { createAssistantSettings } = await import('/js/pages/assistant-settings.js');
      H.settings = createAssistantSettings({ api: H.api, signal: H.controller.signal, state: { session: { profile: { active: 'tech' } } }, navigate: () => {} });
      document.querySelector('.page-content').append(...H.settings.cards); await H.settings.load();
    });
    await page.locator('[data-setting=assistant-documents]').getByRole('list', { name: 'Documents de l’assistant' }).getByText('Procédure VPN.pdf', { exact: true }).waitFor();
    const settingsOrder = await page.locator('.page-content > [data-setting]').evaluateAll(nodes => nodes.map(node => node.dataset.setting));
    assert.equal(settingsOrder.indexOf('assistant-documents'), settingsOrder.indexOf('assistant-harness') + 1);
    assert.ok(settingsOrder.indexOf('assistant-documents') < settingsOrder.indexOf('assistant-source'));
    if (process.env.GLPI_TEST_SCREENSHOTS) await page.screenshot({ path: path.join(process.env.GLPI_TEST_SCREENSHOTS, 'assistant-documents-settings.png'), fullPage: true });
    await page.evaluate(() => H.controller.abort());

    // Private document inventory is not fetched by the user-facing profile, even with its workstation preference on.
    await setup();
    await page.evaluate(async () => {
      H.profile = 'user';
      const { savePreference } = await import('/js/assistant-preferences.js'); savePreference('documents', 'on');
      const { renderRelais } = await import('/js/pages/relais.js');
      await renderRelais({ root: document.querySelector('.page-content'), api: H.api, state: { session: { profile: { active: 'user' } } }, signal: H.controller.signal });
    });
    assert.equal(await page.getByRole('button', { name: 'Documents', exact: true }).count(), 0);
    assert.equal((await ops('relais.documents.status')).length, 0);
    await page.getByLabel('Décrire le problème', { exact: true }).fill('Bonjour');
    await page.getByRole('button', { name: 'Envoyer', exact: true }).click();
    await page.waitForFunction(() => !document.querySelector('.assistant-msg.is-pending'));
    assert.equal((await ops('relais.agent.ask')).at(-1).documents, false);
    await page.evaluate(() => H.controller.abort());
    await page.evaluate(async () => {
      H.controller = new AbortController();
      const { createAssistantSettings } = await import('/js/pages/assistant-settings.js');
      H.settings = createAssistantSettings({ api: H.api, signal: H.controller.signal, state: { session: { profile: { active: 'user' } } }, navigate: () => {} });
      document.querySelector('.page-content').replaceChildren(...H.settings.cards); await H.settings.load();
    });
    assert.equal(await page.locator('[data-setting=assistant-documents]').isVisible(), false);
    assert.equal((await ops('relais.documents.status')).length, 0);
    await page.evaluate(() => H.controller.abort());
    assert.deepEqual(errors, []);
    console.log('PASS Documents de l’assistant · cinq formats, import/erreurs, préparation/arrêt, exclusion/retrait, texte sûr, pagination et localisations, citations live/local, documents seuls et séparation du profil Utilisateur.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
