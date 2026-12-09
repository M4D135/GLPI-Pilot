'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1100, height: 900 } });
    page.setDefaultTimeout(5000);
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'https://history.test') return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr"><body><main></main></body></html>' });
      if (!/^\/js\/[\w/-]+\.js$/.test(url.pathname)) return route.abort();
      return route.fulfill({ contentType: 'text/javascript', body: await fs.readFile(path.join(web, url.pathname)) });
    });
    await page.goto('https://history.test/');
    await page.evaluate(async () => {
      const module = await import('/js/pages/relais-conversations.js');
      const at = '2026-12-09T12:30:00Z';
      const H = window.H = { module, calls: [], opened: [], deleted: [], renamed: [], blocked: true, fail: false, hold: null,
        scope: { installation: 'https://glpi-a.example/', source: 'cache' }, sessions: [{ id: 'one', title: 'Imprimante <img src=x>', updatedAt: at, messages: 3 }, { id: 'two', title: 'VPN', updatedAt: at, messages: 2 }] };
      H.api = { async call(name, args) {
        H.calls.push({ name, args: structuredClone(args) });
        if (H.fail) throw new Error('Composant KBZA arrêté.');
        if (args.action === 'glpi-conversations') return { sessions: structuredClone(H.sessions), after: null, hasMore: false };
        if (args.action === 'glpi-conversation-search') return { matches: [{ conversation: 'one', title: H.sessions[0].title, message: 'm1', role: 'user', at, excerpt: 'Le papier ne sort plus <script>alert(1)</script>' }], backend: 'local_native', coverage: 'bounded', withheld: 1 };
        if (args.action === 'glpi-conversation-read') {
          if (H.hold) return new Promise(resolve => { H.resolve = resolve; });
          const id = args.arguments.conversation;
          const reference = { record_type: 'event', id: 'm1', revision: 1, sha256: 'same' };
          return args.arguments.after ? { id, title: 'Imprimante', restorable: true, messages: [{ id: 'm1', role: 'user', content: ' suite', offset: 2, complete: true, totalChars: 8, reference, at }], after: null, hasMore: false }
            : { id, title: 'Imprimante', restorable: true, messages: [
              { id: 'm1', role: 'user', content: 'A😀', offset: 0, complete: false, totalChars: 8, reference, at },
              { id: 'm2', role: 'assistant', content: 'SECRET NE PAS MONTRER', withheld: true, sources: [{ key: 'secret' }], at },
              { id: 'm3', role: 'system', content: 'PROMPT À NE PAS RESTAURER', at }
            ], actions: [{ execute: 'forbidden' }], after: 'opaque-cursor', hasMore: true };
        }
        if (args.action === 'glpi-conversation-rename') { H.sessions.find(item => item.id === args.arguments.conversation).title = args.arguments.title; return { id: args.arguments.conversation, title: args.arguments.title }; }
        if (args.action === 'glpi-conversation-delete') {
          if (H.blocked) return { deleted: false, state: 'blocked', message: 'Une correction protège encore cet échange.' };
          H.sessions = H.sessions.filter(item => item.id !== args.arguments.conversation); return { deleted: true, id: args.arguments.conversation };
        }
        throw new Error('Unknown action ' + args.action);
      } };
      H.controller = new AbortController();
      H.panel = module.relaisConversations({ api: H.api, signal: H.controller.signal, getScope: () => H.scope,
        onOpen: value => H.opened.push(structuredClone(value)), onDelete: id => H.deleted.push(id), onRename: value => H.renamed.push(value), onNew: () => H.fresh = true });
      document.querySelector('main').append(H.panel.node); await H.panel.refresh();
    });
    assert.equal(await page.getByRole('listitem').count(), 2);
    assert.equal(await page.locator('img,script').count(), 0, 'Untrusted conversation titles are text.');
    await page.getByRole('button', { name: 'Ouvrir Imprimante <img src=x>', exact: true }).click();
    let restored = await page.evaluate(() => H.opened.at(-1));
    assert.equal(restored.messages.length, 2, 'Only user/assistant messages are restored.');
    assert.equal(restored.messages[1].content, ''); assert.deepEqual(restored.messages[1].sources, []);
    assert.equal(restored.actions, undefined); assert.equal(restored.displayOnly, true);
    await page.getByRole('button', { name: 'Charger la suite de cette conversation', exact: true }).click();
    restored = await page.evaluate(() => H.opened.at(-1));
    assert.equal(restored.messages[0].content, 'A😀 suite', 'Offsets use Unicode code points, not UTF-16 units.');
    assert.equal(restored.hasMore, false);
    await page.getByLabel('Rechercher dans les conversations', { exact: true }).fill('papier');
    await page.getByLabel('Rechercher dans les conversations', { exact: true }).press('Enter');
    await page.getByText('Recherche par mots et par le sens.', { exact: false }).waitFor();
    assert.equal(await page.locator('script').count(), 0, 'Untrusted search excerpts are text.');
    assert.match(await page.getByRole('status').textContent(), /masqués/);
    await page.evaluate(() => H.panel.clearSearch());
    await page.getByRole('button', { name: 'Renommer VPN', exact: true }).click();
    await page.getByLabel('Nouveau titre', { exact: true }).fill('Accès VPN du lundi');
    await page.getByRole('button', { name: 'Enregistrer', exact: true }).click();
    await page.getByRole('button', { name: 'Ouvrir Accès VPN du lundi', exact: true }).waitFor();
    assert.equal((await page.evaluate(() => H.calls.find(item => item.args.action === 'glpi-conversation-rename'))).args.confirmed, true);
    await page.getByRole('button', { name: 'Supprimer Accès VPN du lundi', exact: true }).click();
    await page.getByRole('button', { name: 'Supprimer définitivement', exact: true }).click();
    await page.getByText('Une correction protège encore cet échange.', { exact: true }).waitFor();
    assert.equal(await page.getByRole('dialog').count(), 1, 'Blocked deletion keeps the explanation open.');
    assert.equal(await page.getByRole('listitem').count(), 2, 'Blocked deletion preserves the history row.');
    await page.evaluate(() => H.blocked = false);
    await page.getByRole('button', { name: 'Supprimer définitivement', exact: true }).click();
    await page.waitForFunction(() => H.deleted.includes('two'));
    assert.equal(await page.getByRole('listitem').count(), 1);
    await page.evaluate(async () => { H.fail = true; await H.panel.refresh(); });
    assert.match(await page.getByRole('status').textContent(), /Historique indisponible.*KBZA/);
    assert.doesNotMatch(await page.getByRole('status').textContent(), /Aucune conversation/);
    await page.evaluate(async () => {
      H.fail = false; H.hold = true; H.before = H.opened.length; H.pending = H.panel.open('one');
      await new Promise(resolve => setTimeout(resolve, 20));
      H.scope = { installation: 'https://glpi-b.example/', source: 'live' }; H.sessions = [];
      await H.panel.refresh();
      H.resolve({ id: 'one', title: 'STALE PRIVATE TITLE', messages: [], restorable: true, hasMore: false }); await H.pending;
    });
    assert.equal(await page.evaluate(() => H.opened.length === H.before), true, 'An old scope cannot restore a conversation after a switch.');
    assert.equal(await page.getByRole('listitem').count(), 0);
    await page.evaluate(async () => { H.scope = { installation: '', source: 'cache' }; await H.panel.refresh(); });
    assert.equal((await page.evaluate(() => H.calls.at(-1))).args.installation, '', 'Local history works before an installation is configured.');
    assert.equal((await page.evaluate(() => H.calls.at(-1))).args.source, 'cache');
    await page.evaluate(async () => { H.count = H.calls.length; H.scope = { installation: '', source: 'live' }; await H.panel.refresh(); });
    assert.equal(await page.evaluate(() => H.calls.length === H.count), true, 'Live history still requires an installation.');
    assert.match(await page.getByRole('status').textContent(), /Choisissez une installation/);
    await page.evaluate(() => {
      const changed = H.module.mergeConversationPages({ id: 'x', messages: [{ id: 'm', content: 'old', offset: 0, reference: { sha256: 'old' } }] },
        { id: 'x', messages: [{ id: 'm', content: 'changed', offset: 3, reference: { sha256: 'new' } }] });
      H.changed = changed;
      document.querySelector('main').append(H.module.conversationSourceCard({ key: 'C1', conversationId: 'one', title: '<b>Titre</b>', role: 'assistant', at: '2026-12-09T12:30:00Z', text: '<img src=x>Ancienne proposition.', correctionNotice: 'Cette proposition a été corrigée.' }, { onOpen: id => H.citationOpened = id }));
    });
    assert.equal(await page.evaluate(() => H.changed.messages[0].withheld), true, 'Changed message versions are not spliced together.');
    assert.equal(await page.locator('img,b').count(), 0);
    assert.equal(await page.locator('.assistant-conversation-source').getAttribute('tabindex'), '-1');
    assert.equal(await page.locator('.assistant-conversation-source > p').filter({ hasText: 'Cette proposition a été corrigée.' }).count(), 1);
    assert.doesNotMatch(await page.locator('.assistant-conversation-source blockquote').textContent(), /corrigée/, 'A correction notice does not modify the cited historical passage.');
    await page.getByRole('button', { name: 'Ouvrir cette conversation', exact: true }).click();
    assert.equal(await page.evaluate(() => H.citationOpened), 'one');
    await page.evaluate(async () => { H.controller.abort(); H.count = H.calls.length; await H.panel.refresh(); });
    assert.equal(await page.evaluate(() => H.calls.length === H.count), true, 'Disposed panels make no new backend request.');
    assert.deepEqual(errors, []);
    console.log('PASS conversation history UI: scope, hybrid search, guarded restoration, Unicode fragments, rename, blocked/delete, unavailable, stale response, source card.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
