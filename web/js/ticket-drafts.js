// Whatever is typed about a ticket is saved at each pause and when its editor closes.
// A refused save keeps the text here, shows why, and is tried again before the application closes.
import { isSimulation } from './ui.js';
const personal = new Map();
const pause = 800;
const context = state => isSimulation(state.session) ? 'simulation:' + state.settings.exportFolder : 'normal';
const identity = (state, ticketKey) => JSON.stringify([context(state), ticketKey]);
const time = () => new Date().toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
export const savedAt = state => (isSimulation(state.session) ? 'Enregistré dans la simulation à ' : 'Enregistré sur ce poste à ') + time();
export const pendingPersonal = (state, ticketKey) => personal.get(identity(state, ticketKey))?.patch;
export function rememberPersonal(state, patch, number) { personal.set(identity(state, patch.ticketKey), { context: context(state), number, patch: structuredClone(patch) }); }
export function forgetPersonal(state, ticketKey) { personal.delete(identity(state, ticketKey)); }
let announced = '';
/**
 * Tries again every note whose save was refused, before the application closes. Throws once, naming the tickets.
 * Some refusals never end (a full disk, a removed dossier): closing again is then the person's choice.
 */
export async function savePendingPersonal(state, api) {
  const refused = [];
  for (const [key, entry] of [...personal]) {
    if (entry.context !== context(state)) continue;
    try { await api.call('workplace.personal.save', entry.patch); personal.delete(key); }
    catch (error) { refused.push({ key, entry, error }); }
  }
  const signature = JSON.stringify(refused.map(({ entry }) => entry.patch));
  if (!refused.length || signature === announced) return;
  announced = signature;
  throw new Error(`notes du ticket ${refused.map(({ entry }) => entry.number).join(', ')} non enregistrées. ${refused[0].error.message} Fermer de nouveau pour quitter sans les garder.`);
}
/** Saves after a pause in typing; a failure is shown once and leaves the text as it is. */
export function autosave(ctx, save, onError) {
  let timer = null;
  return {
    schedule() { clearTimeout(timer); timer = setTimeout(() => { timer = null; save().catch(error => { if (error?.name !== 'AbortError') onError(error); }); }, pause); },
    cancel() { clearTimeout(timer); timer = null; }
  };
}
/** The one text prepared for a ticket: the draft tool and the reply tool edit the same words. */
export function followupDraft(ctx, ticket, control, status) {
  let dirty = false, disposed = false, saving = Promise.resolve();
  const show = text => { if (!disposed) status.textContent = text; };
  const save = () => saving = saving.catch(() => {}).then(async () => {
    timer.cancel(); if (!dirty) return;
    const value = control.value;
    await ctx.api.call('workplace.draft.save', { ticketKey: ticket.personal.key, text: value });
    ticket.personal.followupDraft = value;
    if (control.value === value) { dirty = false; show(savedAt(ctx.state)); }
  });
  const timer = autosave(ctx, save, error => { show('Non enregistré : ' + error.message + ' Le texte reste ici.'); ctx.notify('Texte du ticket ' + ticket.personal.id + ' non enregistré : ' + error.message, 'danger'); });
  control.addEventListener('input', () => { dirty = true; show('Modification en attente d’enregistrement…'); timer.schedule(); });
  return {
    save,
    /** Shows a text the engine already holds. */
    accept(text) { timer.cancel(); dirty = false; control.value = text; ticket.personal.followupDraft = text; show(savedAt(ctx.state)); },
    async replace(text) { control.value = text; dirty = true; await save(); },
    async dispose() { timer.cancel(); await save(); disposed = true; }
  };
}
