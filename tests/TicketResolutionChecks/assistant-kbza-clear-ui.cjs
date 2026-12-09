'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1100, height: 1000 } });
    page.setDefaultTimeout(5000);
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'https://clear.test') return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr"><body><main></main></body></html>' });
      if (!/^\/js\/[\w/-]+\.js$/.test(url.pathname)) return route.abort();
      return route.fulfill({ contentType: 'text/javascript', body: await fs.readFile(path.join(web, url.pathname)) });
    });
    await page.goto('https://clear.test/');
    await page.evaluate(async () => {
      const module = await import('/js/pages/assistant-kbza.js');
      const H = window.H = { module, calls: [], cleared: [], scope: { source: 'cache', installation: 'glpi-a' },
        plan: { state: 'ready', revision: 'a'.repeat(64), scope: 'opaque-a', scopeWide: true,
          scopeLabel: 'Espace de l’atelier <img src=x>', installationLabel: 'GLPI atelier', audience: 'technical',
          counts: { conversations: 3, messages: 50, learnings: 4, consolidations: 2, corrections: 1, backups: 2 }, files: 15, bytes: 10240 },
        status: { installed: true, available: false, erasurePending: true, state: 'erasure_pending', message: 'Un effacement a été interrompu.' } };
      H.api = { async call(name, args) {
        H.calls.push({ name, args: structuredClone(args) });
        if (name === 'relais.kbza.status') return structuredClone(H.status);
        if (args.action === 'glpi-space-clear-plan') {
          if (H.hold) return new Promise(resolve => { H.resolve = resolve; });
          return structuredClone(H.plan);
        }
        if (args.action === 'glpi-space-clear-apply') {
          if (H.reject) throw new Error('space_clear_plan_stale');
          H.status = { installed: true, available: true, installation: 'glpi-a', spaces: ['glpi-a'] };
          return { state: 'cleared', scopeWide: true, noResurrection: true, scope: H.plan.scope };
        }
        if (args.action === 'import-sessions') return { sessions: [] };
        if (args.action === 'glpi-conversations') return { sessions: H.historyCleared ? [] : [{ id: 'thread', title: 'Fil protégé', messages: 5 }], after: null, hasMore: false };
        if (args.action === 'glpi-conversation-delete') return { deleted: false, state: 'blocked', message: 'Une consolidation protège encore ce fil.', nextAction: 'glpi-space-clear-plan' };
        throw new Error('Unexpected action: ' + args.action);
      } };
      H.open = async () => {
        H.controller = new AbortController();
        H.modal = module.openKbzaSpaceClear({ api: H.api, signal: H.controller.signal, place: H.scope,
          getPlace: () => H.scope, onCleared: value => H.cleared.push(value) });
        await H.modal.ready;
      };
      await H.open();
    });
    const actions = name => page.evaluate(action => H.calls.filter(item => item.args.action === action), name);
    const confirm = page.getByRole('checkbox', { name: 'Je confirme l’effacement de toutes les conversations et connaissances de cet espace.', exact: true });
    const erase = page.getByRole('button', { name: 'Effacer tout cet espace définitivement', exact: true });
    assert.equal(await erase.isDisabled(), true, 'Reviewing a plan is not confirmation.');
    assert.match(await page.locator('.assistant-kbza-clear-preview').textContent(), /GLPI atelier.*administrateur \/ technicien/);
    assert.deepEqual(await page.locator('.assistant-kbza-clear-preview dd').allTextContents(), ['3', '50', '4', '2', '1', '2']);
    assert.equal(await page.locator('img,script').count(), 0, 'Scope labels are plain text.');
    await page.getByRole('button', { name: 'Annuler', exact: true }).click();
    assert.equal((await actions('glpi-space-clear-apply')).length, 0, 'Cancelling the preview never erases.');

    await page.evaluate(() => H.open());
    await confirm.check();
    await page.evaluate(() => { H.scope = { source: 'live', installation: 'glpi-b' }; });
    await erase.click();
    assert.equal((await actions('glpi-space-clear-apply')).length, 0, 'A changed source/installation invalidates consent.');
    assert.match(await page.locator('.assistant-kbza-clear [role=status]').textContent(), /espace sélectionné a changé/);
    assert.equal(await page.locator('.assistant-kbza-clear-preview').textContent(), '');
    await page.getByRole('button', { name: 'Annuler', exact: true }).click();

    await page.evaluate(async () => { H.scope = { source: 'cache', installation: 'glpi-a' }; H.plan.state = 'interrupted'; await H.open(); });
    await page.getByRole('button', { name: 'Reprendre l’effacement définitif', exact: true }).waitFor();
    assert.match(await page.locator('.assistant-kbza-clear [role=status]').textContent(), /interrompu.*confirmation/);
    await confirm.check();
    await page.evaluate(() => { H.reject = true; });
    await page.getByRole('button', { name: 'Reprendre l’effacement définitif', exact: true }).click();
    await page.getByText('space_clear_plan_stale', { exact: false }).waitFor();
    assert.equal((await actions('glpi-space-clear-apply')).length, 1);
    const countBeforeRefresh = (await actions('glpi-space-clear-plan')).length;
    await page.waitForTimeout(80);
    assert.equal((await actions('glpi-space-clear-plan')).length, countBeforeRefresh, 'A stale plan does not refresh or apply itself.');
    await page.evaluate(() => { H.reject = false; H.plan.revision = 'b'.repeat(64); });
    await page.getByRole('button', { name: 'Actualiser l’aperçu', exact: true }).click();
    assert.equal(await confirm.isChecked(), false, 'A new plan requires a new explicit confirmation.');
    await confirm.check();
    await page.getByRole('button', { name: 'Reprendre l’effacement définitif', exact: true }).click();
    await page.waitForFunction(() => H.cleared.length === 1);
    const applied = (await actions('glpi-space-clear-apply')).at(-1).args;
    assert.equal(applied.confirmed, true);
    assert.equal(applied.installation, 'glpi-a'); assert.equal(applied.source, 'cache');
    assert.deepEqual(applied.arguments, { revision: 'b'.repeat(64), acknowledge: 'all-conversations-and-knowledge' });
    assert.equal(await page.getByRole('dialog').count(), 0);

    await page.evaluate(async () => { H.plan.scopeLabel = ''; await H.open(); });
    assert.match(await page.locator('.assistant-kbza-clear [role=status]').textContent(), /aperçu est incomplet/);
    assert.equal(await erase.isDisabled(), true, 'Missing server scope labels prevent destructive confirmation.');
    await page.evaluate(() => H.controller.abort());
    assert.equal(await page.getByRole('dialog').count(), 0, 'Leaving the owning panel closes the confirmation.');

    await page.evaluate(async () => {
      H.plan.scopeLabel = 'Espace atelier'; H.plan.state = 'ready'; H.hold = true;
      H.pending = H.open(); await new Promise(resolve => setTimeout(resolve, 10));
      H.scope = { source: 'cache', installation: 'glpi-b' };
      H.resolve(structuredClone(H.plan)); await H.pending; H.hold = false;
    });
    assert.equal(await page.locator('.assistant-kbza-clear-preview').textContent(), '', 'A late response cannot expose a previous space preview.');
    assert.match(await page.locator('.assistant-kbza-clear [role=status]').textContent(), /espace sélectionné a changé/);
    await page.getByRole('button', { name: 'Annuler', exact: true }).click();

    await page.evaluate(async () => {
      H.scope = { source: 'cache', installation: 'glpi-a' };
      H.status = { installed: true, available: false, erasurePending: true, state: 'erasure_pending', message: 'Reprise nécessaire.' };
      H.panelController = new AbortController();
      H.panel = H.module.kbzaMemoryPanel({ api: H.api, signal: H.panelController.signal, place: H.scope });
      document.querySelector('main').append(H.panel.element); await H.panel.load();
    });
    const resume = page.getByRole('button', { name: 'Reprendre l’effacement de cet espace…', exact: true });
    assert.equal(await resume.isEnabled(), true, 'Interrupted erasure stays recoverable when ordinary KBZA operations are unavailable.');
    await resume.click();
    await confirm.waitFor();
    await page.getByRole('button', { name: 'Annuler', exact: true }).click();
    await page.evaluate(() => { H.panelController.abort(); document.querySelector('main').replaceChildren(); });

    await page.evaluate(async () => {
      const module = await import('/js/pages/relais-conversations.js');
      H.historyController = new AbortController();
      H.history = module.relaisConversations({ api: H.api, signal: H.historyController.signal, getScope: () => H.scope,
        onNew: () => { H.historyCleared = true; } });
      document.querySelector('main').append(H.history.node); await H.history.refresh();
    });
    const beforeBlocked = (await actions('glpi-space-clear-apply')).length;
    await page.getByRole('button', { name: 'Supprimer Fil protégé', exact: true }).click();
    await page.getByRole('button', { name: 'Supprimer définitivement', exact: true }).click();
    await page.getByText('Une consolidation protège encore ce fil.', { exact: true }).waitFor();
    assert.equal((await actions('glpi-space-clear-apply')).length, beforeBlocked, 'Blocked single-thread deletion cannot become whole-space deletion.');
    await page.getByRole('button', { name: 'Examiner l’effacement de tout cet espace…', exact: true }).click();
    await confirm.waitFor();
    assert.equal((await actions('glpi-space-clear-apply')).length, beforeBlocked, 'Opening the separate scope preview still has no destructive effect.');
    await confirm.check(); await erase.click();
    await page.waitForFunction(() => H.historyCleared);
    assert.equal(await page.locator('.assistant-conversation-list > li').count(), 0);
    assert.equal((await actions('glpi-space-clear-apply')).length, beforeBlocked + 1);
    assert.deepEqual(errors, []);
    console.log('PASS KBZA space-clear UI: explicit plan/consent, exact scope, six counts, cancellation, stale plans, interrupted recovery, late scope response, blocked-thread separation.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
