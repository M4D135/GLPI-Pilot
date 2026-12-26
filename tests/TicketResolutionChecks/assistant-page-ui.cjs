'use strict';
// The assistant's page of version 6, mounted from the production modules and style sheets inside the shell of the application.
// The host is fictitious: every ticket, name and sentence below is invented. No GLPI, no model.
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');
const types = { '.js': 'text/javascript', '.css': 'text/css' };
// With a folder in GLPI_TEST_SHOTS, the main screens are saved there to be looked at.
const shots = process.env.GLPI_TEST_SHOTS;
const compare = process.env.GLPI_TEST_PARITY === '1';
// Words of the trade: they belong to the unfolded work, and nowhere else.
const engines = /\b(?:BGE|GGUF|OpenCode|KBZA|reclasseur|rerank|token|llama|qwen|mod[eè]le|index|vecteurs?)\b/i;

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true,
    args: compare ? ['--disable-partial-raster', '--run-all-compositor-stages-before-draw'] : [] });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
    page.setDefaultTimeout(8000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const index = await fs.readFile(path.join(web, 'index.html'), 'utf8');
    const styles = [...index.matchAll(/href="(css\/[\w-]+\.css)"/g)].map(match => `<link rel="stylesheet" href="/${match[1]}">`).join('');
    assert.match(styles, /assistant-page\.css/);
    let modules = false;
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== 'https://relais.test') return route.abort();
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html lang="fr" data-theme="light" data-motion="reduce"><head><meta charset="utf-8">' + styles
        + '</head><body><div id="app"><div class="shell"><aside class="sidebar"></aside><header class="topbar"><button class="button assistant-trigger"><span class="assistant-trigger-mark"></span><span id="assistant-activity" data-relais-activity="true"></span></button></header><main class="workspace"><div class="page-heading"><div><h1>Assistant</h1></div><button class="button">Actualiser</button></div><div id="content"></div></main><footer class="statusbar"></footer></div></div></body></html>' });
      // The two modules of other parts: absent first, then present.
      const part = /assistant\/(savoir|epreuve)\.js$/.exec(url.pathname);
      if (part) return modules ? route.fulfill({ contentType: types['.js'], body: `export function ${part[1] === 'savoir' ? 'renderSavoir' : 'renderEpreuve'}({ root }) { root.textContent = 'Écran ${part[1]}'; }` }) : route.fulfill({ status: 404, body: '' });
      if (!/^\/(js|css|vendor)\/[\w/-]+\.(js|css)$/.test(url.pathname)) return route.abort();
      return route.fulfill({ contentType: types[path.extname(url.pathname)], body: await fs.readFile(path.join(web, url.pathname)) });
    });
    const load = async () => {
      await page.goto('https://relais.test/');
      await page.evaluate(() => {
        const H = window.H = { ops: [], navigations: [], toasts: [], listeners: new Map(), asked: [], said: [], replies: {}, unmount: null };
        H.calls = op => H.ops.filter(item => item.op === op).map(item => item.args);
        H.emit = (name, data) => { for (const fn of [...(H.listeners.get(name) || [])]) fn(data); };
        const source = (ticket, title, problem, text, extra = {}) => ({ key: 'essai-' + ticket, kind: 'solution', title, text, ticket, url: 'https://glpi.example/front/ticket.form.php?id=' + ticket, problem, date: '2026-11-04T09:00:00Z', also: [], ...extra });
        H.sources = { a: source('91001', 'Messagerie qui redemande le mot de passe', 'La messagerie redemande le mot de passe depuis ce matin.', 'L’ancien mot de passe était encore enregistré. Suppression dans le gestionnaire d’identification, puis réouverture.', { also: [{ ticket: '91002', title: 'Mot de passe redemandé', url: '' }] }),
          b: source('91003', 'Profil de messagerie abîmé', 'Boucle de connexion à la messagerie.', 'Profil recréé depuis le panneau de configuration.'),
          c: source('91004', 'Messagerie lente', 'La messagerie met longtemps à s’ouvrir.', 'Désactivation d’un complément.') };
        // Two tickets not settled yet: one in the list of the application, one that only this computer keeps.
        H.open = [{ key: 'essai-91020', ticket: '91020', title: 'Messagerie bloquée depuis ce matin', url: 'https://glpi.example/front/ticket.form.php?id=91020', status: 'En cours (attribué)', seen: '2026-11-04T09:00:00Z', listed: true },
          { key: 'essai-91021', ticket: '91021', title: 'La messagerie redemande un mot de passe', url: 'https://glpi.example/front/ticket.form.php?id=91021', status: 'En attente', seen: null, listed: false }];
        H.gestures = () => [
          { key: 'g1', steps: ['Supprimer le mot de passe enregistré', 'Fermez la messagerie.', 'Ouvrez le gestionnaire d’identification.', 'Supprimez la ligne de la messagerie, puis rouvrez-la.'], sources: [H.sources.a], times: 2, past: 'worked', sure: true, written: true },
          { key: 'g2', steps: ['Recréer le profil de messagerie', 'Ouvrez le panneau de configuration.', 'Supprimez le profil, puis créez-le de nouveau.'], sources: [H.sources.b], times: 1, past: 'failed', sure: true, written: true }];
        H.view = (extra = {}) => ({ state: 'settled', gestures: H.gestures(), advice: ['Un téléphone qui garde l’ancien mot de passe peut aussi bloquer le compte.'], cautions: [], question: 'Le mot de passe a-t-il changé récemment ?', warning: '', others: [H.sources.c], draft: false,
          work: { read: 9, live: 2, remedies: 4, model: 'wrote', aside: [{ ticket: '91005', title: 'Imprimante en panne', url: '', reason: 'far' }], removed: [{ text: 'Redémarrer le serveur.', reason: 'aucun cas cité' }], cut: true, unreachable: false, ordered: false }, ...extra });
        H.answer = (args, view = H.view(), extra = {}) => ({ mode: 'written', message: 'texte', sources: [], points: (view?.gestures || []).flatMap(gesture => gesture.sources.map(item => ({ sourceKey: item.key, also: item.also.map(other => 'essai-' + other.ticket) }))),
          thread: { subject: 's', question: args.question, answer: '', cited: [], said: [], root: 'r1', shown: [], problem: { told: args.question, asked: view?.question || '', offered: (view?.gestures || []).flatMap(gesture => gesture.sources.map(item => item.key)), tried: [] } },
          components: { opencode: { state: 'used', detail: 'Rédaction locale.' }, meaning: { state: 'used', detail: '' } }, view, ...extra });
        H.agent = { available: true, canConnect: true, installation: 'https://glpi.example', profile: { active: 'tech' } };
        H.api = {
          on(name, fn) { if (!H.listeners.has(name)) H.listeners.set(name, new Set()); H.listeners.get(name).add(fn); return () => H.listeners.get(name).delete(fn); },
          call(op, args = {}, { signal } = {}) {
            H.ops.push({ op, args: structuredClone(args) });
            if (op === 'assistant.ask') return new Promise((resolve, reject) => {
              const turn = { args, resolve: (view, extra) => resolve(H.answer(args, view, extra)), raw: resolve, fail: reject,
                step: (stage, label) => H.emit('assistant.step', { requestId: args.requestId, stage, label, count: 0, total: 0, ticket: '' }), show: view => H.emit('assistant.view', { requestId: args.requestId, view }), think: text => H.emit('assistant.thought', { requestId: args.requestId, text }), write: text => H.emit('assistant.text', { requestId: args.requestId, text }) };
              H.asked.push(turn);
              signal?.addEventListener('abort', () => reject(new DOMException('Interrompu', 'AbortError')), { once: true });
            });
            if (H.replies[op]) return Promise.resolve(H.replies[op](args));
            if (op === 'relais.agent.status') return Promise.resolve(H.agent);
            if (op === 'app.copy') { H.copied = args.text; return Promise.resolve({ copied: true }); }
            if (op === 'relais.memory.feedback') return Promise.resolve({ saved: true, known: false, item: { id: 'souvenir-essai' } });
            if (op === 'relais.memory.forget.preview') return Promise.resolve({ token: 'jeton-essai' });
            if (op === 'relais.memory.forget') return Promise.resolve({ forgotten: 1 });
            return Promise.resolve({});
          }
        };
        H.state = { session: { revision: 1, installation: 'essai', account: 'a', profile: { active: 'tech', assigned: 'tech', choices: [] } } };
        H.mount = async (params = {}) => {
          H.unmount?.();
          const { renderAssistant } = await import('/js/pages/assistant/page.js');
          const root = document.createElement('div'), controller = new AbortController(); root.className = 'page-content';
          document.querySelector('#content').replaceChildren(root);
          await renderAssistant({ root, api: H.api, state: H.state, signal: controller.signal, params, navigate: (to, given = {}) => H.navigations.push({ to, params: given }), notify: (message, tone) => H.toasts.push([message, tone]) });
          const line = root.querySelector('.as-live'); H.said = [];
          new MutationObserver(() => H.said.push(line.textContent)).observe(line, { childList: true });
          H.unmount = () => { controller.abort(); root.remove(); H.unmount = null; };
        };
      });
    };
    await load();
    const input = page.getByLabel('Votre message', { exact: true }), title = page.locator('.as-question');
    const calls = op => page.evaluate(name => H.calls(name), op);
    const act = (name, scope = page) => scope.getByRole('button', { name, exact: true });
    const turn = (fn, arg) => page.evaluate(`(${fn})(H.asked.at(-1), ${JSON.stringify(arg ?? null)})`);
    const shot = async name => {
      if (!shots) return;
      const file = path.join(shots, name + '.png');
      if (!compare) return page.screenshot({ path: file });
      // Same pointer, fonts and completed layout in both runs. Compare every pixel, including the borders.
      await page.mouse.move(0, 0);
      await page.evaluate(async () => {
        await document.fonts.ready;
        await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
      });
      const capture = () => page.screenshot({ animations: 'disabled', caret: 'hide' });
      let previous = await capture();
      for (let frame = 0; frame < 5; frame++) {
        const current = await capture();
        if (previous.equals(current)) return fs.writeFile(file, current);
        previous = current;
      }
      throw new Error('Rendu instable pour ' + name);
    };
    const visible = () => page.evaluate(() => document.querySelector('.as-page').innerText);
    const asks = async count => { await page.waitForFunction(n => H.asked.length === n, count); };
    async function ask(text) { const before = await page.evaluate(() => H.asked.length); await input.fill(text); await input.press('Enter'); await asks(before + 1); }
    const inside = (selector, bound) => page.evaluate(([part, limit]) => { const box = document.querySelector(part).getBoundingClientRect(); const edge = limit ? document.querySelector(limit).getBoundingClientRect().top : innerHeight; return box.height > 0 && box.top >= 0 && box.bottom <= edge + 1; }, [selector, bound]);
    const noOverflow = async where => {
      const wide = await page.evaluate(() => [document.documentElement, ...document.querySelectorAll('.workspace, .as-page, .as-page *')].filter(node => node.scrollWidth > node.clientWidth + 1 && !['TEXTAREA', 'BUTTON'].includes(node.tagName) && getComputedStyle(node).overflowX !== 'hidden' && getComputedStyle(node).overflowX !== 'visible' && node.clientWidth)
        .map(node => node.className + ' ' + node.scrollWidth + '>' + node.clientWidth).slice(0, 4));
      assert.deepEqual(wide, [], 'overflow ' + where);
      const out = await page.evaluate(() => [...document.querySelectorAll('.as-page button, .as-page p, .as-page h2, .as-page textarea')].filter(node => node.offsetParent && !node.closest('.as-live, [hidden]')).filter(node => { const box = node.getBoundingClientRect(); return box.width && (box.right > innerWidth + 1 || box.left < -1); }).map(node => node.textContent.slice(0, 40)));
      assert.deepEqual(out, [], 'outside the window ' + where);
    };

    async function readable(where, least = 24) {
      const poor = await page.evaluate(floor => {
        const canvas = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
        const rgb = color => { canvas.clearRect(0, 0, 1, 1); canvas.fillStyle = color; canvas.fillRect(0, 0, 1, 1); const [r, g, b, a] = canvas.getImageData(0, 0, 1, 1).data; return [r, g, b, a / 255]; };
        const light = ([r, g, b]) => [r, g, b].map(value => (value /= 255) <= .03928 ? value / 12.92 : ((value + .055) / 1.055) ** 2.4).reduce((sum, value, at) => sum + value * [.2126, .7152, .0722][at], 0);
        const behind = node => { const layers = []; for (let at = node; at; at = at.parentElement) { const color = rgb(getComputedStyle(at).backgroundColor); if (color[3]) layers.push(color); if (color[3] === 1) break; } let base = rgb(getComputedStyle(document.documentElement).getPropertyValue('--bg')); for (const layer of layers.reverse()) base = [0, 1, 2].map(i => layer[i] * layer[3] + base[i] * (1 - layer[3])); return base; };
        const bad = [];
        for (const node of document.querySelectorAll('.as-page *')) {
          if (!node.offsetParent || node.closest('.as-live') || node.disabled) continue;
          // The main button is painted by the theme of the application, with a gradient that has no single colour to compare.
          if (!node.closest('.button.primary') && [...node.childNodes].some(child => child.nodeType === 3 && child.textContent.trim())) { const a = light(rgb(getComputedStyle(node).color)), b = light(behind(node)), ratio = (Math.max(a, b) + .05) / (Math.min(a, b) + .05); if (ratio < 4.5) bad.push(node.textContent.trim().slice(0, 30) + ' ' + ratio.toFixed(2)); }
          if (node.matches('button, textarea') && node.getBoundingClientRect().height < floor) bad.push('target ' + node.textContent.trim().slice(0, 30) + ' ' + node.getBoundingClientRect().height);
        }
        return bad;
      }, least);
      assert.deepEqual(poor, [], 'readable ' + where);
    }

    // ----- An empty page: one question, no example, the cursor in the box -----
    await page.evaluate(() => H.mount());
    assert.equal(await title.innerText(), 'Que cherchez-vous ?');
    assert.equal(await page.evaluate(() => document.activeElement.tagName), 'TEXTAREA');
    assert.equal(await page.getByText(/^Exemple/).count(), 0);
    const wordsBefore = (await page.locator('.as-thread').innerText()).split(/\s+/).filter(word => /[\p{L}\d]/u.test(word)).length;
    assert.ok(wordsBefore <= 15, 'words before the question: ' + wordsBefore);
    assert.equal((await calls('relais.agent.status')).length, 1);
    await shot('tech-accueil');

    // ----- The search: steps told by the host, then leads before a word is written -----
    await ask('La messagerie redemande le mot de passe');
    const first = (await calls('assistant.ask')).at(-1);
    assert.equal(first.question, 'La messagerie redemande le mot de passe');
    assert.equal(first.useModel, undefined, 'the host decides whether the model writes');
    assert.equal(first.mode, undefined);
    assert.equal(await title.innerText(), 'La messagerie redemande le mot de passe');
    assert.deepEqual(await page.locator('.as-stages li').allInnerTexts(), ['Je cherche', 'Je lis', 'Je compare', 'J’écris']);
    await turn(t => { t.step('search', '9 tickets proches trouvés'); t.step('read', 'Lecture de la solution d’un ticket'); });
    await page.waitForFunction(() => document.querySelector('.as-stages [aria-current]')?.textContent === 'Je lis');
    assert.match(await page.locator('.as-facts').innerText(), /9 tickets proches trouvés/);
    await turn(t => t.show(H.view({ draft: true, question: '', advice: [], gestures: H.gestures().map(gesture => ({ ...gesture, written: false, steps: [gesture.sources[0].text] })) })));
    await page.getByText('Premières pistes', { exact: true }).waitFor();
    assert.ok(await inside('.as-gesture', '.as-dock'), 'the first lead is fully visible above the message box');
    assert.equal(await act('A réglé').count(), 0, 'a lead under verification takes no result yet');
    assert.doesNotMatch(await visible(), engines);
    await turn(t => t.step('write', 'Rédaction'));
    await page.getByText('rédaction en cours').waitFor();
    // What the model writes for itself is seen while it writes. It says that nothing proves it, it can be folded, and its reader keeps their place.
    assert.equal(await page.locator('.as-thought').count(), 0, 'no reflection, no empty box');
    await turn(t => t.think('Je compare les deux cas.'));
    const thought = page.locator('.as-thought');
    await thought.getByText('Je compare les deux cas.').waitFor();
    assert.ok(await thought.getByText('Ses notes de travail, non vérifiées. Seule la réponse est contrôlée.').isVisible());
    await page.evaluate(() => { document.querySelector('.as-thought-text').textContent = Array.from({ length: 60 }, (_, line) => 'ligne ' + line).join('\n'); document.querySelector('.as-thought-box').scrollTop = 40; });
    await turn(t => t.think(Array.from({ length: 61 }, (_, line) => 'ligne ' + line).join('\n')));
    assert.equal(await page.evaluate(() => document.querySelector('.as-thought-box').scrollTop), 40, 'the reader of the reflection keeps their place');
    await page.evaluate(() => { const box = document.querySelector('.as-thought-box'); box.scrollTop = box.scrollHeight; });
    await turn(t => t.think(Array.from({ length: 80 }, (_, line) => 'ligne ' + line).join('\n')));
    assert.ok(await page.evaluate(() => { const box = document.querySelector('.as-thought-box'); return box.scrollHeight - box.scrollTop - box.clientHeight < 2; }), 'the last line is followed when it was in view');
    await shot('tech-reflexion');
    await thought.locator('summary').click();
    await turn(t => { t.think('Je compare les deux cas. Le premier convient.'); t.step('write', 'Rédaction de la réponse'); });
    await page.getByText('Rédaction de la réponse').waitFor();
    assert.equal(await thought.evaluate(node => node.open), false, 'a folded reflection stays folded');
    await thought.locator('summary').click();
    assert.match(await thought.innerText(), /Le premier convient\./);
    // The reflection of another question is not this one's.
    await page.evaluate(() => H.emit('assistant.thought', { requestId: 'autre', text: 'Rien à voir' }));
    assert.doesNotMatch(await visible(), /Rien à voir/);
    await readable('search'); await shot('tech-enquete');

    // The page can be left: the question goes on, and the return reads nothing from the host.
    await input.fill('un texte en cours');
    await page.evaluate(() => { H.unmount(); H.ops.length = 0; H.activity = document.querySelector('.assistant-trigger').dataset.activity; return H.mount(); });
    assert.equal(await page.evaluate(() => H.activity), 'working', 'the top bar says that the question goes on');
    assert.equal(await input.inputValue(), 'un texte en cours');
    assert.equal(await page.locator('.as-stages').count(), 1);
    assert.deepEqual(await page.evaluate(() => H.ops), []);
    await turn(t => t.resolve());
    await act('A réglé').waitFor();
    assert.equal(await input.inputValue(), 'un texte en cours');
    await input.fill('');

    // ----- The answer, at the same place -----
    assert.equal(await page.locator('.as-gesture').count(), 2);
    assert.match(await page.locator('.as-gesture').first().innerText(), /Supprimer le mot de passe enregistré/);
    assert.match(await page.locator('.as-gesture').first().innerText(), /A déjà réglé 2 cas semblables, « A réglé » déjà noté ici/);
    assert.match(await page.locator('.as-gesture').last().innerText(), /« Sans effet » déjà noté ici/);
    assert.ok(await page.getByText('Conseil général, à vérifier').isVisible());
    assert.ok(await page.getByText('ne vient pas de vos tickets').isVisible());
    assert.match(await page.locator('.as-decide').innerText(), /Pour trancher\s: Le mot de passe a-t-il changé récemment\s\?/);
    assert.deepEqual(await page.locator('.as-decide button').allInnerTexts(), ['Oui', 'Non', 'Je ne sais pas']);
    assert.ok(await page.getByText('Un autre cas proche').isVisible());
    assert.doesNotMatch(await visible(), engines);
    assert.equal(await page.locator('.as-thought').count(), 0, 'once the answer is there, the reflection is with the rest of the work');
    assert.ok(await inside('.as-zone.is-advice', '.as-dock'), 'a usual answer is wholly visible at 1280 x 800');
    const header = (await page.locator('.as-zone.is-glpi > header').innerText()).split(/\s+/).filter(word => /[\p{L}\d]/u.test(word)).length;
    assert.ok(header <= 15, 'words before the first gesture: ' + header);
    await noOverflow('1280 answer');
    await shot('tech-reponse');
    await page.setViewportSize({ width: 1280, height: 640 });
    assert.ok(await inside('.as-gesture.is-open', '.as-dock'), 'the first gesture is wholly visible at 1280 x 640');
    await shot('tech-reponse-basse');
    await page.setViewportSize({ width: 1280, height: 800 });
    const heard = await page.evaluate(() => H.said);
    assert.ok(heard.length <= 4 && heard.every(line => !/\d+ (?:sec|%)/.test(line)), JSON.stringify(heard));

    // The exact words of a ticket, on a click; Alt+R comes back to the citation.
    await page.locator('.as-ref').first().click();
    await page.locator('.as-gesture .as-passage').waitFor();
    assert.match(await page.locator('.as-gesture .as-passage').innerText(), /L’ancien mot de passe était encore enregistré\. Suppression dans le gestionnaire/);
    assert.match(await page.locator('.as-gesture .as-passage').innerText(), /#91002/);
    await input.focus(); await page.keyboard.press('Alt+KeyR');
    assert.match(await page.evaluate(() => document.activeElement.className), /as-ref/);
    await page.keyboard.press('Enter');
    assert.equal(await page.locator('.as-gesture .as-passage').count(), 0);

    // All the work: tickets set aside and why, sentences removed, engines. Folded until asked for.
    await page.getByRole('button', { name: '9 tickets lus, 3 retenus, 1 phrase retirée' }).click();
    const work = await page.locator('.as-work').innerText();
    assert.match(work, /#91005 Imprimante en panne : parle d’autre chose/);
    assert.match(work, /Redémarrer le serveur\./);
    assert.match(work, /dépassait la longueur prévue : seules ses phrases entières/);
    assert.match(work, /OpenCode/);
    assert.match(work, /Réflexion de l’assistant/); assert.match(work, /Le premier convient\./);
    await page.getByRole('button', { name: /9 tickets lus/ }).click();

    // ----- Copy keeps the labels -----
    await act('Copier').click();
    await page.waitForFunction(() => H.copied);
    const copied = await page.evaluate(() => H.copied);
    assert.match(copied, /D’après GLPI\n1\. Supprimer le mot de passe enregistré \(#91001\)/);
    assert.match(copied, /Conseil général, à vérifier \(ne vient pas de vos tickets\)/);

    // ----- « Sans effet », undone, then again -----
    await act('Sans effet').click();
    assert.match(await page.locator('.as-gesture').first().innerText(), /Sans effet, noté dans le carnet/);
    assert.ok(await page.locator('.as-side .as-notebook').isVisible());
    assert.equal(await page.evaluate(() => document.activeElement.dataset.focus), 'worked:g2', 'the next gesture is in hand');
    // Kept for the next questions like « A réglé », and forgotten with it.
    const noted = (await calls('relais.memory.feedback'));
    assert.deepEqual(noted.map(item => [item.key, item.works, item.confirmed]), [['essai-91001', false, true]]);
    await act('Annuler', page.locator('.as-gesture').first()).click();
    assert.equal(await page.locator('.as-notebook').count(), 0);
    await page.waitForFunction(() => H.calls('relais.memory.forget').length === 1);
    await page.keyboard.press('Alt+Digit2');
    await page.locator('.as-side .as-notebook').waitFor();
    await shot('tech-carnet');

    // A precision goes under the title, and what failed goes with the next question.
    await ask('Seulement depuis le bureau 4');
    const second = (await calls('assistant.ask')).at(-1);
    assert.deepEqual(second.thread.problem.tried.sort(), ['essai-91001', 'essai-91002', 'g1']);
    assert.ok(!second.thread.problem.offered.includes('essai-91001'));
    assert.equal(await title.innerText(), 'La messagerie redemande le mot de passe');
    assert.match(await page.locator('.as-told').innerText(), /Vous avez précisé : Seulement depuis le bureau 4/);
    await turn(t => t.resolve(H.view({ gestures: H.gestures().slice(1), question: '', others: [], advice: [] })));
    await act('Sans effet').waitFor();
    assert.ok(await page.locator('.as-side .as-notebook').isVisible(), 'the notebook follows the problem');

    // Every gesture failed: the search goes on by itself.
    await act('Sans effet').click(); await asks(3);
    const third = (await calls('assistant.ask')).at(-1);
    assert.equal(third.question, 'Aucune de ces pistes n’a marché');
    assert.ok(['g1', 'g2', 'essai-91003'].every(key => third.thread.problem.tried.includes(key)));
    assert.ok(await page.getByText('Aucun de ces gestes n’a marché. Je cherche plus loin.').isVisible());
    assert.doesNotMatch(await page.locator('.as-thread').innerText(), /Aucune de ces pistes/);
    // « Arrêter » keeps what was found.
    await turn(t => t.show(H.view({ draft: true })));
    await page.getByText('Premières pistes', { exact: true }).waitFor();
    await act('Arrêter').click();
    await page.getByText('Arrêté à votre demande. Voici ce que j’avais déjà trouvé.').waitFor();
    assert.equal(await page.locator('.as-gesture').count(), 2);
    await act('Reprendre').click(); await asks(4);
    assert.equal((await calls('assistant.ask')).at(-1).question, 'Aucune de ces pistes n’a marché');
    await turn(t => t.fail(new Error('Panne inventée')));
    await act('Réessayer').waitFor();
    await act('Réessayer').click(); await asks(5);
    await turn(t => t.resolve(H.view({ work: { ...H.view().work, model: 'failed' }, gestures: [{ ...H.gestures()[0], key: 'g3', written: false, steps: [H.sources.c.text], sources: [H.sources.c], sure: false, times: 1 }], state: 'close', advice: [], question: '' })));
    await page.getByText('Je n’ai pas pu rédiger cette fois. Voici ce que disent vos tickets.').waitFor();
    assert.match(await page.locator('.as-gesture').innerText(), /«\s*Désactivation d’un complément\.\s*»/);
    assert.ok(await page.getByText('cas proches, à comparer avec le vôtre').isVisible());

    // ----- « A réglé »: kept for later, undone, and two texts to read again -----
    await act('A réglé').click();
    await page.getByText('Réglé. Le texte du suivi est prêt à relire.').waitFor();
    const before = await calls('relais.memory.feedback'), kept = before.filter(item => item.works);
    assert.equal(kept.length, 1);
    assert.deepEqual([kept[0].key, kept[0].works, kept[0].confirmed, kept[0].source], ['essai-91004', true, true, 'cache']);
    assert.deepEqual(before.filter(item => !item.works).map(item => item.key), ['essai-91001', 'essai-91001', 'essai-91003']);
    await act('Annuler', page.locator('.as-gesture').first()).click();
    await page.waitForFunction(() => H.calls('relais.memory.forget').length === 2);
    assert.deepEqual((await calls('relais.memory.forget.preview'))[1], { ids: ['souvenir-essai'] });
    await page.evaluate(() => localStorage.setItem('glpi-pilot:relais:memory', 'off'));
    await act('A réglé').click();
    assert.equal((await calls('relais.memory.feedback')).length, before.length, 'nothing is kept once the memory is off');
    await act('Relire le suivi').click();
    const sheet = page.getByRole('dialog', { name: 'Relire le suivi' });
    const followUp = await sheet.getByLabel('Texte à relire').inputValue();
    assert.match(followUp, /^Constat : La messagerie redemande le mot de passe\. Seulement depuis le bureau 4\.\n/);
    assert.match(followUp, /Sans effet : Supprimer le mot de passe enregistré\nSans effet : Recréer le profil de messagerie\nA réglé : Désactivation d’un complément\.\nContrôle : \[à compléter\]$/);
    assert.equal(await sheet.getByRole('button', { name: /GLPI/ }).count(), 0, 'no ticket is known: only copying');
    await sheet.getByLabel('Texte à relire').fill('Texte corrigé à la main');
    await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
    await act('Préparer un suivi').click();
    assert.equal(await sheet.getByLabel('Texte à relire').inputValue(), 'Texte corrigé à la main', 'a corrected text is not lost');
    await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
    await act('Message au demandeur').click();
    const letter = await page.getByRole('dialog', { name: 'Relire le message au demandeur' }).getByLabel('Texte à relire').inputValue();
    assert.doesNotMatch(letter, /\d{4,}|#|Messagerie lente|ticket/i);
    await page.keyboard.press('Escape');

    // ----- A yes, a new problem, another lead -----
    await act('Nouvelle question').click();
    assert.equal(await title.innerText(), 'Que cherchez-vous ?');
    await ask('Le lecteur réseau a disparu');
    await turn(t => t.resolve());
    await act('Oui').click(); await asks(7);
    assert.equal((await calls('assistant.ask')).at(-1).question, 'Oui');
    assert.match(await page.locator('.as-told').innerText(), /Le mot de passe a-t-il changé récemment : oui/);
    await turn(t => t.resolve());
    await act('Autre piste').click(); await asks(8);
    const other = (await calls('assistant.ask')).at(-1);
    assert.equal(other.question, 'Une autre piste');
    assert.ok(other.thread.problem.tried.includes('g2'));
    assert.equal(await page.locator('.as-notebook').count(), 0, 'a lead set aside was not tried');
    await turn(t => t.resolve());
    // A precision while the assistant works: one question, with both.
    await ask('Une première précision'); await input.fill('et une seconde'); await input.press('Enter'); await asks(10);
    assert.equal((await calls('assistant.ask')).at(-1).question, 'Une première précision\net une seconde');
    await turn(t => t.resolve(H.view(), { thread: { ...H.answer(t.args).thread, root: 'r2' } }));
    await act('Copier').waitFor();
    assert.equal(await title.innerText(), 'Une première précision\net une seconde', 'another problem takes the title');

    // ----- « ouvre ce ticket » opens the proof in hand; an order for GLPI goes to the workshop -----
    await page.evaluate(() => { H.replies['library.ticket'] = args => { H.opened = args.key; throw new Error('essai'); }; });
    await input.fill('ouvre ce ticket'); await input.press('Enter');
    await page.waitForFunction(() => H.opened === 'essai-91001');
    await page.keyboard.press('Escape');
    assert.equal(await page.evaluate(() => H.asked.length), 10);
    await ask('Combien de tickets sont ouverts ?');
    await turn(t => t.raw({ route: 'glpi' }));
    await page.waitForFunction(() => H.navigations.length === 1);
    assert.deepEqual(await page.evaluate(() => H.navigations[0]), { to: 'relais', params: { question: 'Combien de tickets sont ouverts ?' } });
    assert.equal(await page.locator('.as-gesture').count(), 2, 'the former answer is still there');

    // ----- From a ticket: the follow-up reaches GLPI by the preview and its confirmation only -----
    await page.evaluate(() => {
      H.replies['library.relais.action.prepare'] = args => ({ state: 'preview', ticketKey: 'cle', ticketId: '91010', message: '', preview: { token: 'essai', text: 'Suivi : ' + args.question, expiresAt: new Date(Date.now() + 60000).toISOString() } });
      H.replies['workplace.actions.confirm'] = () => ({ message: 'Suivi ajouté.' });
      return H.mount({ ticket: { id: '91010', title: 'Messagerie bloquée au bureau 4', url: 'https://glpi.example/front/ticket.form.php?id=91010' } });
    });
    assert.match(await page.locator('.as-chip').innerText(), /#91010/);
    await act('Enquêter sur ce ticket').click(); await asks(12);
    const onTicket = (await calls('assistant.ask')).at(-1);
    assert.deepEqual([onTicket.question, onTicket.ticket], ['Messagerie bloquée au bureau 4', '91010'], 'the host reads the ticket in hand');
    await turn(t => t.resolve());
    await act('A réglé').click();
    await act('Relire la solution').click();
    const solution = page.getByRole('dialog', { name: 'Relire la solution' });
    assert.match(await solution.getByLabel('Texte à relire').inputValue(), /^Supprimer le mot de passe enregistré\nFermez la messagerie\./);
    await act('Préparer la solution du ticket #91010', solution).click();
    await solution.getByText('Complétez ou retirez').waitFor();
    assert.equal((await calls('library.relais.action.prepare')).length, 0, 'a check that nobody made is not written');
    await page.keyboard.insertText('messagerie ouverte trois fois');
    await act('Préparer la solution du ticket #91010', solution).click();
    await act('Confirmer dans GLPI', solution).waitFor();
    await shot('tech-solution');
    assert.match((await calls('library.relais.action.prepare'))[0].question, /^Ajoute une solution au ticket #91010 : Supprimer/);
    assert.equal((await calls('workplace.actions.confirm')).length, 0);
    await act('Confirmer dans GLPI', solution).click();
    await solution.getByText('Suivi ajouté.').waitFor();
    assert.deepEqual(await calls('workplace.actions.confirm'), [{ ticketKey: 'cle', token: 'essai', confirmed: true }]);
    await page.keyboard.press('Escape');

    // ----- GLPI away -----
    await ask('Encore une précision');
    await turn(t => t.resolve(H.view({ work: { ...H.view().work, unreachable: true } })));
    await page.getByText('D’après votre copie de GLPI').waitFor();
    assert.ok(await act('Vérifier de nouveau').isVisible());

    // ----- Security: fixed words, first -----
    await act('Nouvelle question').click();
    assert.equal(await page.locator('.as-chip').isVisible(), false, 'a new question leaves the ticket of the former one');
    await ask('J’ai cliqué sur un lien suspect');
    // What cannot wait is read during the search, above everything else, and stays there when the first leads come.
    await page.evaluate(() => { H.alarm = (extra = {}) => H.view({ state: 'alert', warning: 'Alerte de sécurité. Isolez le poste du réseau sans l’éteindre.', gestures: [], advice: [], question: '', others: [], ...extra }); H.said = []; });
    await turn(t => t.show(H.alarm({ draft: true })));
    const above = () => page.evaluate(() => { const [alarm, steps] = ['.as-notice.is-danger', '.as-stages'].map(name => document.querySelector(name)?.getBoundingClientRect()); return !!alarm && !!steps && alarm.height > 0 && alarm.bottom <= steps.top; });
    await page.locator('.as-notice.is-danger').filter({ hasText: 'Isolez le poste' }).waitFor();
    assert.ok(await above(), 'the alert is above the steps of the search');
    assert.ok(await inside('.as-notice.is-danger', '.as-dock'), 'the alert is in sight during the search');
    await shot('tech-securite-attente');
    await turn(t => t.show(H.alarm({ state: 'close', draft: true, gestures: H.gestures() })));
    await page.getByText('Premières pistes', { exact: true }).waitFor();
    assert.ok(await above(), 'the first leads do not take the place of the alert');
    assert.equal(await page.evaluate(() => H.said.filter(text => text.includes('Isolez le poste')).length), 1, 'a screen reader says the alert once during the search');
    // Stopped here, the search leaves the alert on the screen.
    await act('Arrêter').click();
    await page.getByRole('alert').filter({ hasText: 'Isolez le poste' }).waitFor();
    // A danger told in other words is understood a moment later: the alert takes its place above the leads that came first.
    await act('Nouvelle question').click(); await ask('Un visiteur est reparti avec la tablette');
    await turn(t => { H.said = []; t.show(H.view({ state: 'close', draft: true, advice: [], question: '', others: [] })); });
    await page.getByText('Premières pistes', { exact: true }).waitFor();
    assert.equal(await page.locator('.as-notice.is-danger').count(), 0);
    await turn(t => t.show(H.alarm({ state: 'close', draft: true, gestures: H.gestures() })));
    await page.locator('.as-notice.is-danger').filter({ hasText: 'Isolez le poste' }).waitFor();
    assert.ok(await above(), 'an alert that comes later stands above the steps too');
    assert.equal(await page.evaluate(() => H.said.filter(text => text.includes('Isolez le poste')).length), 1, 'a screen reader says this alert once');
    await act('Arrêter').click();
    await act('Nouvelle question').click(); await ask('J’ai cliqué sur un lien suspect');
    await turn(t => t.resolve(H.alarm()));
    await page.getByRole('alert').filter({ hasText: 'Alerte de sécurité' }).waitFor();
    await readable('security'); await shot('tech-securite');
    // No sheet for this danger: the closest case is under the alert, and nothing says that no ticket helps, nor that one more detail would.
    await act('Nouvelle question').click(); await ask('La batterie du portable est gonflée');
    await turn(t => t.resolve(H.alarm({ warning: 'Danger possible. N’utilisez plus cet appareil.', others: [H.sources.c] })));
    await page.getByRole('alert').filter({ hasText: 'Danger possible' }).waitFor();
    assert.deepEqual([await act('Préparer un suivi').isVisible(), await act('Message au demandeur').isVisible()], [true, true], 'an alert is followed up and told as any other trouble');
    await shot('tech-danger-possible');
    assert.deepEqual([await page.getByText('Le cas le plus proche, à comparer avec le vôtre').isVisible(), await page.getByText('Aucun ticket résolu').count(), await page.getByText('Une précision peut suffire').count()], [true, 0, 0]);
    // Beside the sheet on this danger, nothing was left for a model to write: the page does not say that one is missing.
    await act('Nouvelle question').click(); await ask('J’ai cliqué sur un lien suspect');
    await turn(t => t.resolve(H.view({ warning: 'Alerte de sécurité. Isolez le poste du réseau sans l’éteindre.', advice: [], question: '', others: [], work: { ...H.view().work, model: 'spared' } })));
    await page.getByRole('alert').filter({ hasText: 'Alerte de sécurité' }).waitFor();
    assert.deepEqual([await page.locator('.as-gesture, .as-step').count() > 0, await page.getByText('Ce poste ne peut pas rédiger').count(), await page.getByText('Aucun ticket résolu').count()], [true, 0, 0]);

    // ----- Long texts, as tickets and sheets have them: nothing is pushed out of the page, and each numbered step has its line -----
    await page.evaluate(() => { H.long = 'Arrêt du service Spouleur d’impression sur le serveur d’impression, suppression des fichiers .shd et .spl dans C:\\Windows\\System32\\spool\\PRINTERS, puis redémarrage du service et nouvel essai avec la personne'; H.told = '1. Se rapprocher de la borne et comparer avec un câble. 2. Couper puis réactiver le Wi-Fi. 3. Noter le lieu et l’heure.';
      H.sheet = { ...H.sources.b, key: 'fiche-1', kind: 'article', ticket: '', url: '', title: 'Wi-Fi lent ou instable', also: [] };
      H.lengthy = () => H.view({ state: 'close', advice: [], question: '', gestures: [{ ...H.gestures()[0], key: 'long-1', written: false, steps: [H.long], sources: [{ ...H.sources.a, text: H.long }] }, { ...H.gestures()[1], key: 'long-2', written: false, steps: [H.long + '. Contrôle fait.'], sources: [{ ...H.sources.b, text: H.long }] }, { key: 'long-3', steps: [H.told], sources: [H.sheet], times: 1, sure: false, written: false }] }); });
    const known = await page.evaluate(() => H.asked.length);
    await act('Nouvelle question').click(); await ask('La file d’impression est bloquée'); assert.equal(await page.evaluate(() => H.asked.length), known + 1);
    await turn(t => t.resolve(H.lengthy()));
    await act('A réglé').waitFor();
    for (const [width, height] of [[1008, 681], [1280, 800], [430, 760]]) {
      await page.setViewportSize({ width, height }); await noOverflow(width + ' long texts');
      const spilt = await page.evaluate(() => { const edge = document.querySelector('.as-zone.is-glpi').getBoundingClientRect(); return [...document.querySelectorAll('.as-gestures *')].filter(node => node.offsetParent && node.getBoundingClientRect().right > edge.right + 1).map(node => node.textContent.slice(0, 40)); });
      assert.deepEqual(spilt, [], 'a gesture leaves its frame at ' + width);
      await shot('tech-longs-' + width);
    }
    await page.setViewportSize({ width: 1280, height: 800 });
    assert.equal(await page.locator('.as-gesture.is-folded button > span').nth(3).innerText(), 'Wi-Fi lent ou instable', 'a sheet folds to its title');
    await page.locator('[data-focus="gesture:long-3"]').click();
    assert.deepEqual((await page.locator('.as-gesture.is-open h4 > span').last().innerText()).split('\n'), ['1. Se rapprocher de la borne et comparer avec un câble.', '2. Couper puis réactiver le Wi-Fi.', '3. Noter le lieu et l’heure.']);

    // ----- A sheet of the application: whole, in its own words, and never said to come from the tickets, with GLPI there or away -----
    await page.evaluate(() => { H.guide = { ...H.sources.b, key: 'fiche:44', kind: 'sheet', ticket: '', url: '', title: 'Wi-Fi lent ou instable', text: H.told, also: [], date: null };
      H.guided = more => H.view({ state: 'help', advice: [], question: '', gestures: [{ key: 'fiche:44', steps: ['Se rapprocher de la borne et comparer avec un câble.', 'Couper puis réactiver le Wi-Fi.', 'Noter le lieu et l’heure.'], sources: [H.guide], times: 0, sure: false, written: false }], ...more }); });
    await act('Nouvelle question').click(); await ask('Le Wi-Fi est lent');
    await turn(t => t.resolve(H.guided({ work: { ...H.view().work, unreachable: true } })));
    await act('A réglé').waitFor();
    assert.equal(await page.locator('#as-source').innerText(), 'D’après l’aide');
    assert.match(await page.locator('.as-zone.is-glpi').innerText(), /Aucun ticket résolu ne décrit ce problème\./);
    assert.ok(await page.getByText('GLPI ne répond pas. Seuls les tickets copiés sur ce poste ont été cherchés.').isVisible());
    assert.equal(await page.locator('.as-gesture.is-open h4 > span').last().innerText(), 'Wi-Fi lent ou instable');
    assert.deepEqual(await page.locator('.as-gesture.is-open .as-steps li').allInnerTexts(), ['Se rapprocher de la borne et comparer avec un câble.', 'Couper puis réactiver le Wi-Fi.', 'Noter le lieu et l’heure.']);
    assert.equal(await page.locator('.as-gesture.is-open .as-steps').evaluate(list => [getComputedStyle(list).counterReset, list.start].join(' ')), 'as-step 0 1', 'the steps of a sheet are numbered from the first');
    assert.equal(await page.locator('.as-gesture .as-ref').count(), 0, 'a sheet that is there whole opens nothing');
    await noOverflow('1280 sheet'); await readable('sheet'); await shot('tech-fiche');
    await page.setViewportSize({ width: 1920, height: 1080 }); assert.equal(await page.locator('.as-proofs').count(), 0, 'nor is it repeated beside'); await page.setViewportSize({ width: 1280, height: 800 });
    await act('Sans effet').click();
    assert.match(await page.locator('.as-notebook').innerText(), /Fiche « Wi-Fi lent ou instable »/);

    // ----- Every width, light and dark: nothing out of the window, letters that can be read, targets that can be hit -----
    await act('Nouvelle question').click(); await ask('La messagerie redemande le mot de passe');
    await turn(t => t.resolve(H.view({ cautions: ['Vérifiez d’abord l’identité : rappelez la personne à son numéro connu du service.'] })));
    await act('A réglé').waitFor();
    for (const theme of ['light', 'dark']) {
      await page.evaluate(name => { document.documentElement.dataset.theme = name; }, theme);
      for (const [width, height] of [[430, 760], [800, 760], [1024, 700], [1280, 800], [1920, 1080], [2560, 1300], [3440, 1400]]) {
        await page.setViewportSize({ width, height });
        await noOverflow(width + ' ' + theme); await readable(width + ' ' + theme);
        assert.ok(await inside('.as-composer'), 'the message box stays in sight at ' + width);
        await shot(`tech-reponse-${width}-${theme}`);
      }
      const used = await page.evaluate(() => { const box = document.querySelector('.as-columns').getBoundingClientRect(), whole = document.querySelector('.as-scroll').getBoundingClientRect(); return box.width / whole.width; });
      assert.ok(used > .94, 'the technician uses the whole width: ' + used);
    }
    // Wide enough, the cited tickets are open beside: a citation shows the right one and moves nothing.
    await page.setViewportSize({ width: 1920, height: 1080 });
    assert.ok(await page.locator('.as-proofs').isVisible());
    await page.locator('.as-ref').first().click();
    assert.match(await page.evaluate(() => document.activeElement.className), /as-passage is-shown/);
    await page.evaluate(() => { document.documentElement.dataset.theme = 'light'; });
    await page.setViewportSize({ width: 1280, height: 800 });

    // ----- « … »: the two modules of other parts only when they are there -----
    await act('Autres outils de l’assistant').click();
    await page.getByRole('menuitem').first().waitFor();
    assert.deepEqual(await page.getByRole('menuitem').allInnerTexts(), ['Questions précédentes', 'Atelier : fichiers, web, actions', 'Réglages', 'Libérer la mémoire du poste']);
    await page.keyboard.press('Escape');

    // ----- Tickets not settled yet: said early, apart from the gestures, and never as a remedy -----
    await act('Nouvelle question').click(); await ask('La messagerie redemande le mot de passe');
    await turn(t => t.show(H.view({ draft: true, question: '', advice: [], ongoing: H.open })));
    const ongoing = page.locator('.as-ongoing');
    await ongoing.getByRole('heading', { name: '2 tickets encore ouverts parlent de ce problème' }).waitFor();
    await turn(t => t.resolve(H.view({ ongoing: H.open })));
    await act('A réglé').waitFor();
    assert.match(await ongoing.innerText(), /#91020\s+Messagerie bloquée depuis ce matin\s+En cours \(attribué\), vu le 4 nov\. 2026/);
    assert.match(await ongoing.innerText(), /#91021\s+La messagerie redemande un mot de passe\s+En attente\s+Aucun ne dit encore comment le régler\./);
    assert.equal(await page.locator('.as-gestures .as-ongoing, .as-proofs .as-ongoing').count(), 0);
    assert.doesNotMatch(await visible(), engines);
    await readable('open tickets'); await noOverflow('1280 open tickets'); await shot('tech-ouverts');
    const wentFrom = await page.evaluate(() => H.navigations.length);
    await ongoing.getByRole('button', { name: '#91020' }).click();
    assert.deepEqual(await page.evaluate(from => H.navigations.slice(from), wentFrom), [{ to: 'records', params: { ticketId: '91020' } }]);
    await page.evaluate(() => { H.opened = ''; });
    await ongoing.getByRole('button', { name: '#91021' }).click();
    await page.waitForFunction(() => H.opened === 'essai-91021');
    await page.keyboard.press('Escape');
    await page.setViewportSize({ width: 430, height: 760 }); await noOverflow('430 open tickets'); await page.setViewportSize({ width: 1280, height: 800 });

    // ----- Many people have it since yesterday: said before the gestures, as soon as it is known -----
    await act('Nouvelle question').click(); await ask('Plus personne ne reçoit de mails');
    await page.evaluate(() => {
      const at = (day, hour, minute) => { const now = new Date(); return new Date(now.getFullYear(), now.getMonth(), now.getDate() - day, hour, minute); };
      const wall = date => new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 19);
      const row = (id, title, opened, status, listed) => ({ key: 'essai-' + id, ticket: id, title, url: 'https://glpi.example/front/ticket.form.php?id=' + id, status, seen: new Date().toISOString(), listed, opened: wall(opened) });
      H.shared = { count: 8, since: wall(at(1, 16, 5)), tickets: [row('92001', 'Outlook HS', at(1, 16, 5), 'En cours (attribué)', true), row('92002', 'Plus de mails du tout', at(0, 0, 0), 'Nouveau', false)] };
    });
    await turn(t => t.show(H.view({ draft: true, question: '', advice: [], shared: H.shared })));
    const shared = page.locator('.as-ongoing.is-shared');
    await shared.getByRole('heading', { name: '8 tickets ouverts depuis hier 16:05 ressemblent à ce problème' }).waitFor();
    await turn(t => t.resolve(H.view({ shared: H.shared, ongoing: H.open })));
    await act('A réglé').waitFor();
    assert.match(await shared.innerText(), /Peut-être une panne commune : vérifiez le service concerné avant d’intervenir poste par poste\./);
    assert.match(await shared.innerText(), /#92001\s+Outlook HS\s+hier 16:05, En cours \(attribué\)\s+#92002\s+Plus de mails du tout\s+00:00, Nouveau\s+Et 6 autres tickets\./);
    assert.match(await page.evaluate(async () => { const { hourLine } = await import('/js/pages/assistant/mots.js'), at = new Date(); at.setDate(at.getDate() - 3); at.setHours(16, 5); return hourLine(at); }), /^le \d+ \S+ \d{4} 16:05$/, 'an answer left on the screen for days');
    assert(await page.evaluate(() => { const first = document.querySelector('.as-ongoing.is-shared'), gestures = document.querySelector('.as-gestures'), others = document.querySelector('.as-ongoing:not(.is-shared)');
      return Boolean(first.compareDocumentPosition(gestures) & Node.DOCUMENT_POSITION_FOLLOWING && first.compareDocumentPosition(others) & Node.DOCUMENT_POSITION_FOLLOWING); }), 'a trouble common to many people is read before the gestures');
    assert.doesNotMatch(await visible(), engines);
    await readable('shared trouble'); await noOverflow('1280 shared trouble'); await shot('tech-panne-commune');
    const sharedFrom = await page.evaluate(() => H.navigations.length);
    await shared.getByRole('button', { name: '#92001' }).click();
    assert.deepEqual(await page.evaluate(from => H.navigations.slice(from), sharedFrom), [{ to: 'records', params: { ticketId: '92001' } }]);
    await page.setViewportSize({ width: 430, height: 760 }); await noOverflow('430 shared trouble'); await shot('tech-panne-commune-etroit'); await page.setViewportSize({ width: 1280, height: 800 });

    // ----- As a requester would see it -----
    await page.locator('.as-mode').getByRole('button', { name: 'Demandeur' }).click();
    assert.equal(await title.innerText(), 'Bonjour. Que se passe-t-il ?');
    assert.match(await page.locator('.as-banner').innerText(), /Vous voyez ce que verrait un demandeur/);
    await shot('dem-accueil');
    const article = await page.evaluate(() => { H.article = { ...H.sources.a, key: 'aide-1', kind: 'article', ticket: '', title: 'Messagerie : mot de passe', also: [] }; H.simple = () => H.view({ state: 'help', others: [], ongoing: H.open, question: '', advice: ['Fermez les autres logiciels.'], gestures: H.gestures().map(gesture => ({ ...gesture, sources: [H.article] })) }); return true; });
    assert.ok(article);
    const beforeRequester = await page.evaluate(() => H.asked.length);
    await ask('Ma messagerie redemande mon mot de passe');
    const asRequester = (await calls('assistant.ask')).at(-1);
    assert.equal(asRequester.mode, 'requester'); assert.equal(asRequester.memory, false); assert.equal(asRequester.history, false); assert.equal(asRequester.thread, null);
    await turn(t => t.resolve(H.simple()));
    await act('Ça marche').waitFor();
    assert.equal(await page.locator('.as-verdict').count(), 1, 'one gesture at a time');
    assert.doesNotMatch(await visible(), /#\d|tickets? lus/);
    await readable('requester', 26);
    const small = await page.evaluate(() => [...document.querySelectorAll('.as-body *, .as-dock *')].filter(node => node.offsetParent && [...node.childNodes].some(child => child.nodeType === 3 && child.textContent.trim()) && parseFloat(getComputedStyle(node).fontSize) < 16 && !node.closest('.as-live')).map(node => node.textContent));
    assert.deepEqual(small, []);
    assert.ok(await page.evaluate(() => [...document.querySelectorAll('.as-verdict button, .as-write .button')].every(node => node.getBoundingClientRect().height >= (node.closest(".as-verdict") ? 52 : 42))));
    await shot('dem-geste');
    await page.setViewportSize({ width: 430, height: 760 }); await noOverflow('430 requester'); await shot('dem-geste-430'); await page.setViewportSize({ width: 1280, height: 800 });
    await act('Ça ne marche pas').click();
    assert.match(await page.locator('.as-card').innerText(), /Recréer le profil/);
    await act('Ça ne marche pas').click();
    assert.equal(await title.innerText(), 'Votre demande est prête. Relisez-la.');
    const request = await page.getByLabel('Texte à relire').inputValue();
    assert.match(request, /Ma messagerie redemande mon mot de passe/);
    assert.match(request, /Déjà essayé, sans effet :\n- Supprimer le mot de passe enregistré\n- Recréer le profil de messagerie/);
    assert.equal((await calls('relais.ticket.create.prepare')).length, 0, 'a preview sends nothing');
    assert.equal(await page.evaluate(() => H.asked.length), beforeRequester + 1);
    await shot('dem-demande');
    await act('Revenir au mode Technicien').click();
    assert.equal(await title.innerText(), 'Que cherchez-vous ?');

    // ----- A real user account: straight to that screen, and a request that can leave -----
    modules = true;
    await load();
    await page.evaluate(() => { H.state.session.profile = { active: 'user', assigned: 'user', choices: [] }; H.agent = { ...H.agent, available: false, profile: { active: 'user' } }; return H.mount(); });
    assert.equal(await page.locator('.as-mode').count(), 0);
    await act('Me connecter à GLPI').waitFor();
    await act('Autres outils de l’assistant').click();
    await page.getByRole('menuitem').first().waitFor();
    assert.deepEqual(await page.getByRole('menuitem').allInnerTexts(), ['Questions précédentes', 'Conversation et suivi de mes demandes', 'Libérer la mémoire du poste']);
    await page.keyboard.press('Escape');
    await page.evaluate(() => { H.agent = { ...H.agent, available: true }; H.replies['relais.agent.connect'] = () => ({ session: { ...H.state.session, account: 'b' } }); });
    await act('Me connecter à GLPI').click();
    await page.waitForFunction(() => ![...document.querySelectorAll('button')].some(node => node.textContent === 'Me connecter à GLPI'));
    await act('Où en est ma demande ?').click();
    assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { to: 'relais', params: { question: 'Où en est ma demande ?' } });
    await ask('Je veux une nouvelle souris');
    assert.equal((await calls('assistant.ask')).at(-1).mode, undefined);
    await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [], work: { read: 0, model: 'absent', aside: [], removed: [] } })));
    await page.getByText('Votre demande est prête. Relisez-la.').waitFor();
    assert.match(await page.getByLabel('Description du ticket').inputValue(), /Je veux une nouvelle souris/);
    // What is written in the request survives another message and another page.
    await page.getByLabel('Description du ticket').fill('Je veux une souris pour gaucher');
    await ask('C’est pour le bureau 4');
    await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [], work: { read: 0, model: 'absent', aside: [], removed: [] } })));
    await page.evaluate(() => H.mount());
    await page.waitForFunction(() => H.calls('relais.agent.status').length > 2);
    assert.equal(await page.getByLabel('Description du ticket').inputValue(), 'Je veux une souris pour gaucher\nC’est pour le bureau 4');
    await act('Préparer l’aperçu GLPI').click();
    await page.waitForFunction(() => H.calls('relais.ticket.create.prepare').length === 1);
    assert.equal((await calls('relais.ticket.create.prepare'))[0].installation, 'https://glpi.example');
    assert.equal((await calls('relais.ticket.create.confirm')).length, 0);
    await act('Nouvelle question').click(); await ask('Crée un ticket pour mon écran');
    await turn(t => t.raw({ route: 'glpi' }));
    await page.getByLabel('Description du ticket').waitFor();
    // Security, in fixed words, without a gesture around it.
    await act('Nouvelle question').click(); await ask('J’ai cliqué sur un lien suspect');
    await turn(t => t.resolve(H.view({ state: 'alert', warning: 'N’utilisez plus ce poste.', gestures: [], advice: [], question: '', others: [] })));
    await page.getByRole('alert').filter({ hasText: 'N’utilisez plus ce poste.' }).waitFor();
    assert.equal(await page.locator('.as-verdict').count(), 0);

    // ----- The modules of the other parts, once there; a change of account clears the screen -----
    await page.evaluate(() => { H.unmount(); H.state.session = { ...H.state.session, profile: { active: 'tech', assigned: 'tech', choices: [] } }; return H.mount(); });
    assert.equal(await title.count() && await page.getByText('lien suspect').count(), 0, 'nothing of the other account stays');
    await page.locator('.as-mode').getByRole('button', { name: 'Technicien' }).click();
    await act('Autres outils de l’assistant').click();
    await page.getByRole('menuitem', { name: 'Savoir', exact: true }).click();
    await page.getByText('Écran savoir').waitFor();
    await act('Revenir à l’assistant').click();
    assert.ok(await title.isVisible());
    await ask('Une dernière question'); await turn(t => t.resolve()); await act('A réglé').waitFor();
    await page.evaluate(() => H.emit('session.changed', { ...H.state.session, revision: 2 }));
    assert.equal(await page.locator('.as-gesture').count(), 2, 'a new collection keeps the answer');
    await page.evaluate(() => H.emit('session.changed', { ...H.state.session, account: 'autre' }));
    assert.equal(await page.locator('.as-gesture').count(), 0);
    assert.ok(await page.getByText('La session a changé').isVisible());

    // ----- What a person really does between two answers. Each case starts from an empty page, and all of them are told when one fails. -----
    const lead = () => turn(t => t.show(H.view({ draft: true, question: '' })));
    const last = async () => (await calls('assistant.ask')).at(-1);
    const told = () => page.locator('.as-told').allInnerTexts();
    // Let the test settle the two operations separately, even on an unusually fast computer.
    async function undoStudy(repeat = false) {
      await page.evaluate(() => {
        H.replies['study.feedback'] = args => args.undo
          ? new Promise((resolve, reject) => { H.finishUndo = resolve; H.failUndo = reject; })
          : new Promise(resolve => { H.finishFeedback = resolve; });
      });
      await ask('La messagerie redemande le mot de passe');
      const { conversationId } = await last(), key = 'savoir:essai';
      await turn((t, key) => {
        const gestures = H.gestures();
        gestures[0].sources = [{ key, kind: 'note', title: 'Fiche relue par le service', text: 'Supprimer le mot de passe enregistré.', ticket: '', url: '', also: [] }];
        t.resolve(H.view({ gestures }));
      }, key);
      await act('Sans effet').click();
      await act('Annuler', page.locator('.as-gesture').first()).click();
      assert.equal(await page.locator('.as-notebook').count(), 0, 'the local undo is immediate');
      if (repeat) await act('Sans effet').click();
      const failed = { key, works: false, conversationId };
      assert.deepEqual(await calls('study.feedback'), [failed]);
      await page.evaluate(() => { H.finishFeedback({ saved: true, receipt: 'avis-test' }); });
      await page.waitForFunction(() => !!H.finishUndo);
      assert.deepEqual(await calls('study.feedback'), [failed, { key, conversationId, undo: 'avis-test' }]);
      assert.equal((await calls('relais.memory.forget.preview')).length, 0);
      assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
      return failed;
    }
    const cases = {
      'thanks keeps the answer, and enters neither the title nor the follow-up': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        await ask('merci'); await turn(t => t.raw({ mode: 'chat', message: 'Avec plaisir.', view: null, thread: null }));
        await page.getByText('Avec plaisir.').waitFor();
        assert.equal(await page.locator('.as-gesture').count(), 2);
        assert.deepEqual(await told(), []);
        assert.equal((await last()).thread.root, 'r1');
      },
      'a greeting is not the title of the problem that follows': async () => {
        await ask('Bonjour'); await turn(t => t.raw({ mode: 'chat', message: 'Bonjour. Quel est le problème ?', view: null, thread: null }));
        await page.getByText('Quel est le problème').waitFor();
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        await act('Copier').waitFor();
        assert.equal(await title.innerText(), 'Le badge est refusé'); assert.deepEqual(await told(), []);
      },
      'a text to send stands above the answer in hand, and changes on request': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        await ask('Rédige un mail pour dire au gardien que son badge est réparé');
        await turn(t => { t.step('text', 'J’écris le texte'); t.write('Objet : Badge\n\nBonj'); });
        await page.waitForFunction(() => document.querySelector('.as-letter-text')?.textContent.endsWith('Bonj'));
        assert.equal(await page.locator('.as-stages').count(), 0, 'no ticket is searched for a text');
        await turn(t => t.write('Objet : Badge\n\nBonjour,')); await page.getByText('Bonjour,').waitFor();
        const text = 'Objet : Badge\n\nBonjour,\n\nVotre badge est réparé depuis [à compléter].', written = (message, searchable) => turn((t, told) => t.raw({ mode: 'chat', talk: 'text', view: null, thread: null, mark: 'Écrit sans chercher dans vos tickets. Relisez avant d’envoyer.', notice: 'Remplacez « [à compléter] ».', ...told }), { message, searchable });
        await written(text, true); await act('Copier le texte').waitFor();
        assert.equal(await page.locator('.as-letter-text').textContent(), text);
        assert.match(await visible(), /Relisez avant d’envoyer\. Remplacez/);
        assert.equal(await page.locator('.as-gesture').count(), 2, 'the answer in hand stays under the text');
        assert.equal(await title.innerText(), 'Le badge est refusé'); assert.deepEqual(await told(), []);
        await noOverflow('with a text'); await readable('with a text'); assert.doesNotMatch(await visible(), engines); await shot('texte');
        await act('Copier le texte').click(); await page.waitForFunction(() => H.copied); assert.equal(await page.evaluate(() => H.copied), text);
        await ask('Plus court'); assert.equal((await last()).draft, text); assert.equal((await last()).thread.root, 'r1');
        await written('Bonjour, votre badge est réparé.', false); await page.getByText('Bonjour, votre badge est réparé.').waitFor();
        assert.equal(await act('Chercher dans les tickets résolus').count(), 0, 'a change of a text is no problem to search');
        await act('Fermer ce texte').click(); assert.equal(await page.locator('.as-letter').count(), 0); assert.equal(await page.locator('.as-gesture').count(), 2);
        await ask('Ça ne marche pas'); assert.equal((await last()).draft, undefined); assert.equal((await last()).thread.root, 'r1', 'the problem goes on');
      },
      'a text alone can be copied by its key, and searched instead': async () => {
        await ask('Écris une consigne pour la salle de réunion'); await turn(t => t.raw({ mode: 'chat', talk: 'text', message: 'Éteignez l’écran en partant.', mark: 'Écrit sans chercher dans vos tickets. Relisez avant d’envoyer.', notice: '', searchable: true, view: null, thread: null }));
        await act('Copier le texte').waitFor(); assert.equal(await title.innerText(), 'Écris une consigne pour la salle de réunion');
        assert.equal(await act('Fermer ce texte').count(), 0); assert.match(await input.getAttribute('placeholder'), /plus court/);
        await input.press('Alt+c'); await page.waitForFunction(() => H.copied === 'Éteignez l’écran en partant.');
        const before = await page.evaluate(() => H.asked.length); await act('Chercher dans les tickets résolus').click(); await asks(before + 1);
        const sent = await last(); assert.equal(sent.search, true); assert.equal(sent.draft, undefined); assert.equal(sent.question, 'Écris une consigne pour la salle de réunion');
        await turn(t => t.resolve()); await act('A réglé').waitFor(); assert.equal(await page.locator('.as-letter').count(), 0);
        assert.equal(await title.innerText(), 'Écris une consigne pour la salle de réunion'); assert.deepEqual(await told(), []);
      },
      'a name that nothing explains is shown with what speaks of it here, and explained only on request': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        const named = (others, message) => turn((t, told) => t.raw({ mode: 'chat', talk: 'text', searchable: false, thread: null, notice: '', mark: 'Une explication générale pourrait être fausse : ce nom est peut-être propre à votre service.', message: told.message,
          view: { ...H.view(), state: told.others.length ? 'choice' : 'nothing', named: 'Émetteur-4', gestures: [], advice: [], question: '', others: told.others.map(name => H.named[name]) } }), { others, message });
        await page.evaluate(() => { H.named = { ticket: { ...H.sources.c, problem: 'Panne depuis lundi. Le voyant de l’EMETTEUR 4 du quai est éteint.\nAucun autre message.' }, note: { ...H.sources.c, key: 'kbza:quai', kind: 'note', ticket: '', url: '', title: 'Note du service', problem: '', text: 'L’émetteur-4 du quai appelle le poste de garde.' } }; });
        await ask('C’est quoi l’Émetteur ?'); await named(['ticket', 'note'], 'Voici ce qui est écrit ici sur « Émetteur ».\n1. L’émetteur du quai appelle le poste de garde.\n2. Voyant éteint (ticket 91003)');
        await act('Expliquer quand même').waitFor();
        assert.equal(await page.locator('.as-letter-text').textContent(), 'Voici ce qui est écrit ici sur « Émetteur ».', 'each source has its line: the text does not say it twice');
        assert.deepEqual(await page.locator('.as-letter .as-exact').allInnerTexts(), ['Le voyant de l’EMETTEUR 4 du quai est éteint.', 'L’émetteur-4 du quai appelle le poste de garde.']);
        assert.equal(await page.locator('.as-gesture').count(), 2, 'the answer in hand stays'); assert.equal(await act('Chercher dans les tickets résolus').count(), 0);
        await noOverflow('with a name'); await readable('with a name'); assert.doesNotMatch(await visible(), engines); await shot('nom');
        await page.locator('.as-letter .as-ref').first().click(); await act('Ouvrir le ticket').first().waitFor();
        await act('Copier le texte').click(); await page.waitForFunction(() => /ticket 91003/.test(H.copied || ''));
        const before = await page.evaluate(() => H.asked.length); await act('Expliquer quand même').click(); await asks(before + 1);
        const sent = await last(); assert.equal(sent.explain, true); assert.equal(sent.draft, undefined); assert.equal(sent.question, 'C’est quoi l’Émetteur ?'); assert.equal(sent.thread.root, 'r1');
        await turn(t => t.raw({ mode: 'chat', talk: 'text', searchable: true, view: null, thread: null, notice: '', mark: 'Explication générale, à vérifier : elle ne vient pas de vos tickets.', message: 'Un émetteur envoie un signal.' }));
        await page.getByText('Un émetteur envoie un signal.').waitFor(); assert.equal(await act('Expliquer quand même').count(), 0); assert.equal(await page.locator('.as-letter .as-others').count(), 0);
        await ask('C’est quoi ZORBEK ?'); await named([], 'Je ne connais pas « ZORBEK », et rien ici n’en parle.'); await page.getByText('rien ici n’en parle').waitFor();
        await ask('Plus court'); assert.equal((await last()).draft, undefined, 'a name that is not known is no text to change');
      },
      'a ticket told in a few lines is the one in hand, to be opened or looked into': async () => {
        const url = 'https://glpi.example/front/ticket.form.php?id=91010', lines = 'Ticket 91010 : Badge refusé\nÉtat : En attente, ouvert le 04/03/2026\n\nProblème : le badge du gardien est refusé.\nFait : le voyant du lecteur reste rouge.\nÀ suivre : monter le nouveau lecteur.';
        const tell = state => turn((t, told) => t.raw({ mode: 'chat', talk: 'text', searchable: false, thread: null, message: told.lines, mark: 'Résumé écrit d’après le ticket 91010. Relisez avant de l’envoyer.', notice: 'Un échange privé, ou de visibilité inconnue, n’y figure pas.',
          view: { ...H.view(), state: told.state, gestures: [], advice: [], question: '', others: [], about: { ticket: '91010', title: 'Badge refusé', url: told.url } } }), { state, lines, url });
        await page.evaluate(address => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: address } }), url);
        await act('Enquêter sur ce ticket').waitFor(); await act('Résumer ce ticket').click();
        assert.equal((await last()).question, 'Résume le ticket 91010'); assert.equal((await last()).ticket, '91010');
        await turn(t => { t.step('text', 'Je résume le ticket 91010'); t.write('Ticket 91010 : Badge refusé'); }); await page.getByText('Ticket 91010 : Badge refusé').first().waitFor();
        assert.equal(await page.locator('.as-stages').count(), 0, 'no ticket is searched to tell one');
        await tell('told'); await act('Copier le texte').waitFor(); assert.equal(await page.locator('.as-letter-text').textContent(), lines);
        assert.match(await visible(), /Relisez avant de l’envoyer\. Un échange privé/); assert.equal(await act('Chercher dans les tickets résolus').count(), 0);
        await noOverflow('with a ticket told'); await readable('with a ticket told'); assert.doesNotMatch(await visible(), engines); await shot('resume');
        const opened = (await calls('library.reference')).length; await act('Ouvrir le ticket').click(); await page.waitForFunction(count => H.calls('library.reference').length === count + 1 || H.navigations.length > 0, opened);
        const before = await page.evaluate(() => H.asked.length); await act('Enquêter sur ce ticket').click(); await asks(before + 1);
        assert.equal((await last()).question, 'Comment résoudre le ticket 91010 ?'); assert.equal((await last()).ticket, '91010');
        await turn(t => t.resolve()); await act('A réglé').waitFor(); assert.equal(await page.locator('.as-letter').count(), 0);
        // Asked in the middle of an answer, it stands above it and leaves it as it was.
        await ask('Résume le ticket 91010'); await tell('settled'); await act('Ouvrir le ticket').first().waitFor();
        assert.equal(await page.locator('.as-gesture').count(), 2, 'the answer in hand stays'); assert.equal(await act('Enquêter sur ce ticket').count(), 0, 'a settled ticket has nothing to look into');
        await act('Fermer ce texte').click(); await ask('Ça ne marche pas'); assert.equal((await last()).thread.root, 'r1', 'the problem goes on'); await turn(t => t.resolve());
        // Without an answer in hand, what follows speaks of the ticket that was told.
        await act('Nouvelle question').click(); await page.evaluate(() => H.mount());
        await ask('Résume le ticket 91010'); assert.equal((await last()).ticket, undefined); await tell('told'); await act('Copier le texte').waitFor(); await page.locator('.as-chip').getByText('#91010').waitFor();
        await ask('Que faire ?'); assert.equal((await last()).ticket, '91010'); assert.equal((await last()).thread, null);
      },
      'a text that was stopped is kept, and says that its end is missing': async () => {
        await ask('Écris une annonce pour la coupure de lundi'); await turn(t => { t.step('text', 'J’écris le texte'); t.write('Lundi, le réseau sera'); });
        await page.getByText('Lundi, le réseau sera').waitFor(); await act('Arrêter').click();
        await page.getByText('ce texte est incomplet').waitFor(); assert.equal(await page.locator('.as-letter-text').textContent(), 'Lundi, le réseau sera');
        await ask('Une phrase de plus'); await turn(t => t.step('text', 'J’écris le texte')); await act('Arrêter').click();
        await act('Copier le texte').waitFor(); assert.equal(await page.locator('.as-letter-text').textContent(), 'Lundi, le réseau sera', 'the former text comes back');
      },
      'a stop or a failure leaves the answer in hand on the screen, with its alert': async () => {
        await ask('Le badge est refusé au portillon'); await turn(t => t.resolve()); await act('A réglé').waitFor();
        await ask('Au bureau 4'); await act('Arrêter').click(); await act('Reprendre').waitFor();
        assert.equal(await page.locator('.as-gesture').count(), 2, 'what was found stays after a stop');
        await act('Préparer un suivi').waitFor();
        await act('Reprendre').click(); await page.waitForFunction(() => H.asked.at(-1).args.question === 'Au bureau 4');
        await turn(t => t.fail(new Error('Panne inventée'))); await act('Réessayer').waitFor();
        assert.equal(await page.locator('.as-gesture').count(), 2, 'what was found stays after a failure');
        await act('Nouvelle question').click(); await ask('J’ai cliqué sur un lien suspect');
        await turn(t => t.resolve(H.view({ state: 'alert', warning: 'Isolez le poste du réseau.', gestures: [], advice: [], question: '', others: [] })));
        const alert = page.locator('.as-notice.is-danger'); await alert.waitFor();
        await ask('Le poste est au bureau 4'); await act('Arrêter').click(); await act('Reprendre').waitFor();
        assert.ok(await alert.isVisible(), 'the instruction of safety is not lost with a stop');
      },
      'what was stopped can be resumed by a requester': async () => {
        await asUser(); await ask('Le VPN est refusé'); await turn(t => t.resolve()); await act('Ça marche').first().waitFor();
        await ask('Au bureau 4'); await act('Arrêter').click();
        assert.ok(await act('Ça marche').first().isVisible(), 'the step in hand stays');
        const before = await page.evaluate(() => H.asked.length); await act('Reprendre').click(); await asks(before + 1);
        assert.equal((await last()).question, 'Au bureau 4');
      },
      'the solution tells the gesture of the answer on the screen': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
        await ask('Le badge est refusé au portillon'); await turn(t => t.resolve(H.view({ gestures: H.gestures().slice(0, 1) }))); await act('A réglé').first().click();
        await ask('Et au portail ?'); await turn(t => t.resolve(H.view({ gestures: [{ ...H.gestures()[1], key: 'autre', steps: ['Changer la pile du lecteur'] }] }))); await act('A réglé').first().click();
        await ask('Et au garage ?'); await turn(t => t.resolve(H.view({ gestures: H.gestures().slice(0, 1) })));
        await act('Relire la solution').click();
        const text = await page.getByRole('dialog').getByLabel('Texte à relire').inputValue(), first = await page.evaluate(() => H.gestures()[0].steps[0]);
        assert.ok(text.startsWith(first.slice(0, 12)), text); assert.doesNotMatch(text, /pile du lecteur/);
      },
      'a text being changed is not replaced by its first words, and a resumed question keeps what it asked': async () => {
        const letter = message => turn((t, told) => t.raw({ mode: 'chat', talk: 'text', searchable: true, view: null, thread: null, notice: '', mark: 'Relisez avant d’envoyer.', message: told }), message);
        await ask('Écris une annonce pour la coupure de lundi'); await letter('Lundi, le réseau sera coupé de 8 h à 10 h.'); await act('Copier le texte').waitFor();
        await ask('Plus court'); await turn(t => t.write('Lundi')); await page.locator('.as-letter-text').filter({ hasText: /^Lundi$/ }).waitFor();
        await act('Arrêter').click(); await act('Reprendre').waitFor();
        assert.equal(await page.locator('.as-letter-text').textContent(), 'Lundi, le réseau sera coupé de 8 h à 10 h.');
        await act('Nouvelle question').click(); await ask('Écris une consigne pour la salle'); await letter('Éteignez l’écran en partant.');
        await act('Chercher dans les tickets résolus').click(); await page.waitForFunction(() => H.asked.at(-1).args.search === true);
        await act('Arrêter').click(); await act('Reprendre').click();
        await page.waitForFunction(count => H.asked.length === count, await page.evaluate(() => H.asked.length));
        assert.equal((await last()).question, 'Écris une consigne pour la salle'); assert.equal((await last()).search, true, 'the search in the tickets is resumed, not the text');
      },
      'a conversation goes on when its account is known, and stops for another one': async () => {
        await asUser();
        const before = await page.evaluate(() => ({ agent: H.agent, session: H.state.session, connect: H.replies['relais.agent.connect'] }));
        const connect = account => page.evaluate(name => { H.replies['relais.agent.connect'] = () => ({ session: { ...H.state.session, account: name } }); H.agent = { ...H.agent, canConnect: true, available: false }; H.unmount(); return H.mount(); }, account);
        try {
          await page.evaluate(() => { H.state.session = { ...H.state.session, account: '' }; });
          await connect('premier'); await ask('Mon dossier personnel est vide');
          await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [] })));
          const description = page.getByLabel('Description du ticket'); await description.waitFor();
          await act('Me connecter à GLPI').first().click(); await page.waitForFunction(() => H.state.session.account === 'premier');
          assert.match(await description.inputValue(), /Mon dossier personnel est vide/, 'nobody loses their words by connecting');
          // The connection is lost, and something is still written before the next person signs in.
          await page.evaluate(() => { H.state.session = { ...H.state.session, account: '' }; H.emit('session.changed', H.state.session); });
          await ask('Depuis lundi'); await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [] }))); await description.waitFor();
          assert.match(await description.inputValue(), /Mon dossier personnel est vide/, 'a lost connection takes nothing away');
          await connect('second'); await act('Me connecter à GLPI').first().click(); await page.waitForFunction(() => H.state.session.account === 'second');
          await page.waitForFunction(() => !document.body.innerText.includes('Mon dossier personnel') && ![...document.querySelectorAll('input, textarea')].some(node => node.value.includes('Mon dossier personnel')));
        } finally { await page.evaluate(kept => { H.agent = kept.agent; H.state.session = kept.session; delete H.replies['relais.agent.connect']; }, before); }
      },
      'what was stopped is still known when the search goes on': async () => {
        await ask('Le badge est refusé au portillon'); await lead(); await act('Arrêter').click();
        await act('Autre piste').click(); await page.waitForFunction(() => H.asked.at(-1).args.question === 'Une autre piste');
        const { thread } = await last();
        assert.match(thread?.problem?.told || '', /Le badge est refusé au portillon/);
        assert.ok(thread.problem.tried.includes('g1') && thread.problem.tried.includes('g2'));
        await turn(t => t.resolve()); await ask('Au bureau 4'); await turn(t => t.fail(new Error('Panne inventée'))); await act('Réessayer').waitFor();
        await ask('Depuis lundi');
        assert.match((await last()).thread.problem.told, /Au bureau 4/, 'a precision that was never answered goes with the next one');
      },
      'leads that all failed after a stop send the search further': async () => {
        await ask('x'.repeat(3000)); await lead(); await act('Arrêter').click();
        await act('Sans effet').click(); await act('Sans effet').click();
        await page.waitForFunction(() => H.asked.at(-1).args.question === 'Aucune de ces pistes n’a marché');
        const { thread } = await last();
        assert.ok(thread.problem.told.length > 100 && thread.problem.told.length <= 900, 'the host refuses more than 900 characters');
        assert.ok([thread.subject.length <= 140, thread.question.length <= 200, thread.root.length <= 200].every(Boolean));
      },
      'GLPI asked again still knows what failed': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve(H.view({ work: { ...H.view().work, unreachable: true } })));
        await act('Sans effet').click(); await act('Vérifier de nouveau').click();
        await page.waitForFunction(() => document.querySelector('.as-stages'));
        const again = await last();
        assert.equal(again.question, 'Le badge est refusé');
        assert.ok(again.thread?.problem.tried.includes('g1'));
        await turn(t => t.resolve(H.view({ gestures: H.gestures().slice(1) })));
        await act('A réglé').waitFor(); assert.ok(await page.locator('.as-side .as-notebook').isVisible());
      },
      'a question that is no yes or no': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve(H.view({ question: 'Quel est le message exact affiché, et depuis quand ?' })));
        await page.locator('.as-decide').waitFor();
        assert.deepEqual(await page.locator('.as-decide button').allInnerTexts(), ['Je ne sais pas']);
        await ask('Au bureau 4'); await turn(t => t.resolve(H.view({ question: 'Quelqu’un a-t-il changé le badge ?' })));
        await page.locator('.as-decide').waitFor();
        assert.deepEqual(await page.locator('.as-decide button').allInnerTexts(), ['Oui', 'Non', 'Je ne sais pas']);
      },
      'a second « A réglé » does not make « Annuler » forget to forget': async () => {
        await page.evaluate(() => { localStorage.setItem('glpi-pilot:relais:memory', 'on'); let known = false; H.replies['relais.memory.feedback'] = () => { const before = known; known = true; return { saved: true, known: before, item: { id: 'souvenir-essai' } }; }; });
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        const from = (await calls('relais.memory.forget')).length;
        await act('A réglé').click(); await act('A réglé').click();
        await act('Annuler', page.locator('.as-gesture').first()).click();
        await page.waitForFunction(count => H.calls('relais.memory.forget').length === count + 1, from);
        await page.evaluate(() => { delete H.replies['relais.memory.feedback']; });
      },
      'undoing « Sans effet » on a learned note waits for its own receipt': async () => {
        await undoStudy();
        await page.evaluate(() => { H.finishUndo({ saved: true }); });
        await page.waitForFunction(() => H.said.includes('Annulé.'));
        assert.deepEqual(await page.evaluate(() => H.toasts), []);
      },
      'a second failure waits until the first receipt has been withdrawn': async () => {
        const failed = await undoStudy(true);
        await page.evaluate(() => { H.finishUndo({ saved: true }); });
        await page.waitForFunction(() => H.calls('study.feedback').length === 3);
        assert.deepEqual((await calls('study.feedback'))[2], failed);
        assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
        await page.evaluate(() => { H.finishFeedback({ saved: true, receipt: 'second-avis' }); });
        await act('Annuler', page.locator('.as-gesture').first()).click();
        await page.waitForFunction(() => H.calls('study.feedback').length === 4);
        assert.deepEqual((await calls('study.feedback'))[3], { key: failed.key, conversationId: failed.conversationId, undo: 'second-avis' });
        await page.evaluate(() => { H.finishUndo({ saved: true }); });
        await page.waitForFunction(() => H.said.includes('Annulé.'));
        assert.equal(await page.locator('.as-notebook').count(), 0);
      },
      'a second ticket verdict waits for the previous memory to be forgotten': async () => {
        await page.evaluate(() => {
          H.replies['relais.memory.feedback'] = () => new Promise(resolve => { H.finishFeedback = resolve; });
          H.replies['relais.memory.forget'] = () => new Promise(resolve => { H.finishForget = resolve; });
        });
        await ask('Le badge est refusé'); await turn(t => t.resolve());
        await act('Sans effet').click();
        await act('Annuler', page.locator('.as-gesture').first()).click();
        await act('A réglé').click();
        assert.equal((await calls('relais.memory.feedback')).length, 1);
        await page.evaluate(() => H.finishFeedback({ saved: true, item: { id: 'premier-avis' } }));
        await page.waitForFunction(() => !!H.finishForget);
        assert.deepEqual(await calls('relais.memory.forget.preview'), [{ ids: ['premier-avis'] }]);
        assert.equal((await calls('relais.memory.feedback')).length, 1);
        await page.evaluate(() => H.finishForget({ forgotten: 1 }));
        await page.waitForFunction(() => H.calls('relais.memory.feedback').length === 2);
        assert.deepEqual((await calls('relais.memory.feedback')).map(item => item.works), [false, true]);
        await page.evaluate(() => H.finishFeedback({ saved: true, item: { id: 'second-avis' } }));
        assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
      },
      'a learned note can refuse an undo after the notebook has been restored': async () => {
        await undoStudy();
        await page.evaluate(() => { H.finishUndo({ saved: false }); });
        await page.waitForFunction(() => H.toasts.length === 1);
        assert.deepEqual(await page.evaluate(() => H.toasts[0]), ['Avis retiré du carnet. L’enregistrement de cette annulation n’a pas été confirmé.', 'warning']);
        assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
        assert.equal(await page.locator('.as-notebook').count(), 0);
      },
      'a failed undo on a learned note is not announced as saved': async () => {
        await undoStudy();
        await page.evaluate(() => { H.failUndo(new Error('Échec inventé')); });
        await page.waitForFunction(() => H.toasts.length === 1);
        assert.equal(await page.evaluate(() => H.toasts[0][1]), 'warning');
        assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
      },
      'a late undo on a learned note says nothing in a new conversation': async () => {
        await undoStudy();
        await act('Nouvelle question').click();
        await page.evaluate(() => { H.failUndo(new Error('Échec inventé')); });
        assert.deepEqual(await page.evaluate(() => H.toasts), []);
        assert.equal(await page.evaluate(() => H.said.includes('Annulé.')), false);
      },
      'another problem leaves the ticket of the former one': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
        await act('Enquêter sur ce ticket').click(); await turn(t => t.resolve()); await act('Copier').waitFor();
        await ask('Mon imprimante fume'); await turn(t => t.resolve(H.view(), { thread: { ...H.answer(t.args).thread, root: 'autre' } })); await act('Copier').waitFor();
        assert.equal(await page.locator('.as-chip').isVisible(), false);
        await act('Préparer un suivi').click();
        assert.equal(await page.getByRole('dialog').getByRole('button', { name: /#91010/ }).count(), 0);
        await page.keyboard.press('Escape');
      },
      'the ticket that the host read is the one in hand, and is not named again': async () => {
        await ask('Ticket 91020 : le badge est refusé');
        await turn(t => t.resolve(H.view({ about: { ticket: '91020', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91020' } }), { notice: 'Le ticket 91020 est déjà résolu.' }));
        await page.locator('.as-chip').getByText('#91020').waitFor();
        assert.ok(await page.getByText('Le ticket 91020 est déjà résolu.').isVisible(), 'what the host adds is told');
        await act('Préparer un suivi').click();
        await page.getByRole('dialog').getByRole('button', { name: 'Préparer l’ajout au ticket #91020' }).waitFor();
        await page.keyboard.press('Escape');
        await act('Nouvelle question').click();
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
        await act('Enquêter sur ce ticket').click();
        assert.equal((await last()).ticket, '91010');
        await turn(t => t.resolve()); await ask('Au bureau 4');
        assert.equal((await last()).ticket, undefined, 'a ticket that could not be read must not cut the conversation');
        await turn(t => t.resolve());
      },
      'a ticket without a title is looked into as well': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: '', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
        await act('Enquêter sur ce ticket').click();
        assert.equal((await last()).question, 'Comment résoudre le ticket 91010 ?'); assert.equal((await last()).ticket, '91010');
      },
      'a ticket of another GLPI is never written to': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://ancien.example/front/ticket.form.php?id=91010' } }));
        await page.waitForFunction(() => H.calls('relais.warm').length > 0);
        await act('Enquêter sur ce ticket').click();
        assert.equal((await last()).ticket, undefined);
        await turn(t => t.resolve()); await act('Préparer un suivi').click();
        assert.equal(await page.getByRole('dialog').getByRole('button', { name: /#91010/ }).count(), 0);
        await page.keyboard.press('Escape');
      },
      'the model comes back while the next question is being written': async () => {
        await page.waitForFunction(() => H.calls('relais.warm').length > 0);
        const box = page.locator('.as-write textarea'), opened = (await calls('relais.warm')).length;
        await ask('Le badge est refusé'); await turn(t => t.resolve()); await act('A réglé').waitFor();
        await box.fill('Et'); assert.equal((await calls('relais.warm')).length, opened, 'it has just answered');
        await page.evaluate(() => { const now = Date.now.bind(Date); Date.now = () => now() + 300000; });
        await box.fill('Et au'); await box.fill('Et au bureau 4 ?');
        const warmed = await calls('relais.warm');
        assert.equal(warmed.length, opened + 1, 'asked back once, at the first word'); assert.deepEqual(warmed.at(-1), warmed[0]);
        assert.equal(await box.inputValue(), 'Et au bureau 4 ?');
      },
      'the keys do nothing on a page that is not shown, and an order waits for its return': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve()); await act('A réglé').waitFor();
        await act('Autres outils de l’assistant').click(); await page.getByRole('menuitem', { name: 'Savoir', exact: true }).click(); await page.getByText('Écran savoir').waitFor();
        await page.keyboard.press('Alt+Digit2'); await act('Revenir à l’assistant').click();
        assert.equal(await page.locator('.as-notebook').count(), 0);
        const from = await page.evaluate(() => H.navigations.length);
        await ask('Liste mes tickets');
        await act('Autres outils de l’assistant').click(); await page.getByRole('menuitem', { name: 'Savoir', exact: true }).click(); await page.getByText('Écran savoir').waitFor();
        await turn(t => t.raw({ route: 'glpi' })); await page.waitForTimeout(100);
        assert.equal(await page.evaluate(() => H.navigations.length), from, 'nobody is taken away from a sheet being read');
        await act('Revenir à l’assistant').click(); await act('Ouvrir l’atelier').click();
        assert.equal(await page.evaluate(() => H.navigations.length), from + 1);
      },
      'a stop that nobody asked for says so': async () => {
        await ask('Le badge est refusé'); await turn(t => t.fail(Object.assign(new Error('x'), { code: 'CANCELLED' })));
        await act('Reprendre').waitFor();
        assert.equal(await page.getByText(/à votre demande/).count(), 0);
      },
      'the history away is told without the name of an engine': async () => {
        await ask('Le badge est refusé'); await turn(t => t.resolve(H.view(), { historyNotice: 'Historique KBZA temporairement indisponible.' })); await act('Copier').waitFor();
        assert.doesNotMatch(await visible(), engines); assert.match(await visible(), /échanges précédents/);
      },
      'a message to the requester keeps its words': async () => {
        const plain = await page.evaluate(async () => { const { withoutTickets } = await import('/js/pages/assistant/carnet.js');
          return withoutTickets('Ouvrez Outlook sous Windows 11 (ticket #11, n° 11), comme au 91001.', [{ ticket: '11', title: 'Outlook' }, { ticket: '91001', title: '' }]); });
        assert.match(plain, /^Ouvrez Outlook sous Windows 11/); assert.doesNotMatch(plain, /#|n°|91001/);
      },
      'a conversation read again says whether it goes on': async () => {
        await page.evaluate(() => { H.replies['relais.kbza.operation'] = args => args.action === 'glpi-conversations'
          ? { sessions: [{ id: 'c1', title: 'Badge ancien', messages: 2 }] } : { id: 'c1', title: 'Badge ancien', restorable: H.restorable === true, messages: [{ id: 'm1', role: 'user', content: 'Le badge est refusé' }] }; });
        const open = async () => { await act('Autres outils de l’assistant').click(); await page.getByRole('menuitem', { name: 'Questions précédentes' }).click(); await act('Ouvrir Badge ancien').click(); };
        await open(); await page.getByText('Votre prochain message commence une nouvelle question').waitFor();
        await ask('Mon imprimante est lente'); assert.equal(await title.innerText(), 'Mon imprimante est lente'); assert.notEqual((await last()).historyConversationId, 'c1');
        await turn(t => t.resolve()); await page.evaluate(() => { H.restorable = true; });
        await open(); await page.getByText('Votre prochain message la continue').waitFor();
        await ask('Toujours pareil'); assert.equal(await title.innerText(), 'Badge ancien'); assert.equal((await last()).historyConversationId, 'c1');
      },
      'a ticket that this computer does not keep opens through the workshop': async () => {
        await page.evaluate(() => { H.replies['library.reference'] = () => ({ found: false, ticket: { id: '91010' }, installation: 'https://glpi.example' }); return H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }); });
        const from = await page.evaluate(() => H.navigations.length);
        await input.fill('ouvre ce ticket'); await input.press('Enter');
        await page.waitForFunction(count => H.navigations.length > count, from);
        assert.deepEqual(await page.evaluate(() => H.navigations.at(-1)), { to: 'relais', params: { question: 'Ouvre le ticket #91010' } });
        await page.evaluate(() => { H.replies['library.reference'] = () => { throw new Error('Copie illisible'); }; });
        await input.fill('ouvre ce ticket'); await input.press('Enter'); await page.getByText('Copie illisible').waitFor();
      },
      'where no ticket tells the problem, the closest one is there to compare, already open': async () => {
        await ask('Le second facteur ne transmet pas le jeton');
        await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], question: '' })));
        const list = page.locator('.as-others'), told = page.getByText('Désactivation d’un complément.');
        await told.waitFor();
        assert.match(await list.innerText(), /^Le cas le plus proche, à comparer avec le vôtre/);
        assert.match(await page.locator('.as-zone.is-glpi').innerText(), /Aucun ticket résolu ne décrit ce problème\./);
        await shot('tech-plus-proche');
        await list.getByRole('button', { name: 'Le cas le plus proche' }).click(); assert.equal(await told.count(), 0, 'it folds like the others');
        await list.getByRole('button', { name: 'Le cas le plus proche' }).click(); await told.waitFor();
      },
      'one word lists the problems already settled, and a click asks for that one': async () => {
        await ask('messagerie');
        await turn(t => t.resolve(H.view({ state: 'choice', gestures: [], advice: [], question: '', others: [H.sources.a, H.sources.c], work: { ...H.view().work, model: 'absent' } })));
        const zone = page.locator('.as-zone.is-glpi'), pick = page.getByRole('button', { name: 'Messagerie qui redemande le mot de passe' });
        await pick.waitFor();
        assert.match(await zone.innerText(), /Un seul mot ne suffit pas pour trouver le bon remède/); assert.doesNotMatch(await zone.innerText(), /aucun retenu|Aucun ticket résolu/);
        assert.match(await page.locator('.as-others').innerText(), /^Problèmes déjà réglés sur ce sujet/); assert.equal(await page.locator('.as-pick').count(), 2);
        assert.equal(await act('Préparer un suivi').count() + await act('Message au demandeur').count(), 0, 'nothing was tried yet');
        await shot('tech-mot-seul');
        await pick.click(); await page.waitForFunction(() => H.asked.at(-1).args.question === 'Messagerie qui redemande le mot de passe');
        await turn(t => t.resolve(H.view())); await act('A réglé').waitFor();
        assert.match(await page.locator('.as-question').first().innerText(), /messagerie/i);
      },
      'what could not be remembered says so': async () => {
        await ask('La messagerie redemande le mot de passe'); await turn(t => t.resolve(H.view()));
        await page.evaluate(() => { localStorage.setItem('glpi-pilot:relais:memory', 'on'); H.replies['relais.memory.feedback'] = () => Promise.reject(new Error('Cette source n’est plus dans la conversation.')); });
        try {
          await act('Sans effet').click();
          await page.locator('.as-side .as-notebook').getByText('Gardé dans cette conversation seulement.').waitFor();
        } finally { await page.evaluate(() => { delete H.replies['relais.memory.feedback']; }); }
      },
      'a user finds their order again, and a second problem has its own request': async () => {
        await page.evaluate(() => { H.unmount(); H.state.session = { ...H.state.session, profile: { active: 'user', assigned: 'user', choices: [] } }; return H.mount(); });
        await ask('Crée un ticket pour mon écran');
        await page.evaluate(() => H.unmount()); await turn(t => t.raw({ route: 'glpi' })); await page.evaluate(() => H.mount());
        await page.getByLabel('Description du ticket').waitFor();
        assert.match(await page.getByLabel('Description du ticket').inputValue(), /Crée un ticket pour mon écran/);
        await page.evaluate(() => { H.replies['relais.ticket.create.prepare'] = args => ({ token: 'essai', title: args.title, description: args.description, expiresAt: new Date(Date.now() + 60000).toISOString() }); H.replies['relais.ticket.create.confirm'] = () => ({ state: 'created', ticketId: '91030' }); });
        await page.getByLabel('Titre du ticket').fill('Écran #1045');
        await act('Préparer l’aperçu GLPI').click(); await act('Confirmer la création dans GLPI').click(); await page.getByText(/Ticket créé dans GLPI/).waitFor();
        await ask('Mon téléphone ne sonne plus, erreur #1045');
        await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [] }), { thread: { ...H.answer(t.args).thread, root: 'telephone' } }));
        await page.getByText('Votre demande est prête. Relisez-la.').waitFor();
        assert.match(await page.getByLabel('Description du ticket').inputValue(), /Mon téléphone ne sonne plus/);
        assert.match(await page.getByLabel('Titre du ticket').inputValue(), /erreur #1045/, 'the words of the person are theirs');
      },
      'a capture pasted in the box: its words come there, to be read again': async () => {
        await page.evaluate(() => { H.replies['assistant.picture.read'] = () => new Promise((resolve, reject) => { H.read = text => resolve({ text }); H.unread = message => reject(new Error(message)); }); });
        const box = page.locator('.as-write textarea'), note = page.locator('.as-hint.is-note'), hint = page.locator('#as-hint');
        const sent = () => calls('assistant.picture.read').then(list => list.map(item => item.picture));
        const reading = async count => { await page.waitForFunction(n => H.calls('assistant.picture.read').length === n, count); assert.equal(await note.innerText(), 'Je lis le texte de l’image sur ce poste…'); };
        await box.fill('Depuis ce matin');
        assert.equal(await paste([[420, 130]]), true); await reading(1);
        assert.match((await sent())[0], /^iVBORw0KGgo/, 'a PNG, without the header of a data address');
        await page.evaluate(() => H.read('Impossible d’accéder au partage\nCode d’erreur : 0x80070035'));
        await note.getByText('Relisez-le, surtout les codes et les chemins.').waitFor();
        assert.equal(await box.inputValue(), 'Depuis ce matin\nImpossible d’accéder au partage\nCode d’erreur : 0x80070035');
        assert.ok((await page.evaluate(() => H.said)).some(line => /Relisez-le/.test(line)), 'told to a screen reader');
        assert.equal(await page.evaluate(() => H.asked.length), 0, 'nothing leaves before the person sends it');
        assert.ok(await box.evaluate(node => node.scrollHeight <= node.clientHeight + 1), 'every line read shows');
        await readable('capture'); await noOverflow('capture'); await shot('tech-capture');
        await page.evaluate(() => { H.unmount(); return H.mount(); });
        assert.match(await box.inputValue(), /0x80070035$/, 'kept with the words typed');
        await box.press('Enter'); await asks(1);
        assert.match(await page.evaluate(() => H.asked.at(-1).args.question), /^Depuis ce matin\nImpossible/); assert.equal(await note.isVisible(), false);
        // While the answer is prepared, and from anywhere on the page.
        assert.equal(await paste([[420, 130]], '', '.as-question'), true); await reading(2);
        await page.evaluate(() => H.read('Accès refusé')); await note.getByText('Relisez-le').waitFor();
        assert.equal(await box.inputValue(), 'Accès refusé'); assert.equal(await box.evaluate(node => document.activeElement === node), true);
        // At the cursor, in the middle of a sentence.
        await box.fill('Avant après'); await box.evaluate(node => node.setSelectionRange(5, 6));
        await paste([[420, 130]]); await reading(3); await page.evaluate(() => H.read('Erreur 5')); await note.getByText('Relisez-le').waitFor();
        assert.equal(await box.inputValue(), 'Avant\nErreur 5\naprès');
        // The cells of a workbook bring their text and their picture: the browser pastes the text, as before.
        assert.equal(await paste([[420, 130]], 'Cellule'), false); assert.equal(await paste([], 'Un texte'), false); assert.equal((await sent()).length, 3);
        // Two captures, one after the other.
        await box.fill(''); await paste([[420, 130]]); await paste([[300, 90]]); await reading(4);
        await page.evaluate(() => H.read('Première')); await page.waitForFunction(() => H.calls('assistant.picture.read').length === 5);
        await page.evaluate(() => H.read('Seconde')); await page.waitForFunction(() => /Seconde/.test(document.querySelector('.as-write textarea').value));
        assert.equal(await box.inputValue(), 'Première\nSeconde');
        // What does not work is said, and the words typed stay.
        await paste([[420, 130]]); await reading(6); await page.evaluate(() => H.read(''));
        await hint.getByText('Aucun texte lisible dans cette image. Recadrez-la sur le message, ou recopiez-le.').waitFor(); assert.equal(await note.isVisible(), false);
        await paste([[420, 130]]); await reading(7); assert.equal(await hint.isVisible(), false); await page.evaluate(() => H.read('mot '.repeat(1100).trim()));
        await hint.getByText(/trop de texte \(4\s399 caractères\)\. Recadrez-la sur le message d’erreur : Windows \+ Maj \+ S\./).waitFor();
        await paste([[420, 130]]); await reading(8); await page.evaluate(() => H.unread('Aucune langue de reconnaissance de texte n’est installée pour ce compte Windows.'));
        await hint.getByText('Aucune langue de reconnaissance de texte n’est installée pour ce compte Windows. Recopiez le message affiché.').waitFor();
        await paste([[0, 0]]); await hint.getByText('Cette image n’a pas pu être lue.').waitFor(); assert.equal((await sent()).length, 8);
        assert.equal(await box.inputValue(), 'Première\nSeconde');
        // A capture of several screens is brought down to a size that the host accepts.
        await paste([[7200, 60]]); await reading(9);
        assert.deepEqual(await page.evaluate(() => { const bytes = Uint8Array.from(atob(H.calls('assistant.picture.read').at(-1).picture.slice(0, 64)), letter => letter.charCodeAt(0)), view = new DataView(bytes.buffer); return [view.getUint32(16), view.getUint32(20)]; }), [6000, 50]);
        // The page was left: what comes late goes nowhere.
        await page.evaluate(() => { H.unmount(); H.read('Trop tard'); return H.mount(); });
        assert.equal(await box.inputValue(), 'Première\nSeconde'); assert.equal(await note.isVisible(), false);
        assert.equal(await paste([[420, 130]]), true); await reading(10); await page.evaluate(() => H.read('Une seule fois')); await note.getByText('Relisez-le').waitFor();
        assert.equal(await box.inputValue(), 'Première\nSeconde\nUne seule fois', 'a page shown again listens once');
      },
      'a requester pastes a capture too': async () => {
        await page.evaluate(() => { H.unmount(); H.state.session = { ...H.state.session, profile: { active: 'user', assigned: 'user', choices: [] } }; H.replies['assistant.picture.read'] = () => Promise.resolve({ text: 'Votre session a expiré' }); return H.mount(); });
        assert.match(await page.locator('.as-write textarea').getAttribute('placeholder'), /capture d’écran/);
        await paste([[420, 130]]); await page.locator('.as-hint.is-note').getByText('Relisez-le').waitFor();
        assert.equal(await page.locator('.as-write textarea').inputValue(), 'Votre session a expiré');
        await readable('capture, demandeur'); await noOverflow('capture, demandeur'); await shot('demandeur-capture');
      },
      'a requester reads an answer that holds in one line': async () => {
        await asUser(); await ask('Je n’ai plus de réseau');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [{ ...H.gestures()[0], steps: ['1. Rebranchez le câble. 2. Redémarrez le poste.'] }] })));
        await act('Ça marche').waitFor();
        assert.equal(await page.locator('.as-card .as-said').textContent(), '1. Rebranchez le câble.\n2. Redémarrez le poste.');
        await shot('dem-une-ligne');
      },
      // Nobody waits for the models to be told not to touch this computer any more.
      'a requester reads an alert before the search is over': async () => {
        await asUser(); await ask('J’ai cliqué sur un lien suspect');
        await turn(t => { H.said = []; t.show(H.view({ state: 'alert', draft: true, warning: 'N’utilisez plus ce poste.', gestures: [], advice: [], question: '', others: [] })); });
        const alarm = page.locator('.as-notice.is-danger').filter({ hasText: 'N’utilisez plus ce poste.' }); await alarm.waitFor();
        await turn(t => t.step('search', 'Je cherche dans l’aide publiée')); await page.waitForTimeout(100);
        assert.deepEqual([await alarm.count(), await page.getByText('Je cherche dans l’aide du service.').count(), await page.getByRole('alert').filter({ hasText: 'N’utilisez plus' }).count()], [1, 0, 0], 'nothing says that the person should wait, and nothing repeats the alert');
        await readable('alert, requester'); await shot('dem-alerte-tout-de-suite');
        await turn(t => t.resolve(H.view({ state: 'alert', warning: 'N’utilisez plus ce poste.', gestures: [], advice: [], question: '', others: [] })));
        await act('Préparer aussi une demande écrite').waitFor();
        assert.equal(await act('Je préfère envoyer une demande').count(), 0, 'only one way to write under an alert');
        assert.equal(await page.getByRole('alert').filter({ hasText: 'N’utilisez plus ce poste.' }).count(), 1);
        assert.equal(await page.evaluate(() => H.said.filter(text => text.includes('N’utilisez plus ce poste')).length), 1, 'a screen reader says this alert once');
      },
      'a requester writes a request from any screen': async () => {
        await asUser();
        const description = page.getByLabel('Description du ticket');
        await ask('Bonjour');
        await turn(t => t.raw({ mode: 'chat', message: 'Bonjour ! Que se passe-t-il ?', view: null, thread: null }));
        await page.getByText('Bonjour ! Que se passe-t-il ?').waitFor();
        await act('Je préfère envoyer une demande').click();
        await description.waitFor();
        assert.equal(await description.inputValue(), '', 'a greeting is no problem to send');
        assert.equal(await title.innerText(), 'Votre demande');
        await readable('a blank request'); await noOverflow('a blank request'); await shot('dem-demande-vide');
        await act('Revenir').click();
        await page.getByText('Bonjour ! Que se passe-t-il ?').waitFor();
        await act('Nouvelle question').click(); await ask('ça marche pas');
        await turn(t => t.raw({ mode: 'describe', message: 'Pouvez-vous préciser ce qui bloque ?', view: null, thread: null }));
        await page.getByText('Pouvez-vous préciser ce qui bloque ?').waitFor();
        await act('Je préfère envoyer une demande').click();
        await description.waitFor();
        assert.match(await description.inputValue(), /ça marche pas/);
        await act('Nouvelle question').click(); await ask('Mon écran est noir');
        await act('Arrêter').click(); await act('Reprendre').waitFor();
        await act('Je préfère envoyer une demande').click();
        await description.waitFor();
        assert.match(await description.inputValue(), /Mon écran est noir/);
        await act('Revenir').click(); await act('Reprendre').waitFor();
        await act('Nouvelle question').click(); await ask('Je n’ai plus de réseau');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[0]] })));
        await act('Ça marche').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        await act('Je préfère envoyer une demande').click();
        await description.waitFor();
        // An advice that worked leaves the same way out, and the way back.
        await act('Nouvelle question').click(); await ask('La box ne répond plus');
        await turn(t => t.resolve(H.view({ state: 'help', advice: ['Redémarrez la box.'], question: '', others: [], gestures: [] })));
        await act('Ça marche').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        await act('Je préfère envoyer une demande').click();
        await description.waitFor();
        await act('Revenir').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        // What was tried is not said to be missing, and the question that would help is asked beside the request.
        await act('Nouvelle question').click(); await ask('Je n’ai plus de son');
        await turn(t => t.resolve(H.view({ state: 'tried', advice: [], question: 'Quel message s’affiche, s’il y en a un ?', others: [], gestures: [] })));
        await page.getByText(/Je n’ai pas d’autre aide sur ce problème\. Quel message s’affiche/).waitFor();
        await shot('dem-deja-essaye');
      },
      'a requester keeps the alert beside the request': async () => {
        await asUser();
        const description = page.getByLabel('Description du ticket');
        await ask('J’ai cliqué sur un lien suspect');
        await turn(t => t.resolve(H.view({ state: 'alert', warning: 'N’utilisez plus ce poste.', gestures: [], advice: [], question: '', others: [] })));
        await ask('Que sais-tu de moi ?');
        await turn(t => t.raw({ mode: 'memory', message: 'Aucun souvenir pour le moment.', memoryCard: { action: 'list', items: [], total: 0 } }));
        await page.getByText('Aucun souvenir pour le moment.').waitFor();
        assert.equal(await page.locator('[data-focus="request"]').count(), 1);
        assert.ok(await page.getByRole('alert').filter({ hasText: 'N’utilisez plus ce poste.' }).isVisible());
        await act('Préparer aussi une demande écrite').click();
        await description.waitFor();
        assert.match(await description.inputValue(), /lien suspect/);
        assert.doesNotMatch(await description.inputValue(), /Que sais-tu/);
        assert.equal(await act('Poser la question telle quelle').count(), 0);
        assert.ok(await page.locator('.as-notice.is-danger').filter({ hasText: 'N’utilisez plus ce poste.' }).isVisible());
        assert.equal(await page.getByText('Je n’ai pas trouvé d’aide sur ce problème.').count(), 0);
        await readable('a request under an alert'); await noOverflow('a request under an alert'); await shot('dem-demande-alerte');
        await act('Revenir').click(); await act('Préparer aussi une demande écrite').waitFor();
        assert.equal(await act('Je préfère envoyer une demande').count(), 0);
        await act('Poser la question telle quelle').waitFor();
      },
      'what a requester writes after « Ça marche » is answered': async () => {
        await asUser();
        await ask('Je n’ai plus de réseau');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[0]] })));
        await act('Ça marche').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        await ask('Merci');
        await turn(t => t.raw({ mode: 'chat', message: 'Avec plaisir !', view: null, thread: null }));
        await page.getByText('Avec plaisir !').waitFor();
        assert.ok(await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).isVisible());
        await ask('En fait ça ne marche plus');
        await turn(t => { const view = H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[1]] }); t.resolve(view, { thread: { ...H.answer(t.args, view).thread, root: 'r1' } }); });
        await act('Ça marche').waitFor();
        assert.equal(await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).count(), 0);
        await act('Ça marche').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        await ask('Mon écran est noir');
        await turn(t => t.fail(new Error('panne')));
        await page.getByText('Je n’ai pas pu répondre cette fois.').waitFor();
        assert.equal(await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).count(), 0);
      },
      'the words of an order reach the request of a requester': async () => {
        await asUser();
        const description = page.getByLabel('Description du ticket');
        await ask('Ma messagerie bloque');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[0]] })));
        await act('Ça marche').waitFor();
        await ask('Crée un ticket pour mon écran cassé');
        await turn(t => t.raw({ route: 'glpi' }));
        await description.waitFor();
        assert.match(await description.inputValue(), /Ma messagerie bloque/);
        assert.match(await description.inputValue(), /mon écran cassé/);
        await act('Nouvelle question').click(); await ask('Ma messagerie bloque');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[0]] })));
        await act('Ça marche').waitFor();
        await ask('Crée un ticket');
        await turn(t => t.raw({ route: 'glpi' }));
        await description.waitFor();
        assert.match(await description.inputValue(), /Ma messagerie bloque/);
        assert.doesNotMatch(await description.inputValue(), /Crée un ticket/);
        await act('Nouvelle question').click(); await ask('Bonjour');
        await turn(t => t.raw({ mode: 'chat', message: 'Bonjour ! Que se passe-t-il ?', view: null, thread: null }));
        await page.getByText('Bonjour ! Que se passe-t-il ?').waitFor();
        await ask('Crée un ticket pour mon écran cassé');
        await turn(t => t.raw({ route: 'glpi' }));
        await description.waitFor();
        assert.doesNotMatch(await description.inputValue(), /Bonjour/);
        assert.match(await description.inputValue(), /mon écran cassé/);
        // A problem that is over has no part in the next request, and an order alone tells no problem.
        await act('Nouvelle question').click(); await ask('Ma messagerie bloque');
        await turn(t => t.resolve(H.view({ state: 'help', advice: [], question: '', others: [], gestures: [H.gestures()[0]] })));
        await act('Ça marche').click(); await page.locator('h2').filter({ hasText: 'Très bien. Bonne journée.' }).waitFor();
        await ask('Crée un ticket pour mon écran cassé');
        await turn(t => t.raw({ route: 'glpi' }));
        await description.waitFor();
        assert.doesNotMatch(await description.inputValue(), /Ma messagerie bloque/);
        assert.match(await description.inputValue(), /mon écran cassé/);
        for (const order of ['Crée-moi un ticket', 'Peux-tu m’ouvrir une demande ?']) {
          await act('Nouvelle question').click(); await ask(order);
          await turn(t => t.raw({ route: 'glpi' }));
          await description.waitFor();
          assert.equal(await description.inputValue(), '', order);
        }
      },
      'a request knows its GLPI after a page left during the search': async () => {
        await asUser();
        await ask('Je veux une souris');
        await page.evaluate(() => { H.unmount(); return H.mount(); });
        const read = (await calls('relais.agent.status')).length;
        await page.evaluate(() => { H.replies['relais.ticket.create.prepare'] = args => ({ token: 'apercu-1', title: args.title, description: args.description, expiresAt: new Date(Date.now() + 60000).toISOString() }); });
        await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [] })));
        await page.getByLabel('Description du ticket').waitFor();
        // The page reads which GLPI is open once the answer is there, then draws the form again.
        await page.waitForFunction(count => H.calls('relais.agent.status').length > count, read);
        await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
        await act('Préparer l’aperçu GLPI').click();
        await page.waitForFunction(() => H.calls('relais.ticket.create.prepare').length > 0);
        assert.equal((await calls('relais.ticket.create.prepare')).at(-1).installation, 'https://glpi.example');
        // What GLPI prepared goes with the request that is left.
        await act('Annuler l’aperçu').waitFor();
        await act('Nouvelle question').click();
        await page.waitForFunction(() => H.calls('relais.ticket.create.cancel').some(call => call.token === 'apercu-1'));
      },
      'the request typed by one account is never shown to the next one': async () => {
        await asUser();
        const description = page.getByLabel('Description du ticket'), account = await page.evaluate(() => H.state.session.account);
        try {
          await act('Je préfère envoyer une demande').click();
          await description.fill('Mon dossier personnel');
          await page.evaluate(() => { H.state.session = { ...H.state.session, account: 'autre' }; H.emit('session.changed', H.state.session); });
          await page.waitForFunction(() => ![...document.querySelectorAll('input, textarea')].some(node => node.value.includes('Mon dossier personnel')));
          await act('Je préfère envoyer une demande').click();
          await description.waitFor();
          assert.equal(await description.inputValue(), '');
        } finally { await page.evaluate(value => { H.state.session = { ...H.state.session, account: value }; }, account); }
      },
      'a word to the memory keeps the answer, the chosen gesture and the original question': async () => {
        await ask('La messagerie redemande le mot de passe');
        await turn(t => t.resolve(H.view({ work: { ...H.view().work, unreachable: true } })));
        await page.locator('.as-gesture.is-folded button').click();
        await ask('Retiens que je suis au bureau 4');
        await turn(t => t.raw({ mode: 'memory', message: 'À confirmer avant d’être retenu.', memoryCard: { action: 'keep', text: 'Je suis au bureau 4', kind: 'consigne', token: 'essai' } }));
        await act('Retenir').waitFor();
        assert.equal(await page.locator('.as-gesture.is-open').getAttribute('data-gesture'), 'g2');
        assert.deepEqual(await told(), []);
        await act('Copier').click();
        const copied = (await calls('app.copy')).at(-1).text;
        assert.match(copied, /Recréer le profil/); assert.doesNotMatch(copied, /bureau 4/);
        await act('Ne pas retenir').click(); await page.getByText('Non retenu.').waitFor();
        await page.locator('.as-gesture.is-folded button').click();
        assert.equal(await act('Retenir').count(), 0, 'a redraw keeps the receipt');
        await act('Vérifier de nouveau').click(); await asks(3);
        assert.equal((await last()).question, 'La messagerie redemande le mot de passe');
        assert.deepEqual((await last()).thread, (await calls('assistant.ask'))[0].thread);
      },
      'a requester can address the memory without losing the advice or changing a request': async () => {
        await asUser();
        await ask('Mon écran est noir');
        await turn(t => t.resolve(H.view({ state: 'help', gestures: [], advice: ['Vérifiez le câble.'], others: [], question: '' })));
        await ask('Retiens que je suis au bureau 4');
        await turn(t => t.raw({ mode: 'memory', message: 'À confirmer avant d’être retenu.', memoryCard: { action: 'keep', text: 'Je suis au bureau 4', kind: 'consigne', token: 'essai' } }));
        await act('Poser la question telle quelle').waitFor();
        assert.ok(await act('Ça marche').isVisible());
        await act('Je préfère envoyer une demande').click();
        const description = await page.getByLabel('Description du ticket').inputValue();
        assert.match(description, /Mon écran est noir/); assert.doesNotMatch(description, /bureau 4/);
        await act('Revenir').click(); await act('Poser la question telle quelle').click(); await asks(3);
        assert.equal((await last()).question, 'Retiens que je suis au bureau 4');
        assert.equal((await last()).plain, true);
      },
      'a word to the memory is no title, and can be asked as it is': async () => {
        await asUser();
        const card = () => turn(t => t.raw({ mode: 'memory', message: 'À confirmer avant d’être retenu.', memoryCard: { action: 'none' }, view: null, thread: null }));
        await ask('Retiens que je suis au bureau 4');
        await card();
        await act('Poser la question telle quelle').click();
        await asks(2);
        assert.equal((await last()).plain, true);
        await card();
        await act('Poser la question telle quelle').waitFor();
        await ask('Mon écran est noir');
        await turn(t => t.resolve(H.view({ state: 'nothing', gestures: [], advice: [], question: '', others: [] })));
        await page.getByLabel('Titre du ticket').waitFor();
        assert.equal(await page.getByLabel('Titre du ticket').inputValue(), 'Mon écran est noir');
      },
      'a verified follow-up is not prepared twice for the same ticket': async () => {
        await page.evaluate(() => {
          H.saved = { prepare: H.replies['library.relais.action.prepare'], confirm: H.replies['workplace.actions.confirm'] };
          H.confirmState = 'verified';
          H.replies['library.relais.action.prepare'] = args => ({ state: 'preview', ticketKey: 'cle', ticketId: '91010', message: '', preview: { token: 'jeton-' + H.calls('library.relais.action.prepare').length, text: args.question, expiresAt: new Date(Date.now() + 60000).toISOString() } });
          H.replies['workplace.actions.confirm'] = () => ({ state: H.confirmState, message: 'Résultat : ' + H.confirmState });
          return H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } });
        });
        try {
          await page.waitForFunction(() => H.calls('relais.warm').length > 0);
          await act('Enquêter sur ce ticket').click(); await asks(1); await turn(t => t.resolve()); await act('Préparer un suivi').waitFor();
          await act('Préparer un suivi').click();
          const sheet = page.getByRole('dialog', { name: 'Relire le suivi' }), field = sheet.getByLabel('Texte à relire');
          await field.fill('Suivi vérifié');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).click();
          await sheet.getByText('Résultat : verified').waitFor();
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await sheet.getByText('Déjà ajouté au ticket #91010. Changez le texte pour en ajouter un autre.').waitFor();
          assert.equal((await calls('library.relais.action.prepare')).length, 1);
          await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
          await act('Préparer un suivi').click();
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await sheet.getByText('Déjà ajouté au ticket #91010. Changez le texte pour en ajouter un autre.').waitFor();
          assert.equal((await calls('library.relais.action.prepare')).length, 1);
          await field.fill('Suivi modifié');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).waitFor();
          assert.equal((await calls('library.relais.action.prepare')).length, 2);
          for (const state of ['unknown', 'notSent']) {
            await page.evaluate(value => { H.confirmState = value; }, state);
            await field.fill('Suivi ' + state);
            await act('Préparer l’ajout au ticket #91010', sheet).click();
            await act('Confirmer dans GLPI', sheet).click();
            await sheet.getByText('Résultat : ' + state).waitFor();
            const sent = (await calls('library.relais.action.prepare')).length;
            await act('Préparer l’ajout au ticket #91010', sheet).click();
            await act('Confirmer dans GLPI', sheet).waitFor();
            assert.equal((await calls('library.relais.action.prepare')).length, sent + 1, state + ' does not block');
          }
          await page.keyboard.press('Escape');
        } finally {
          await page.evaluate(() => {
            for (const [key, op] of [['prepare', 'library.relais.action.prepare'], ['confirm', 'workplace.actions.confirm']]) {
              if (H.saved?.[key]) H.replies[op] = H.saved[key]; else delete H.replies[op];
            }
            delete H.saved; delete H.confirmState;
          });
        }
      },
      'a write confirmed after its window was closed is always told': async () => {
        await page.evaluate(() => {
          H.saved = { prepare: H.replies['library.relais.action.prepare'], confirm: H.replies['workplace.actions.confirm'] };
          H.replies['library.relais.action.prepare'] = args => ({ state: 'preview', ticketKey: 'cle', ticketId: '91010', message: '', preview: { token: 'jeton-' + H.calls('library.relais.action.prepare').length, text: args.question, expiresAt: new Date(Date.now() + 60000).toISOString() } });
          H.replies['workplace.actions.confirm'] = () => new Promise(resolve => { H.finishConfirm = resolve; });
        });
        try {
          await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
          await page.waitForFunction(() => H.calls('relais.warm').length > 0);
          await act('Enquêter sur ce ticket').click(); await asks(1); await turn(t => t.resolve()); await act('Préparer un suivi').waitFor();
          // Closing the dialog before the confirmation finishes.
          await act('Préparer un suivi').click();
          const sheet = page.getByRole('dialog', { name: 'Relire le suivi' }), field = sheet.getByLabel('Texte à relire');
          await field.fill('Suivi fermé');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).click();
          await page.waitForFunction(() => typeof H.finishConfirm === 'function');
          await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
          await page.evaluate(() => H.finishConfirm({ state: 'verified', message: 'Suivi relu après fermeture.' }));
          await page.locator('.as-notice').filter({ hasText: 'Suivi relu après fermeture.' }).waitFor();
          // Leaving and returning before the confirmation finishes.
          await page.evaluate(() => { H.finishConfirm = null; });
          await act('Préparer un suivi').click();
          await field.fill('Suivi quitté');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).click();
          await page.waitForFunction(() => typeof H.finishConfirm === 'function');
          await page.evaluate(() => { H.unmount(); return H.mount(); });
          await page.evaluate(() => H.finishConfirm({ state: 'verified', message: 'Suivi relu après retour.' }));
          await page.locator('.as-notice').filter({ hasText: 'Suivi relu après retour.' }).waitFor();
          // A question sent without waiting: the result stands over the page, and the answer does not hide it.
          await page.evaluate(() => { H.finishConfirm = null; });
          await act('Préparer un suivi').click();
          await field.fill('Suivi pressé');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).click();
          await page.waitForFunction(() => typeof H.finishConfirm === 'function');
          await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
          await ask('Au bureau 4');
          await page.evaluate(() => H.finishConfirm({ state: 'unknown', message: 'À vérifier dans GLPI.' }));
          await page.waitForFunction(() => H.toasts.length === 1);
          assert.deepEqual(await page.evaluate(() => H.toasts), [['Ticket #91010 : À vérifier dans GLPI.', 'warning']]);
          await turn(t => t.resolve()); await act('Préparer un suivi').waitFor();
          // Another conversation is not told about it in its own text.
          await page.evaluate(() => { H.finishConfirm = null; });
          await act('Préparer un suivi').click();
          await field.fill('Suivi abandonné');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).click();
          await page.waitForFunction(() => typeof H.finishConfirm === 'function');
          await sheet.locator('.modal-actions').getByRole('button', { name: 'Fermer' }).click();
          await act('Nouvelle question').click();
          await title.filter({ hasText: 'Que cherchez-vous ?' }).waitFor();
          await page.evaluate(() => H.finishConfirm({ state: 'verified', message: 'Ancien suivi.' }));
          await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
          assert.equal(await page.getByText('Ancien suivi.').count(), 0);
          assert.deepEqual(await page.evaluate(() => H.toasts.at(-1)), ['Ticket #91010 : Ancien suivi.', 'success']);
        } finally {
          await page.evaluate(() => {
            for (const [key, op] of [['prepare', 'library.relais.action.prepare'], ['confirm', 'workplace.actions.confirm']]) {
              if (H.saved?.[key]) H.replies[op] = H.saved[key]; else delete H.replies[op];
            }
            delete H.saved; delete H.finishConfirm;
          });
        }
      },
      'file, historical and test sessions do not offer direct GLPI writing': async () => {
        const session = await page.evaluate(() => structuredClone(H.state.session));
        try {
          for (const flag of ['fileSource', 'historical', 'testMode']) {
            const warmed = await page.evaluate(() => H.calls('relais.warm').length);
            const asked = await page.evaluate(() => H.asked.length);
            await page.evaluate(([base, key]) => {
              H.state.session = { ...structuredClone(base), [key]: true };
              return H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } });
            }, [session, flag]);
            await page.waitForFunction(count => H.calls('relais.warm').length > count, warmed);
            await act('Enquêter sur ce ticket').click(); await asks(asked + 1); await turn(t => t.resolve()); await act('Préparer un suivi').waitFor();
            await act('Préparer un suivi').click();
            const sheet = page.getByRole('dialog', { name: 'Relire le suivi' });
            assert.equal(await sheet.getByRole('button', { name: 'Préparer l’ajout au ticket #91010' }).count(), 0, flag);
            await sheet.getByText('Copiez ce texte dans le ticket concerné.').waitFor();
            await page.keyboard.press('Escape');
            await act('Nouvelle question').click();
          }
        } finally {
          await page.evaluate(base => { H.state.session = base; }, session);
        }
      },
      'changing session closes an open sheet window': async () => {
        const session = await page.evaluate(() => structuredClone(H.state.session));
        try {
          await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
          await page.waitForFunction(() => H.calls('relais.warm').length > 0);
          await act('Enquêter sur ce ticket').click(); await asks(1); await turn(t => t.resolve()); await act('Préparer un suivi').waitFor();
          await act('Préparer un suivi').click();
          const sheet = page.getByRole('dialog', { name: 'Relire le suivi' });
          await sheet.waitFor();
          await page.evaluate(() => { H.state.session = { ...H.state.session, profile: { ...H.state.session.profile, assigned: 'autre' } }; H.emit('session.changed', H.state.session); });
          await page.waitForFunction(() => !document.querySelector('dialog[open]'));
          assert.equal(await sheet.count(), 0);
          await page.getByText('La session a changé').waitFor();
        } finally {
          await page.evaluate(base => { H.state.session = base; }, session);
        }
      },
      'sending waits for a pasted picture and a new question drops it': async () => {
        await page.evaluate(() => {
          H.saved = { picture: H.replies['assistant.picture.read'] };
          H.replies['assistant.picture.read'] = () => new Promise(resolve => { H.read = text => resolve({ text }); });
        });
        try {
          const box = page.locator('.as-write textarea'), note = page.locator('.as-hint.is-note');
          await box.fill('Depuis ce matin');
          assert.equal(await paste([[420, 130]]), true);
          await page.waitForFunction(() => H.calls('assistant.picture.read').length === 1);
          assert.equal(await note.innerText(), 'Je lis le texte de l’image sur ce poste…');
          await box.press('Enter');
          await act('Envoyer').click();
          assert.equal(await page.evaluate(() => H.asked.length), 0);
          assert.equal(await box.inputValue(), 'Depuis ce matin');
          assert.equal(await note.innerText(), 'Je lis le texte de l’image sur ce poste…');
          await page.evaluate(() => H.read('Erreur 5'));
          await note.getByText('Relisez-le').waitFor();
          await box.press('Enter');
          await asks(1);
          assert.equal((await last()).question, 'Depuis ce matin\nErreur 5');
          await turn(t => t.resolve());
          await act('Nouvelle question').waitFor();
          // « Nouvelle question » while reading drops the late result without blocking the next capture.
          await box.fill('Avant');
          await paste([[420, 130]]);
          await page.waitForFunction(() => H.calls('assistant.picture.read').length === 2);
          await act('Nouvelle question').click();
          await title.filter({ hasText: 'Que cherchez-vous ?' }).waitFor();
          assert.equal(await note.isVisible(), false);
          await page.evaluate(() => H.read('Trop tard'));
          await paste([[420, 130]]);
          await page.waitForFunction(() => H.calls('assistant.picture.read').length === 3);
          await page.evaluate(() => H.read('Nouveau texte'));
          await note.getByText('Relisez-le').waitFor();
          assert.equal(await box.inputValue(), 'Avant\nNouveau texte');
          assert.doesNotMatch(await box.inputValue(), /Trop tard/);
          await box.press('Enter');
          await asks(2);
          assert.equal((await last()).question, 'Avant\nNouveau texte');
          await turn(t => t.resolve()); await act('Nouvelle question').waitFor();
          await paste([[420, 130]]);
          await page.waitForFunction(() => H.calls('assistant.picture.read').length === 4);
          await page.evaluate(() => { H.kept = H.state.session; H.state.session = { ...H.state.session, account: 'autre' }; H.emit('session.changed', H.state.session); });
          await page.getByText('La session a changé').waitFor();
          await page.evaluate(() => H.read('Lu pour un autre'));
          await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
          assert.equal(await box.inputValue(), '', 'what was read for the former session does not arrive in this one');
          await box.fill('À moi'); await box.press('Enter'); await asks(3);
          await page.evaluate(() => { H.state.session = H.kept; delete H.kept; });
        } finally {
          await page.evaluate(() => {
            if (H.saved?.picture) H.replies['assistant.picture.read'] = H.saved.picture; else delete H.replies['assistant.picture.read'];
            delete H.saved; delete H.read;
          });
        }
      },
      'a later answer hides the settled banner and shows advice unless the worked gesture is back': async () => {
        await ask('La messagerie redemande le mot de passe');
        await turn(t => t.resolve());
        await act('A réglé').click();
        await page.getByText('Réglé. Le texte du suivi est prêt à relire.').waitFor();
        assert.equal(await page.getByText('Conseil général, à vérifier').count(), 0);
        // Same problem (root r1), without the gesture that worked (g1).
        await ask('Toujours pareil');
        await turn(t => t.resolve(H.view({ gestures: [H.gestures()[1]] })));
        await page.getByText('Conseil général, à vérifier').waitFor();
        assert.equal(await page.getByText('Réglé. Le texte du suivi est prêt à relire.').count(), 0);
        assert.equal(await page.getByText('Réglé. Le suivi et la solution sont prêts à relire.').count(), 0);
        assert.match(await page.locator('.as-side .as-notebook').innerText(), /A réglé/);
        assert.ok(await act('Préparer un suivi').isVisible());
        assert.ok(await act('Message au demandeur').isVisible());
        // Same problem again, with the gesture that worked back in the answer.
        await ask('Et si on vérifie ?');
        await turn(t => t.resolve(H.view()));
        await page.getByText('Réglé. Le texte du suivi est prêt à relire.').waitFor();
        assert.equal(await page.getByText('Conseil général, à vérifier').count(), 0);
      },
      'dropping the ticket also removes it from the conversation thread without mutating it': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
        await page.waitForFunction(() => H.calls('relais.warm').length > 0);
        await act('Enquêter sur ce ticket').click(); await asks(1);
        await turn(t => t.resolve(H.view(), { thread: { ...H.answer(t.args).thread, problem: { ...H.answer(t.args).thread.problem, ticket: '91010' } } }));
        await act('Préparer un suivi').waitFor();
        // Keep a stopped follow-up so talk.asked.thread exists and carries the ticket too.
        await ask('Au bureau 4');
        assert.ok(await act('Ne plus partir de ce ticket').isDisabled(), 'the answer on its way would bring the ticket back');
        await act('Arrêter').click();
        await act('Reprendre').waitFor();
        const talked = await page.evaluate(async () => { const { talk } = await import('/js/pages/assistant/question.js'); H.keptThread = talk.thread; H.keptAskedThread = talk.asked.thread; return [talk.thread.problem.ticket, talk.asked.thread.problem.ticket]; });
        assert.deepEqual(talked, ['91010', '91010']);
        await act('Ne plus partir de ce ticket').click();
        assert.equal(await page.locator('.as-chip').isVisible(), false);
        const afterDrop = await page.evaluate(async () => {
          const { talk } = await import('/js/pages/assistant/question.js');
          const result = { threadTicket: talk.thread.problem.ticket, askedTicket: talk.asked.thread.problem.ticket, keptThreadTicket: H.keptThread.problem.ticket, keptAskedTicket: H.keptAskedThread.problem.ticket, sameThread: talk.thread === H.keptThread, sameAskedThread: talk.asked.thread === H.keptAskedThread };
          delete H.keptThread; delete H.keptAskedThread;
          return result;
        });
        assert.deepEqual(afterDrop, { threadTicket: '', askedTicket: '', keptThreadTicket: '91010', keptAskedTicket: '91010', sameThread: false, sameAskedThread: false });
        await ask('Depuis lundi');
        assert.equal((await last()).ticket, undefined);
        assert.equal((await last()).thread.problem.ticket, '');
      },
      'a ticket with the same number on another GLPI starts a new conversation': async () => {
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://un.example/front/ticket.form.php?id=91010' } }));
        await act('Enquêter sur ce ticket').click(); await asks(1); await turn(t => t.resolve()); await act('Copier').waitFor();
        // Same number, unknown address: the conversation stays.
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: '' } }));
        await act('Copier').waitFor();
        assert.equal(await title.innerText(), 'Badge refusé');
        // Same number, same server: the conversation stays.
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://un.example/front/ticket.form.php?id=91010' } }));
        await act('Copier').waitFor();
        assert.equal(await title.innerText(), 'Badge refusé');
        // Same number, another server: a new conversation starts.
        await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Imprimante', url: 'https://deux.example/front/ticket.form.php?id=91010' } }));
        await act('Enquêter sur ce ticket').waitFor();
        assert.equal(await title.innerText(), 'Imprimante');
        assert.equal(await act('Copier').count(), 0);
        // Existing ticket without address: same number with an address keeps the conversation.
        await page.evaluate(() => H.mount({ ticket: { id: '91011', title: 'Sans adresse', url: '' } }));
        await act('Enquêter sur ce ticket').click(); await asks(2); await turn(t => t.resolve()); await act('Copier').waitFor();
        await page.evaluate(() => H.mount({ ticket: { id: '91011', title: 'Avec adresse', url: 'https://deux.example/front/ticket.form.php?id=91011' } }));
        await act('Copier').waitFor();
        assert.equal(await title.innerText(), 'Sans adresse');
      },
      'mounting during a search keeps the installation of the search': async () => {
        await page.evaluate(() => {
          H.saved = { status: H.replies['relais.agent.status'], prepare: H.replies['library.relais.action.prepare'] };
          H.replies['library.relais.action.prepare'] = args => ({ state: 'preview', ticketKey: 'cle', ticketId: '91010', message: '', preview: { token: 'essai', text: args.question, expiresAt: new Date(Date.now() + 60000).toISOString() } });
        });
        try {
          await page.evaluate(() => H.mount({ ticket: { id: '91010', title: 'Badge refusé', url: 'https://glpi.example/front/ticket.form.php?id=91010' } }));
          await page.waitForFunction(() => H.calls('relais.warm').length > 0);
          await act('Enquêter sur ce ticket').click(); await asks(1);
          // Keep the status call pending so env.installation can only come from talk.installation.
          await page.evaluate(() => {
            H.replies['relais.agent.status'] = () => new Promise(resolve => { H.releaseAgent = () => resolve(H.agent); });
            H.unmount();
            return H.mount();
          });
          await turn(t => t.resolve());
          await act('Préparer un suivi').waitFor();
          await act('Préparer un suivi').click();
          const sheet = page.getByRole('dialog', { name: 'Relire le suivi' });
          await sheet.getByLabel('Texte à relire').fill('Suivi vérifié');
          await act('Préparer l’ajout au ticket #91010', sheet).click();
          await act('Confirmer dans GLPI', sheet).waitFor();
          assert.equal((await calls('library.relais.action.prepare')).at(-1).installation, 'https://glpi.example');
          await page.keyboard.press('Escape');
        } finally {
          await page.evaluate(() => {
            H.releaseAgent?.();
            for (const [key, op] of [['status', 'relais.agent.status'], ['prepare', 'library.relais.action.prepare']]) {
              if (H.saved?.[key]) H.replies[op] = H.saved[key]; else delete H.replies[op];
            }
            delete H.saved; delete H.releaseAgent;
          });
        }
      }
    };
    const asUser = () => page.evaluate(() => { H.unmount(); H.state.session = { ...H.state.session, profile: { active: 'user', assigned: 'user', choices: [] } }; return H.mount(); });
    // A capture as the clipboard gives it: a file, and the text that may come with it. No size, no picture: the file is damaged.
    const paste = (pictures, text = '', where = '.as-write textarea') => page.evaluate(async ([list, words, target]) => {
      const data = new DataTransfer();
      for (const [width, height] of list) {
        const canvas = Object.assign(document.createElement('canvas'), { width, height }); canvas.getContext('2d').fillRect(2, 2, 10, 10);
        data.items.add(new File([await new Promise(done => canvas.toBlob(done)) || 'rien'], 'image.png', { type: 'image/png' }));
      }
      if (words) data.setData('text/plain', words);
      const event = new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true });
      document.querySelector(target).dispatchEvent(event);
      return event.defaultPrevented;
    }, [pictures, text, where]);
    cases['opencode-draft'] = async () => {
      await page.evaluate(async () => { H.agent.openCodeReady = true; await H.mount(); });
      const open = async () => {
        await act('Autres outils de l’assistant').click();
        await page.getByRole('menuitem', { name: 'Enquête avec OpenCode' }).click();
      };
      const editor = page.getByRole('dialog', { name: 'Enquête avec OpenCode' });
      await input.fill('Mon scanner est bloqué');
      await open();
      assert.equal(await editor.getByRole('textbox').inputValue(), 'Mon scanner est bloqué');
      await act('Annuler', editor).click();
      assert.equal(await page.evaluate(() => H.navigations.length), 0);
      await open();
      await editor.getByRole('textbox').fill('Rechercher les suivis du ticket #713');
      await act('Envoyer à l’atelier', editor).click();
      assert.deepEqual(await page.evaluate(() => H.navigations), [{ to: 'relais', params: { question: 'Rechercher les suivis du ticket #713' } }]);
      assert.equal((await calls('host.assist')).length, 0);
      await asUser();
      await act('Autres outils de l’assistant').click();
      assert.equal(await page.getByRole('menuitem', { name: 'Enquête avec OpenCode' }).count(), 0);
    };
    cases['desktop-confirmation'] = async () => {
      await page.evaluate(async () => {
        H.agent.desktopAssistance = true;
        H.replies['host.assist'] = () => ({ executed: false, message: 'Annulé par la personne.' });
        await H.mount();
      });
      await input.fill('Ouvre les paramètres du son');
      await input.press('Enter');
      const modal = page.getByRole('dialog', { name: 'Ce poste Windows' });
      await modal.waitFor();
      assert.equal((await calls('host.assist')).length, 0);
      assert.equal((await calls('assistant.ask')).length, 0);
      await act('Son', modal).click();
      await modal.getByText('Annulé par la personne.').waitFor();
      assert.deepEqual(await calls('host.assist'), [{ task: 'sound' }]);
      await act('Annuler', modal).click();
      await act('Autres outils de l’assistant').click();
      await page.getByRole('menuitem', { name: 'Ce poste Windows' }).click();
      await modal.waitFor();
      assert.equal(await modal.getByRole('button', { name: 'Diagnostic du poste' }).count(), 1);
      await page.keyboard.press('Escape');
      assert.equal((await calls('host.assist')).length, 1);
      await ask('Le ticket dit « ouvre les paramètres du son ». Que signifie cette demande ?');
      await turn(t => t.resolve(H.view()));
      assert.equal((await calls('host.assist')).length, 1);
    };
    const only = process.argv[2] === '--case' ? process.argv[3] : '', failures = [];
    page.setDefaultTimeout(2500);
    for (const [name, run] of Object.entries(cases)) {
      if (only && !name.includes(only)) continue;
      await load();
      await page.evaluate(() => { localStorage.clear(); return H.mount(); });
      try { await run(); } catch (error) { failures.push(name + '\n    ' + String(error.message).split('\n').slice(0, 6).join('\n    ')); }
    }
    assert.equal(failures.length, 0, failures.join('\n'));
    assert.deepEqual(errors, []);
    console.log('assistant-page-ui: OK');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
