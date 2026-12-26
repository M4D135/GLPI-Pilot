'use strict';
module.exports = async ({ check, steps, assert }) => {
 const stored = (page, field) => page.evaluate(name => [...host.dossiers.values()].find(p => p.id === '48305')[name], field);
 const reader = async (page, number = 48305) => { await steps.list(page); await steps.open(page, number); await page.locator('.work-ticket-heading h2').waitFor(); };
 const tool = (page, name) => page.getByRole('dialog', { name, exact: true });
 await check('Personal notes are saved at a pause, without any button', async page => {
  await reader(page); await steps.notes(page).fill('Rappeler le service demain');
  await page.waitForFunction(() => host.ops('workplace.personal.save').length === 1); assert.equal(await stored(page, 'notes'), 'Rappeler le service demain');
  await page.locator('.tickets-save-status', { hasText: /^Enregistré sur ce poste à \d\d:\d\d$/ }).waitFor();
  await page.waitForTimeout(1000); assert.equal(await page.evaluate(() => host.ops('workplace.personal.save').length), 1, 'saved once');
 });
 for (const [way, leave] of [
  ['the next ticket', page => page.getByRole('button', { name: 'Ticket suivant', exact: true }).click()],
  ['another page', page => page.evaluate(() => host.emit('app.navigate', { page: 'quality' }))],
  ['closing the application', page => page.evaluate(() => host.emit('app.beforeClose', { token: 'fin' }))]
 ]) await check(`The last words typed before ${way} are saved`, async page => {
  await reader(page); await steps.notes(page).fill('Dernière frappe'); await leave(page);
  await page.waitForFunction(() => [...host.dossiers.values()].find(p => p.id === '48305').notes === 'Dernière frappe', null, { timeout: 3000 });
  await page.waitForTimeout(200); await page.evaluate(() => { host.unexpected.length = 0; });
 });
 for (const [retry, refuse, name] of [
  [false, false, 'saves the last note once without a second click'],
  [true, false, 'saves the last note once despite a retry'],
  [true, true, 'does not treat a retry before a save error as consent to discard a note']
 ]) await check('A slow close ' + name, async page => {
  await reader(page);
  await page.evaluate(refuse => { host.failSave = refuse; host.holdNext('workplace.personal.save'); }, refuse);
  await steps.notes(page).fill('Écriture en attente');
  await page.evaluate(() => host.emit('app.beforeClose', { token: 'un' }));
  await page.waitForFunction(() => host.ops('workplace.personal.save').length > 0);
  await page.evaluate(retry => {
   host.emit('app.closeDelayed', { token: 'un' });
   if (retry) host.emit('app.beforeClose', { token: 'deux' });
  }, retry);
  assert.match(await steps.notices(page), /fermeture attend/i);
  assert.equal(await page.evaluate(() => host.ops('app.closeReady').length), 0);
  assert.equal(await page.evaluate(() => host.ops('operations.cancel').length), 1);
  await page.evaluate(() => host.release());
  await page.waitForFunction(() => host.ops('app.closeReady').length > 0);
  assert.deepEqual(await page.evaluate(() => host.ops('app.closeReady').map(call => call.args)), [{ token: retry ? 'deux' : 'un', allow: !refuse }]);
  if (refuse) {
   assert.match(await steps.notices(page), /Le disque est plein.*Fermer de nouveau/s);
   assert.equal(await steps.notes(page).inputValue(), 'Écriture en attente');
  } else {
   assert.equal(await page.evaluate(() => host.ops('workplace.personal.save').length), 1);
   assert.equal(await stored(page, 'notes'), 'Écriture en attente');
  }
 });
 await check('A slow close cannot accept typing in a retired editor while another ticket is saved', async page => {
  await reader(page);
  await page.evaluate(() => { host.failSave = true; });
  await steps.notes(page).fill('À reprendre sur le premier ticket');
  await page.getByRole('button', { name: 'Ticket suivant', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('.work-ticket-heading h2').textContent.startsWith('#48306'));
  const notes = steps.notes(page);
  await notes.focus();
  const before = await page.evaluate(() => {
   const count = host.ops('workplace.personal.save').length;
   host.holdNext('workplace.personal.save');
   host.emit('app.beforeClose', { token: 'lent' });
   return count;
  });
  await page.waitForFunction(count => host.ops('workplace.personal.save').length > count, before);
  await page.evaluate(() => host.emit('app.closeDelayed', { token: 'lent' }));
  await notes.evaluate(node => node.focus());
  await page.keyboard.insertText('Frappe tardive');
  assert.equal(await notes.inputValue(), '', 'a retired editor must not accept words it will lose');
  const retired = await notes.elementHandle();
  await page.evaluate(() => host.release());
  await page.waitForFunction(() => host.ops('app.closeReady').length > 0);
  assert.deepEqual(await page.evaluate(() => host.ops('app.closeReady').map(call => call.args)), [{ token: 'lent', allow: false }]);
  await page.waitForFunction(node => !node.isConnected, retired);
  await page.evaluate(() => { host.failSave = false; });
  await notes.fill('Après le refus');
  await page.waitForFunction(() => host.dossiers.get('ticket-48306').notes === 'Après le refus');
 });
 await check('A refused save keeps the note on its ticket, says it, and never blocks the next ticket', async page => {
  await reader(page); await page.evaluate(() => { host.failSave = true; }); await steps.notes(page).fill('Note à garder');
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('Notes du ticket 48305 non enregistrées'));
  await page.getByRole('button', { name: 'Ticket suivant', exact: true }).click(); await page.waitForFunction(() => document.querySelector('.work-ticket-heading h2').textContent.startsWith('#48306'));
  assert.equal(await steps.notes(page).inputValue(), '');
  await page.getByRole('button', { name: 'Ticket précédent', exact: true }).click(); await page.waitForFunction(() => document.querySelector('.work-ticket-heading h2').textContent.startsWith('#48305'));
  assert.equal(await steps.notes(page).inputValue(), 'Note à garder');
 });
 await check('Closing the application tries a refused note again and stays open while it cannot be written', async page => {
  await reader(page); await page.evaluate(() => { host.failSave = true; }); await steps.notes(page).fill('Note à garder');
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('non enregistrées'));
  await page.evaluate(() => host.emit('app.beforeClose', { token: 'un' })); await page.waitForFunction(() => host.ops('app.closeReady').length === 1);
  assert.equal(await page.evaluate(() => host.ops('app.closeReady')[0].args.allow), false);
  await page.evaluate(() => { host.failSave = false; host.emit('app.beforeClose', { token: 'deux' }); }); await page.waitForFunction(() => host.ops('app.closeReady').length === 2);
  assert.equal(await page.evaluate(() => host.ops('app.closeReady')[1].args.allow), true); assert.equal(await stored(page, 'notes'), 'Note à garder');
 });
 await check('A reply being written survives Escape and is found again in both tools', async page => {
  await reader(page); await page.getByRole('button', { name: 'Actions assistées', exact: true }).click();
  await tool(page, 'Actions assistées').getByLabel('Texte à ajouter', { exact: true }).fill('Bonjour, le poste est remplacé.'); await page.keyboard.press('Escape');
  await tool(page, 'Actions assistées').waitFor({ state: 'hidden' }); assert.equal(await stored(page, 'followupDraft'), 'Bonjour, le poste est remplacé.');
  await page.getByRole('button', { name: 'Brouillon de suivi', exact: true }).click(); const draft = tool(page, 'Brouillon de suivi').getByLabel('Texte modifiable', { exact: true });
  assert.equal(await draft.inputValue(), 'Bonjour, le poste est remplacé.'); await draft.fill('Bonjour, le poste est remplacé. Merci.'); await page.keyboard.press('Escape'); await tool(page, 'Brouillon de suivi').waitFor({ state: 'hidden' });
  await page.getByRole('button', { name: 'Actions assistées', exact: true }).click(); assert.equal(await tool(page, 'Actions assistées').getByLabel('Texte à ajouter', { exact: true }).inputValue(), 'Bonjour, le poste est remplacé. Merci.');
 });
 await check('Composing adds under the text already written and can be undone', async page => {
  await reader(page); await page.getByRole('button', { name: 'Brouillon de suivi', exact: true }).click(); const box = tool(page, 'Brouillon de suivi'), draft = box.getByLabel('Texte modifiable', { exact: true });
  await draft.fill('Écrit à la main.'); await box.getByLabel('Constat', { exact: true }).fill('Prise débranchée'); await box.getByRole('button', { name: 'Composer le brouillon', exact: true }).click();
  await box.getByRole('button', { name: 'Annuler l’ajout', exact: true }).waitFor(); assert.equal(await draft.inputValue(), 'Écrit à la main.\n\nConstat : Prise débranchée');
  await box.getByRole('button', { name: 'Annuler l’ajout', exact: true }).click(); await page.waitForFunction(() => [...host.dossiers.values()].find(p => p.id === '48305').followupDraft === 'Écrit à la main.');
  assert.equal(await draft.inputValue(), 'Écrit à la main.');
 });
 await check('A note typed while GLPI is read again is still there when the fresh ticket is drawn', async page => {
  await reader(page); await page.evaluate(() => host.holdNext('workplace.ticket.read', true));
  await page.getByRole('button', { name: 'Actualiser la fiche', exact: true }).click(); await page.waitForFunction(() => host.ops('workplace.ticket.read').length > 0);
  await steps.notes(page).evaluate(node => { node.value = 'Écrit pendant la lecture'; node.dispatchEvent(new Event('input', { bubbles: true })); });
  await page.evaluate(() => { document.querySelector('.work-ticket-heading').dataset.before = ''; host.release(); });
  await page.waitForFunction(() => document.querySelector('.work-ticket-heading') && !document.querySelector('.work-ticket-heading[data-before]'));
  assert.equal(await steps.notes(page).inputValue(), 'Écrit pendant la lecture'); assert.equal(await stored(page, 'notes'), 'Écrit pendant la lecture');
 }, { canRead: true });
 await check('A note that can never be written is named, and closing again leaves without it', async page => {
  await reader(page); await page.evaluate(() => { host.failSave = true; }); await steps.notes(page).fill('Note à garder');
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('non enregistrées'));
  await page.evaluate(() => host.emit('app.beforeClose', { token: 'un' })); await page.waitForFunction(() => host.ops('app.closeReady').length === 1);
  assert.match(await steps.notices(page), /ticket 48305.*Le disque est plein.*Fermer de nouveau/s);
  await page.evaluate(() => host.emit('app.beforeClose', { token: 'deux' })); await page.waitForFunction(() => host.ops('app.closeReady').length === 2);
  assert.deepEqual(await page.evaluate(() => host.ops('app.closeReady').map(call => call.args.allow)), [false, true]);
 });
 await check('After a refused closing the ticket is still usable: what is typed next is saved', async page => {
  await reader(page); await page.evaluate(() => { host.failSave = true; }); await steps.notes(page).fill('Note à garder');
  await page.evaluate(() => host.emit('app.beforeClose', { token: 'un' })); await page.waitForFunction(() => host.ops('app.closeReady').length === 1); await page.waitForTimeout(300);
  assert.match((await steps.shown(page))[0], /^#48305 /); assert.equal(await steps.notes(page).inputValue(), 'Note à garder');
  await page.evaluate(() => { host.failSave = false; }); await steps.notes(page).fill('Note à garder, complétée');
  await page.waitForFunction(() => [...host.dossiers.values()].find(p => p.id === '48305').notes === 'Note à garder, complétée');
 });
};
