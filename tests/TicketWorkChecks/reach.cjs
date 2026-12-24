'use strict';
// What was coded on pages the menu no longer opens must be reachable from the menu.
module.exports = async ({ check, steps, assert }) => {
 const home = page => page.locator('.home-workspace').waitFor();
 const tools = async page => { await home(page); await page.getByText('Organisation personnelle', { exact: true }).click(); };
 const alerts = page => page.locator('.home-alert-panel');
 const editRule = async page => {
  await home(page); await alerts(page).locator('.loading').waitFor({ state: 'detached' });
  await page.getByRole('button', { name: 'Règles de surveillance', exact: true }).click(); await page.getByRole('button', { name: 'Créer une règle', exact: true }).click();
  const form = page.locator('dialog[open]').last(); await form.getByLabel('Nom de la règle', { exact: true }).waitFor(); return form;
 };
 await check('The team handover opens from the home page and writes numbers, not names', async (page, capture) => {
  await tools(page); await page.getByRole('button', { name: 'Relève de l’équipe', exact: true }).click();
  const panel = page.locator('dialog[open]'); await panel.getByText('Nº 48301 · Imprimante bloquée au 2e étage').waitFor();
  assert.match(await panel.innerText(), /Réponse attendue · Équipe — Échéance passée, en attente/); assert.doesNotMatch(await panel.innerText(), /En retard/);
  await panel.getByRole('checkbox', { name: 'Transmettre' }).check(); await capture('handover');
  const text = await panel.locator('textarea').inputValue(); assert.match(text, /nº 48301/); assert.doesNotMatch(text, /Imprimante/);
 });
 await check('Possible outages open from the home page and lead to the ticket', async page => {
  await tools(page); await page.getByRole('button', { name: 'Pannes possibles', exact: true }).click();
  const panel = page.locator('dialog[open]'); await panel.getByText(/Téléphonie · Annexe nord · 08:05/).click();
  await panel.getByRole('button', { name: /48305/ }).click(); await page.locator('.work-ticket-heading h2').waitFor();
  assert.match((await steps.shown(page))[0], /^#48305 /);
 });
 await check('An old address opens the handover itself, not only the home page', async page => {
  await page.evaluate(() => host.emit('app.navigate', { page: 'day', params: { section: 'handover' } }));
  await page.locator('dialog[open]').getByText(/Nº 48301/).waitFor();
 });
 await check('A rule is chosen among named measures and keeps its return threshold and consecutive readings', async (page, capture) => {
  const form = await editRule(page), measures = await form.getByLabel('Mesure', { exact: true }).locator('option').allTextContents();
  assert.deepEqual(measures, ['Tickets actifs · 240', 'Échéance dépassée · 12', 'Échéance passée, en attente · indisponible aujourd’hui']); await capture('alert-rule');
  await form.getByLabel('Nom de la règle', { exact: true }).fill('Trop de retards'); await form.getByLabel('Seuil', { exact: true }).fill('10');
  await form.getByLabel('Seuil de retour à la normale', { exact: true }).fill('6'); await form.getByLabel('Relevés consécutifs avant déclenchement', { exact: true }).fill('3');
  await form.getByRole('button', { name: 'Enregistrer', exact: true }).click(); await page.getByText('Trop de retards', { exact: true }).waitFor();
  const [rule] = await page.evaluate(() => host.rules); assert.equal(rule.metricKey, 'overdue'); assert.equal(rule.recoveryThreshold, 6); assert.equal(rule.consecutiveSamples, 3);
  const line = await page.locator('.home-rule .help').innerText(); assert.match(line, /Échéance dépassée · valeur actuelle · supérieur à 10 pendant 3 relevés de suite/); assert.doesNotMatch(line, /overdue|gt|value/);
 });
 await check('A refused rule says why in the window where it was typed, in view', async page => {
  const form = await editRule(page); await form.getByLabel('Nom de la règle', { exact: true }).fill('');
  for (let attempt = 0; attempt < 2; attempt++) await form.getByRole('button', { name: 'Enregistrer', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('#notifications').textContent.includes('Vérifiez les champs') || document.querySelector('dialog[open] .notice.danger'));
  assert.equal(await page.evaluate(() => host.rules.length), 0);
 });
 await check('Analyses that could not run are listed with their reason', async page => {
  await page.evaluate(() => { host.notices = [{ at: '2026-12-22T07:50:00+01:00', sourceLabel: '', analyses: [{ name: 'Trop de retards', reason: 'Mesure indisponible.' }] }]; host.emit('alerts.changed', { opened: 0, active: 0 }); });
  await alerts(page).getByText('Analyses suspendues par relevé', { exact: true }).click();
  assert.match(await alerts(page).innerText(), /Mesure indisponible\. Trop de retards/); assert.equal(await steps.notices(page), '');
 });
 await check('A new alert is said once on any page and the home page shows it', async page => {
  const alert = opened => page.evaluate(opened => { host.incidents = [{ id: 'essai', active: true, state: 'À traiter', name: 'Trop de retards', detail: 'Douze tickets.', sourceLabel: '', history: [] }]; host.emit('alerts.changed', { opened, active: 1 }); }, opened);
  await home(page); await alert(1); await alerts(page).getByRole('heading', { name: 'Trop de retards' }).waitFor();
  await steps.list(page); await alert(0);
  assert.equal((await steps.notices(page)).match(/nouvelle alerte/g).length, 1);
 });
 await check('An error raised far down the page is brought into view and never piles up', async page => {
  await steps.list(page);
  const seen = await page.evaluate(async () => {
   const { button, el } = await window.importProduction('/web/js/ui.js'); const root = document.querySelector('main') || document.querySelector('#content');
   const action = button('Essai', () => { throw new Error('Le disque est plein.'); }); const card = el('section', { class: 'card' }, el('div', { style: { height: '3000px' } }), action); root.append(card);
   for (let time = 0; time < 2; time++) { action.scrollIntoView(); action.click(); await new Promise(done => setTimeout(done, 80)); }
   const notices = card.querySelectorAll('.notice.danger'), box = notices[0].getBoundingClientRect(); return { count: notices.length, visible: box.top >= 0 && box.bottom <= innerHeight };
  });
  assert.deepEqual(seen, { count: 1, visible: true });
 });
};
