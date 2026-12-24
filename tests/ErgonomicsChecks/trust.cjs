'use strict';
// What the person must know before a message leaves, and before a program is installed.
module.exports = async ({ page, reset, ok, capture }) => {
  await page.setViewportSize({ width: 1280, height: 800 }); await reset();
  await page.evaluate(async () => {
    const { renderActions } = await window.importProduction('/web/js/pages/workplace-actions.js');
    const ticket = { personal: { key: 'a'.repeat(64), id: '42', url: 'https://glpi.example/front/ticket.form.php?id=42', followupDraft: 'Texte d’essai' }, canRead: true };
    const candidate = { key: 'followup-1', kind: 'followup', name: 'Suivi reconnu', choices: [], otherFields: 'is_private : (non coché)' };
    window.audience = 'Visible par le demandeur'; window.confirmed = 0;
    const api = { call: async (op, args) => {
      if (op === 'workplace.actions.get') return { canWrite: true, adapters: [], receipts: [], candidates: [candidate] };
      if (op === 'workplace.actions.preview') return { token: 't' + Math.random(), ticket: { id: '42', url: ticket.personal.url }, operation: 'Ajouter un suivi GLPI', audience, effect: 'GLPI peut envoyer un courriel au demandeur.', before: '(vide)',
        after: args.value, otherFields: candidate.otherFields, expiresAt: new Date(Date.now() + 120000).toISOString() };
      if (op === 'workplace.actions.confirm') confirmed++;
      return {};
    } };
    await renderActions({ root: document.querySelector('#root'), signal: controller.signal, state: { session: {}, capabilities: [] }, api, navigate() {}, notify() {} }, document.querySelector('#root'), ticket, async () => {});
  });
  const preview = page.getByRole('dialog', { name: 'Relire l’action GLPI', exact: true });
  for (const said of ['Visible par le demandeur', 'Privé : le demandeur ne verra pas ce message']) {
    await page.evaluate(value => { window.audience = value; }, said);
    await page.getByRole('button', { name: 'Prévisualiser l’action…', exact: true }).click();
    ok((await preview.locator('.work-write-plan').innerText()).trim().startsWith(said) && await page.evaluate(() => confirmed) === 0, `The preview first says who will read the message: ${said}`);
    ok((await preview.locator('.notice').first().innerText()).includes('GLPI peut envoyer un courriel'), 'The preview says that GLPI may write to people');
    await capture(said.startsWith('Privé') ? 'audience-private' : 'audience-requester');
    await page.keyboard.press('Escape'); await preview.waitFor({ state: 'detached' });
  }

  await reset();
  await page.evaluate(async () => {
    const { renderUpdates } = await window.importProduction('/web/js/pages/terrain-update.js');
    window.installs = [];
    const prepared = { token: 'pack', version: '9.9.9', edition: 'PROD', commit: 'c'.repeat(40), archiveSha256: 'a'.repeat(64), files: 3, isRollback: false, originProven: false, signature: { description: 'Programme non signé.' }, backup: 'C:\\Essai' };
    const state = { version: '6.0.0', installRoot: 'C:\\Essai', policy: { requireSignature: false, trustedPublisherSha256: '' }, sharedFolder: '', windows: true, prepared };
    window.showUpdate = async (originProven, more = {}) => {
      document.querySelector('#root').replaceChildren(); Object.assign(prepared, { originProven }, more);
      await renderUpdates({ root: document.querySelector('#root'), signal: controller.signal, state: { session: {} }, navigate() {}, notify() {},
        api: { on: () => () => {}, call: async (op, args) => { if (op === 'update.install') { installs.push(args); return { closing: true }; } return structuredClone(state); } } });
    };
    await showUpdate(false);
  });
  const install = page.getByRole('button', { name: 'Fermer GLPI Pilot et installer cette version', exact: true });
  ok((await page.locator('#root').innerText()).includes('Origine non prouvée.') && !(await page.locator('#root').innerText()).includes('Pack vérifié'), 'A pack from the share is never called verified');
  await capture('update-origin');
  await install.click();
  const origin = page.getByRole('dialog', { name: 'Origine non prouvée', exact: true });
  ok((await origin.innerText()).includes('a'.repeat(64)) && await page.evaluate(() => installs.length) === 0, 'The person gets the checksum to compare before any installation');
  await origin.getByRole('button', { name: 'Je l’ai comparée, continuer', exact: true }).click();
  const replace = page.getByRole('dialog', { name: 'Installer cette version', exact: true });
  ok((await replace.innerText()).includes('les plus anciennes seront effacées'), 'The confirmation says that the older backups leave');
  await replace.getByRole('button', { name: 'Fermer et installer', exact: true }).click();
  await page.waitForFunction(() => installs.length === 1);
  ok(await page.evaluate(() => installs[0].unprovenOrigin === true), 'The origin has its own confirmation');
  await page.evaluate(() => showUpdate(true)); await install.click();
  ok(await origin.count() === 0 && !(await page.locator('#root').innerText()).includes('Origine non prouvée'), 'A pack whose checksum was typed asks nothing more about its origin');
  await page.keyboard.press('Escape');
  await page.evaluate(() => showUpdate(true, { files: 1216, reused: 989, preservedModels: ['Modèle du poste'], impact: { backupBytes: 4e9, incomingBytes: 4e9, helperBytes: 1e8,
    volumes: [], changedComponents: ['Programme'], added: 1, changed: 4, removed: 2, unchanged: 1209, unknown: 2, unknownSample: ['wad/sites.csv', 'wad/notes.txt'], rollbackVersion: '6.0.0' } }));
  const review = await page.locator('#root').innerText();
  ok(review.includes('1216, dont 989 repris du programme installé') && review.includes('inconnus de la version installée · 2 : wad/sites.csv, wad/notes.txt') && review.includes('Modèle du poste')
    && review.includes('jusqu’à la mise à jour suivante') && review.includes('Une fois la version 9.9.9 ouverte, les sauvegardes plus anciennes de cette installation sont effacées.'),
    'A patch says what it takes from the installed program, what the new version leaves out, which models stay and which backups leave');
  await capture('update-patch');
};
