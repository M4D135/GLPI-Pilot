'use strict';
module.exports = async ({ check, steps, assert }) => {
 const reader = async page => { await steps.list(page); await steps.open(page, 48305); await page.locator('.work-ticket-heading h2').waitFor(); };
 await check('Reply, read again, send: three gestures and one confirmation naming the ticket', async (page, capture) => {
  await reader(page); await page.getByRole('button', { name: 'Répondre', exact: true }).click();
  const box = page.getByRole('dialog', { name: 'Répondre au ticket 48305', exact: true }); await box.getByLabel('Texte à ajouter', { exact: true }).fill('Bonjour, le poste est remplacé.');
  await box.getByRole('button', { name: 'Prévisualiser l’action…', exact: true }).click(); assert.equal(await page.evaluate(() => host.sent.length), 0);
  const review = page.getByRole('dialog', { name: 'Relire l’action GLPI', exact: true }); await review.waitFor(); await capture('relire-avant-envoi');
  for (const expected of ['Ticket 48305 · ', 'Bonjour, le poste est remplacé.', 'Visibilité : publique']) assert.ok((await review.innerText()).includes(expected), expected);
  await review.getByRole('button', { name: 'Envoyer au ticket 48305', exact: true }).click(); await page.waitForFunction(() => host.sent.length === 1);
  assert.deepEqual(await page.evaluate(() => host.sent), [{ ticket: '48305', text: 'Bonjour, le poste est remplacé.' }]);
  await box.getByText('Résultat vérifié', { exact: true }).waitFor(); assert.equal(await page.getByRole('dialog', { name: 'Envoyer dans GLPI ?', exact: true }).count(), 0);
  assert.equal(await box.getByLabel('Texte à ajouter', { exact: true }).inputValue(), ''); assert.equal(await page.evaluate(() => host.dossiers.get([...host.dossiers.keys()].at(-1)).followupDraft), '');
 });
 await check('The text can be written while GLPI prepares its form, and the caret stays', async page => {
  await reader(page); await page.evaluate(() => { host.noForms = true; host.holdNext('workplace.actions.inspect'); });
  await page.getByRole('button', { name: 'Répondre', exact: true }).click(); const text = page.getByLabel('Texte à ajouter', { exact: true });
  await page.waitForFunction(() => document.activeElement?.tagName === 'TEXTAREA'); await page.keyboard.type('Bonjour'); await page.getByText('Le formulaire se prépare dans GLPI. L’écriture reste possible pendant ce temps.', { exact: true }).waitFor();
  assert.deepEqual(await page.evaluate(() => host.ops('workplace.actions.inspect').at(-1).args.kind), 'followup');
  await page.evaluate(() => { host.noForms = false; host.release(); }); await page.getByRole('button', { name: 'Prévisualiser l’action…', exact: true }).waitFor();
  await page.keyboard.type(' Madame'); assert.equal(await text.inputValue(), 'Bonjour Madame'); assert.equal(await page.evaluate(() => host.sent.length), 0);
 });
 await check('A preview about another ticket is refused before any send', async page => {
  await reader(page); await page.evaluate(() => { host.previewId = '48306'; }); await page.getByRole('button', { name: 'Répondre', exact: true }).click();
  await page.getByLabel('Texte à ajouter', { exact: true }).fill('Bonjour'); await page.getByRole('button', { name: 'Prévisualiser l’action…', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('ne porte pas sur ce ticket'));
  assert.equal(await page.getByRole('dialog', { name: 'Relire l’action GLPI', exact: true }).count(), 0); assert.equal(await page.evaluate(() => host.sent.length), 0);
 });
};
