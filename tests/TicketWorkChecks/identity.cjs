'use strict';
// The ticket on screen, the ticket asked for and the target of a write are one number, or nothing is shown.
module.exports = async ({ check, steps, assert }) => {
 for (const [reason, said] of [['Le serveur GLPI ne répond pas.', /48303 non ouvert.*ne répond pas/s], ['annulé', /48303 : ouverture annulée/]])
  await check(`A ticket that cannot open (${reason}) never leaves the previous one in its place`, async page => {
   await steps.list(page); await steps.open(page, 48301);
   await page.waitForFunction(() => document.querySelector('.work-ticket-heading h2')?.textContent.startsWith('#48301'));
   await page.getByRole('button', { name: 'Retour à la liste', exact: true }).click();
   await page.evaluate(reason => { host.refuse[48303] = reason; }, reason); await steps.open(page, 48303);
   await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('48303'));
   assert.deepEqual(await steps.shown(page), []); assert.match(await steps.notices(page), said);
   assert.ok(await page.locator('.tickets-list-pane').isVisible());
  });
 await check('Next ticket that cannot open returns to the list instead of keeping the old reader', async page => {
  await steps.list(page); await steps.open(page, 48301); await page.locator('.work-ticket-heading h2').waitFor();
  await page.evaluate(() => { host.refuse[48302] = 'Le serveur GLPI ne répond pas.'; });
  await page.getByRole('button', { name: 'Ticket suivant', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('48302'));
  assert.deepEqual(await steps.shown(page), []);
 });
 await check('While a ticket opens, the previous reader and its editors are out of reach', async page => {
  await steps.list(page); await steps.open(page, 48301); await page.locator('.work-ticket-heading h2').waitFor();
  await page.evaluate(() => host.holdNext('workplace.ticket.open'));
  await page.getByRole('button', { name: 'Ticket suivant', exact: true }).click();
  await page.waitForFunction(() => host.ops('workplace.ticket.open').length === 2);
  assert.deepEqual(await steps.shown(page), []); assert.equal(await steps.notes(page).isVisible(), false);
  assert.match(await page.locator('.tickets-opening').innerText(), /48302/);
  await page.evaluate(() => host.release());
  await page.waitForFunction(() => document.querySelector('.work-ticket-heading h2')?.textContent.startsWith('#48302'));
 });
 await check('A list refreshed since it was drawn still opens the number that was clicked', async page => {
  await steps.list(page);
  await page.evaluate(() => host.collect()); await steps.open(page, 48310);
  await page.locator('.work-ticket-heading h2').waitFor();
  assert.match((await steps.shown(page))[0], /^#48310 /);
  await steps.notes(page).fill('Note du ticket demandé'); await page.getByRole('button', { name: 'Enregistrer', exact: true }).click();
  await page.waitForFunction(() => host.dossiers.get('ticket-48310')?.notes === 'Note du ticket demandé');
  assert.equal(await page.evaluate(() => [...host.dossiers.values()].filter(p => p.notes).length), 1);
 });
 for (const viewport of [{ width: 1280, height: 720 }, { width: 1440, height: 900 }])
  await check(`Number and title stay on screen at ${viewport.width}×${viewport.height}, at the opening and at the bottom`, async (page, capture) => {
   await steps.list(page);
   await page.evaluate(() => { document.querySelector('.workspace').scrollTop = 400; });
   await page.locator('tbody tr', { hasText: '#48320' }).scrollIntoViewIfNeeded(); await steps.open(page, 48320);
   await page.locator('.work-ticket-heading h2').waitFor();
   const seen = () => page.evaluate(() => [...document.querySelectorAll('.tickets-detail-pane strong,.tickets-detail-pane h2')].some(node => {
    const box = node.getBoundingClientRect(); if (!/#48320 · /.test(node.textContent) || !box.height) return false;
    const over = document.elementFromPoint(box.left + 4, box.top + box.height / 2); return box.top >= 0 && box.bottom <= innerHeight && (node === over || node.contains(over));
   }));
   assert.ok(await seen(), 'visible at the opening'); await capture('fiche-haut-' + viewport.width);
   await steps.notes(page).scrollIntoViewIfNeeded();
   await page.evaluate(() => { for (const node of document.querySelectorAll('.workspace,.tickets-detail-pane')) node.scrollTop = node.scrollHeight; });
   await capture('fiche-bas-' + viewport.width);
   assert.ok(await seen(), 'visible at the bottom');
  }, { viewport });
 await check('Arrow keys move through the list without opening a ticket at every row', async page => {
  await steps.list(page); await page.locator('.tickets-record-grid tbody tr').first().focus();
  await page.keyboard.press('ArrowDown'); await page.keyboard.press('ArrowDown'); await page.waitForTimeout(150);
  assert.equal(await page.evaluate(() => host.ops('workplace.ticket.open').length), 0);
  await page.keyboard.press('Enter'); await page.locator('.work-ticket-heading h2').waitFor(); assert.match((await steps.shown(page))[0], /^#48302 /);
 });
 for (const [way, leave] of [
  ['« Retour à la liste »', page => page.getByRole('button', { name: 'Retour à la liste', exact: true }).click()],
  ['another page', page => page.evaluate(() => host.emit('app.navigate', { page: 'quality' }))]
 ]) await check(`An opening that waits behind a long operation is left with ${way}`, async page => {
  await steps.list(page); await page.evaluate(() => host.holdNext('workplace.ticket.open')); await steps.open(page, 48303);
  await page.waitForFunction(() => host.ops('workplace.ticket.open').length === 1); await leave(page);
  await page.locator('.tickets-opening').waitFor({ state: 'hidden' }); assert.deepEqual(await steps.shown(page), []);
  await page.waitForTimeout(150); await page.evaluate(() => { host.unexpected.length = 0; });
 });
};
