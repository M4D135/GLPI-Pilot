'use strict';
module.exports = async ({ check, steps, assert }) => {
 const search = page => page.getByLabel('Recherche du relevé', { exact: true });
 const refresh = page => page.locator('.page-heading button[aria-label=Actualiser]').click();
 const narrow = async page => {
  await steps.list(page); await search(page).fill('Téléphone');
  await page.waitForFunction(() => document.querySelector('.tickets-record-grid').dataset.total === '48');
  await page.locator('.tickets-list-column-heading button').click();
  await page.waitForFunction(() => host.ops('records.list').at(-1).args.transform.sorts.length === 1);
  await page.getByLabel('Sélectionner la ligne 6', { exact: true }).check(); // row 6 is ticket 48305
 };
 const kept = async (page, line) => {
  assert.equal(await search(page).inputValue(), 'Téléphone'); assert.equal(await page.locator('.tickets-record-grid').getAttribute('data-total'), '48');
  assert.deepEqual(await page.locator('.tickets-record-grid tbody input:checked').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label'))), ['Sélectionner la ligne ' + line]);
  assert.match(await page.locator('tbody tr', { has: page.locator('input:checked') }).innerText(), /#48305/);
  assert.equal(await page.evaluate(() => host.ops('records.list').at(-1).args.transform.sorts.length), 1);
 };
 await check('« Actualiser » redraws the list without collecting and keeps search, sort and selection', async page => {
  await narrow(page); const before = await page.evaluate(() => host.ops('records.list').length);
  await refresh(page); await page.waitForFunction(count => host.ops('records.list').length > count, before);
  await page.waitForFunction(() => !document.querySelector('.page-heading button[aria-label=Actualiser]').disabled);
  assert.equal(await page.evaluate(() => host.ops('collect.run').length), 0); await kept(page, 6);
 });
 await check('« Vérifier GLPI maintenant » collects; search, sort and selection follow the tickets', async page => {
  await narrow(page); await page.getByRole('button', { name: 'Vérifier GLPI maintenant', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('terminée') && host.ops('records.list').at(-1).args.revision === 8 && host.ops('records.list').at(-1).args.search);
  await page.waitForFunction(() => document.querySelector('.tickets-record-grid tbody input:checked')); await kept(page, 7);
 });
 await check('A collection that ends while a ticket is read keeps the ticket, its note and its place', async page => {
  await steps.list(page); await steps.open(page, 48305); await page.locator('.work-ticket-heading h2').waitFor();
  await steps.notes(page).fill('Phrase en cours'); await steps.notes(page).evaluate(node => { window.editor = node; });
  await page.evaluate(() => host.collect()); await refresh(page);
  await page.waitForFunction(() => document.querySelector('.tickets-path .badge')?.textContent === '7 / 241');
  assert.match((await steps.shown(page))[0], /^#48305 /);
  assert.ok(await page.evaluate(() => window.editor.isConnected && window.editor.value === 'Phrase en cours'));
  assert.match(await page.locator('.tickets-source-facts').innerText(), /Nouveau|En cours|En attente/);
 });
 await check('A search survives a collection made while another page was open', async page => {
  await narrow(page); await page.evaluate(() => host.emit('app.navigate', { page: 'quality' }));
  await page.waitForFunction(() => !document.querySelector('.tickets-workspace')); await page.evaluate(() => { host.unexpected.length = 0; host.collect(); });
  await steps.list(page); await kept(page, 7);
 });
};
