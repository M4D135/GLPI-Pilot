'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      assert.equal(url.origin, 'https://relais.test');
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><main></main>' });
      assert.match(url.pathname, /^\/js\/[\w/-]+\.js$/);
      return route.fulfill({ contentType: 'text/javascript', body: await fs.readFile(path.join(web, url.pathname)) });
    });
    await page.goto('https://relais.test/');
    await page.evaluate(async () => {
      const { renderRelais } = await import('/js/pages/relais.js');
      let changed;
      window.calls = [];
      window.mount = async (installations, installed) => {
        window.unmount?.(); const root = document.querySelector('main'); root.replaceChildren();
        const api = {
          on(name, fn) { if (name === 'library.changed') changed = fn; return () => { changed = null; }; },
          async call(op, args, options) {
            if (op === 'library.relais.status') return { installations, installed, model: 'Qwen3' };
            if (op !== 'library.relais.ask') throw new Error('Opération inattendue');
            window.calls.push(args);
            if (args.question === 'attente') return new Promise((_, reject) => {
              options.signal.addEventListener('abort', () => reject(new DOMException('Interrompu', 'AbortError')), { once: true });
            });
            return { mode: args.useModel ? 'model' : 'sources', answer: 'Remplacer le galet.', quote: 'Galet bleu remplacé.', sourceKey: 'key-7',
              message: 'Essai', sources: [{ key: 'key-7', ticket: { id: '7' }, title: '<script>fictif</script>', section: 'Traitement',
                excerpt: 'Galet bleu remplacé.', readAt: '2026-01-01T10:00:00Z' }] };
          }
        };
        window.changeLibrary = () => changed?.();
        window.unmount = await renderRelais({ root, api, signal: new AbortController().signal, state: { session: {} } });
      };
      await window.mount([], false);
    });
    assert.match(await page.locator('main').innerText(), /Collectez les tickets/);
    await page.evaluate(() => window.mount(['Portail A', 'Portail B'], false));
    assert.equal(await page.getByLabel('Utiliser le modèle local', { exact: false }).isEnabled(), false);
    await page.getByLabel('Votre question').fill('Panne imprimante');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.locator('article details[open]').waitFor();
    assert.match(await page.locator('article').innerText(), /#7 · <script>fictif<\/script>/);
    await page.getByLabel('Tenir compte de ma question précédente').check();
    await page.getByLabel('Votre question').fill('Quel galet ?');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    assert.equal((await page.evaluate(() => window.calls.at(-1))).previous, 'Panne imprimante');
    await page.getByLabel('Installation GLPI').selectOption('Portail B');
    assert.equal(await page.locator('article').count(), 0);
    await page.evaluate(() => window.mount(['Portail A'], true));
    await page.getByLabel('Votre question').fill('Panne imprimante');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.getByText('Citation vérifiée dans le ticket nº 7').waitFor();
    assert.equal(await page.locator('blockquote').textContent(), 'Galet bleu remplacé.');
    await page.evaluate(() => window.changeLibrary());
    assert.equal(await page.locator('article').count(), 0);
    await page.getByLabel('Votre question').fill('attente');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.getByRole('button', { name: 'Interrompre' }).click();
    await page.getByText('Question interrompue.').waitFor();
    assert.equal(await page.getByRole('button', { name: 'Poser la question' }).isEnabled(), true);
    assert.deepEqual(errors, []);
    console.log('PASS Interface Relais · cache vide, recherche locale, citation modèle, question précédente, changement du corpus et interruption.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
