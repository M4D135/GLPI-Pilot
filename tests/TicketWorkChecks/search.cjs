'use strict';
module.exports = async ({ check, steps, assert }) => {
 const search = page => page.getByLabel('Recherche du relevé', { exact: true });
 for (const typed of ['48391', '#48 391', 'n° 48391'])
  await check(`« ${typed} » typed in the search opens ticket 48391`, async page => {
   await steps.list(page); await search(page).fill(typed);
   await page.getByRole('button', { name: 'Ouvrir le ticket 48391', exact: true }).waitFor(); await search(page).press('Enter');
   await page.locator('.work-ticket-heading h2').waitFor(); assert.match((await steps.shown(page))[0], /^#48391 /);
   assert.equal(await page.evaluate(() => host.ops('workplace.ticket.open').at(-1).args.ticketId), '48391');
  });
 await check('A number absent from the list opens the ticket and says it is not listed', async page => {
  await steps.list(page); await search(page).fill('51234');
  await page.getByRole('button', { name: 'Ouvrir le ticket 51234', exact: true }).click(); await page.locator('.work-ticket-heading h2').waitFor();
  assert.match((await steps.shown(page))[0], /^#51234 /); assert.match(await page.locator('.work-ticket-reader').innerText(), /n’est pas dans la liste affichée/);
 });
 await check('Words are not mistaken for a number', async page => {
  await steps.list(page); await search(page).fill('écran 48');
  await page.waitForFunction(() => host.ops('records.list').at(-1).args.search === 'écran 48');
  assert.equal(await page.locator('.tickets-open-number button').count(), 0);
  await search(page).press('Enter'); await page.waitForTimeout(100); assert.equal(await page.evaluate(() => host.ops('workplace.ticket.open').length), 0);
 });
 await check('Ctrl K opens a ticket by its number, however it is written', async page => {
  await steps.list(page); await page.keyboard.press('Control+k');
  await page.getByRole('combobox', { name: 'Rechercher une commande ou un ticket', exact: true }).fill('#48 391');
  await page.locator('[data-command-id="open:48391"]').waitFor(); await page.waitForFunction(() => host.ops('library.search').length > 0);
  assert.equal(await page.evaluate(() => host.ops('library.search').at(-1).args.text), '48391');
  await page.keyboard.press('Enter'); await page.locator('.work-ticket-heading h2').waitFor(); assert.match((await steps.shown(page))[0], /^#48391 /);
 });
 await check('A click on a column title sorts dates as dates and keeps the selected tickets', async page => {
  await steps.list(page); await page.getByLabel('Sélectionner la ligne 3', { exact: true }).check();
  await page.getByRole('button', { name: 'Outils du tableau', exact: true }).click(); await page.getByRole('button', { name: 'Vue des colonnes', exact: true }).click();
  await page.locator('.record-column-heading button', { hasText: 'Date d\'ouverture' }).click();
  await page.waitForFunction(() => host.ops('records.list').at(-1).args.transform.sorts.length === 1);
  assert.deepEqual(await page.evaluate(() => host.ops('records.list').at(-1).args.transform.sorts), [{ column: 4, descending: false, type: 'date' }]);
  await page.locator('.record-column-heading button', { hasText: 'Date d\'ouverture ↑' }).waitFor();
  assert.match(await page.locator('.tickets-source-list').innerText(), /1 sélectionnées/i);
 });
 await check('A selection dropped by another search is said', async page => {
  await steps.list(page); await page.getByLabel('Sélectionner la ligne 6', { exact: true }).check();
  await page.getByLabel('Recherche du relevé', { exact: true }).fill('imprimante'); await page.waitForFunction(() => document.querySelector('.tickets-record-grid').dataset.total === '48');
  assert.match(await steps.notices(page), /La recherche a changé : 1 ticket\(s\) ne sont plus sélectionnés/); assert.equal(await page.locator('.tickets-record-grid tbody input:checked').count(), 0);
 });
};
