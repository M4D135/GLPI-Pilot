import { el, button, badge, dialog, field, input, select, toolbar } from '../ui.js';
import { memoryFields, memoryLine, forget, longDate, plural, KINDS } from '../assistant-memory.js';
import { readPreference, savePreference } from '../assistant-preferences.js';
import { kbzaMemoryPanel } from './assistant-kbza.js';

// Réglages › Assistant › Mémoire: see, search, correct, forget, export and erase what the assistant was asked to keep.
const SHOWN = 30;
const fold = text => String(text || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

export function assistantMemoryPanel({ api, signal, onChange }) {
  const call = (name, args = {}) => api.call(name, args, { signal });
  let state = null, shown = SHOWN;
  const status = el('p', { class: 'help assistant-settings-status', role: 'status', tabIndex: -1 });
  const enabled = el('input', { type: 'checkbox', checked: readPreference('memory') === 'on' });
  enabled.addEventListener('change', () => {
    savePreference('memory', enabled.checked ? 'on' : 'off');
    status.textContent = enabled.checked ? 'Rappel KBZA autorisé. Les choix de conservation restent inchangés.' : 'Recherche sans modèle. Les choix de conservation restent inchangés.';
    onChange?.();
  });
  const history = el('input', { type: 'checkbox', checked: readPreference('history') === 'on' });
  const learning = el('input', { type: 'checkbox', disabled: !history.checked, checked: history.checked && readPreference('learning') === 'on' });
  history.addEventListener('change', () => {
    savePreference('history', history.checked ? 'on' : 'off');
    learning.disabled = !history.checked;
    learning.checked = history.checked && readPreference('learning') === 'on';
    status.textContent = history.checked ? 'Conservation autorisée dans le journal privé KBZA.' : 'Les prochains échanges ne seront ni conservés ni appris.';
  });
  learning.addEventListener('change', () => {
    savePreference('learning', learning.checked ? 'on' : 'off');
    status.textContent = learning.checked ? 'Extraction de propositions autorisée.' : 'Apprentissage désactivé. Les échanges peuvent toujours être conservés.';
  });
  const kbza = kbzaMemoryPanel({ api, signal });
  const search = input('', { type: 'search', placeholder: 'Mot de la phrase, du sens ou de la source' });
  const kind = select([{ value: '', label: 'Tous les types' }, ...KINDS, { value: 'solution', label: 'Solutions' }], '');
  const filter = el('div', { class: 'assistant-memory-filter', hidden: true }, field('Chercher', search), field('Type', kind));
  const pending = el('div', { class: 'assistant-memory-pending' }), summary = el('p', { class: 'help', text: 'Lecture de la mémoire…' });
  const locked = el('p', { class: 'notice', role: 'note', hidden: true });
  const list = el('ul', { class: 'assistant-memory-list', 'aria-label': 'Souvenirs' });
  const more = button('Afficher plus', () => { shown += SHOWN; draw(); }); more.hidden = true;
  const save = button('Exporter…', async () => {
    const saved = await call('relais.memory.export');
    if (!signal.aborted && saved.saved) status.textContent = 'Mémoire exportée dans ' + saved.name + '. Ce fichier n’est pas chiffré.';
  }, { icon: 'download' });
  const erase = button('Tout effacer…', async () => {
    const count = await forget(api, null, signal);
    // The button gets its state back once its click ends: the list is read again after it.
    if (count !== null) setTimeout(() => void done('La mémoire est vide.'));
  }, { danger: true });
  for (const control of [search, kind]) control.addEventListener('input', () => { shown = SHOWN; draw(); });
  const element = el('div', { class: 'assistant-memory-settings' },
    el('p', { class: 'help', text: 'Les consignes, le vocabulaire et les retours explicitement retenus se gèrent ici. Ils restent chiffrés par le compte Windows. Le rappel, la conservation et l’apprentissage se règlent séparément.' }),
    field('Autoriser le rappel KBZA', enabled, 'Indispensable au modèle conversationnel. Sans rappel, la recherche continue sans modèle. Ce choix n’active aucun enregistrement.'),
    field('Conserver mes conversations', history, 'Permet de retrouver et de reprendre les échanges dans le journal privé KBZA.'),
    field('Apprendre de mes conversations', learning, 'Permet d’extraire des propositions des échanges conservés. Une réponse du modèle reste une proposition.'),
    kbza.element, el('h3', { text: 'Souvenirs explicitement retenus' }), locked, pending, filter, summary, list, toolbar(more, save, erase), status);

  function found() {
    const words = fold(search.value).split(/\s+/).filter(Boolean);
    return (state?.items || []).filter(item => (!kind.value || item.kind === kind.value)
      && words.every(word => fold([item.text, item.context, item.term, item.meaning, item.source, item.author, item.label].join(' ')).includes(word)));
  }
  function draw() {
    const items = found(), total = state?.items?.length || 0;
    filter.hidden = !total; save.disabled = !total;
    locked.hidden = !state?.locked; locked.textContent = state?.locked || '';
    // A file that cannot be read can still be taken away.
    erase.disabled = !state || (!state.available ? !state.damaged : !total && !state.unreadable && !state.locked && !state.pending?.length);
    summary.textContent = !state ? 'Lecture de la mémoire…' : !state.available ? state.reason
      : (!total ? 'Aucun souvenir.' : items.length === total ? plural(total, 'souvenir', 'souvenirs') + (total >= state.limit * .9 ? ' sur ' + state.limit + ' au plus' : '') + '.' : plural(items.length, 'souvenir', 'souvenirs') + ' sur ' + total + '.')
        + (state.unreadable ? ' ' + plural(state.unreadable, 'souvenir illisible', 'souvenirs illisibles') + ' : écrits par un autre compte Windows ou abîmés, ils ne servent pas. « Tout effacer » les retire.' : '');
    list.replaceChildren(...items.slice(0, shown).map(row));
    more.hidden = items.length <= shown;
    const waiting = state?.pending || [];
    pending.replaceChildren(...(waiting.length ? [el('h3', { class: 'assistant-settings-sub', text: 'À confirmer' }),
      el('ul', { class: 'assistant-memory-list', 'aria-label': 'Souvenirs à confirmer' }, ...waiting.map(waits))] : []));
  }
  const words = item => item.kind === 'vocabulaire' ? '« ' + item.term + ' » veut dire « ' + item.meaning + ' »' : item.text;
  function waits(item) {
    return el('li', {}, memoryLine({ ...item, text: words(item), label: KINDS.find(entry => entry.value === item.kind)?.label || 'Souvenir' }), el('div', { class: 'row' },
      button('Retenir', async () => {
        const args = { token: item.token, kind: item.kind, text: item.text, term: item.term, meaning: item.meaning, confirmed: true };
        if (await again(await call('relais.memory.save', args), () => call('relais.memory.save', { ...args, again: true }))) await done('Retenu.');
      }, { primary: true, attributes: { 'aria-label': 'Retenir : ' + words(item) } }),
      button('Ne pas retenir', async () => { await call('relais.memory.dismiss', { token: item.token }); await done('Non retenu.'); }, { attributes: { 'aria-label': 'Ne pas retenir : ' + words(item) } })));
  }
  // A sentence that was forgotten is only kept again when its own click asks for it.
  async function again(saved, retry) {
    if (!saved?.forgotten) return true;
    const yes = await new Promise(resolve => {
      const modal = dialog('Retenir de nouveau ?', el('p', { text: saved.message }), [{ label: 'Annuler', action: close => close(false) }, { label: 'Retenir de nouveau', primary: true, action: close => close(true) }]);
      modal.element.addEventListener('pilot:closed', event => resolve(event.detail === true), { once: true });
    });
    if (yes) await retry();
    return yes;
  }
  function row(item) {
    const facts = ['Retenu le ' + longDate(item.date) + (item.author ? ' par ' + item.author : ''), item.source, item.site,
      item.uses ? 'servi ' + item.uses + ' fois, le ' + longDate(item.usedAt) + ' la dernière' : 'jamais servi'].filter(Boolean).join(' · ');
    return el('li', {}, memoryLine(item),
      el('p', { class: 'assistant-meta' }, item.published ? badge('Profil Utilisateur') : null, el('span', { text: facts })),
      item.versions?.length ? el('details', { class: 'assistant-memory-versions' }, el('summary', { text: plural(item.versions.length, 'version remplacée', 'versions remplacées') }),
        el('ul', {}, ...item.versions.map(version => el('li', { text: longDate(version.date) + ' : ' + version.text })))) : null,
      // The words of an end user stay theirs: here they are only forgotten.
      el('div', { class: 'row' }, item.published ? null : button('Corriger…', () => correct(item), { attributes: { 'aria-label': 'Corriger : ' + item.text } }),
        button('Oublier…', async () => {
          const count = await forget(api, [item.id], signal);
          if (count !== null) await done(plural(count, 'élément oublié.', 'éléments oubliés.'));
        }, { attributes: { 'aria-label': 'Oublier : ' + item.text } })));
  }
  function correct(item) {
    const solution = item.kind === 'solution', fields = solution ? null : memoryFields(item, { fixed: true });
    const correction = item.kind === 'correction';
    const contextInput = correction ? input(item.context || '', { maxLength: 180, placeholder: 'Ex. VPN connecté sans accès aux ressources' }) : null;
    const worked = select([{ value: 'oui', label: 'A marché' }, { value: 'non', label: 'N’a pas marché' }], item.works ? 'oui' : 'non');
    return new Promise(resolve => {
      const modal = dialog('Corriger ce souvenir', el('div', { class: 'assistant-memory-forget' },
        solution ? el('p', { text: item.text + ' · ' + item.source }) : fields.element,
        correction ? field('Contexte à reconnaître', contextInput, 'Facultatif. Décrivez le symptôme ou la situation, sans numéro de ticket ni donnée personnelle.') : null,
        solution ? field('Résultat', worked) : null,
        el('p', { class: 'help', text: 'La nouvelle version sert aussitôt. Les dix dernières restent dans l’historique jusqu’à ce que le souvenir soit oublié.' })),
      [{ label: 'Annuler', action: close => close(false) }, { label: 'Enregistrer', primary: true, action: async close => {
        const { text, term, meaning } = solution ? {} : fields.value();
        const args = solution ? { id: item.id, works: worked.value === 'oui', confirmed: true }
          : item.kind === 'vocabulaire' ? { id: item.id, term, meaning, confirmed: true }
          : correction ? { id: item.id, text, context: contextInput.value.trim(), confirmed: true }
          : { id: item.id, text, confirmed: true };
        if (await again(await call('relais.memory.correct', args), () => call('relais.memory.correct', { ...args, again: true }))) close(true);
      } }]);
      fields?.focus();
      modal.element.addEventListener('pilot:closed', async event => { if (event.detail) await done('Souvenir corrigé.'); resolve(); }, { once: true });
    });
  }
  // The row that held the button is redrawn: the keyboard goes to what says the result.
  async function done(text) {
    await load();
    if (signal.aborted) return;
    status.textContent = text; status.focus({ preventScroll: true });
  }
  async function load() {
    try { state = await call('relais.memory.list'); }
    catch (error) {
      if (signal.aborted) return;
      state = { available: false, reason: error?.message || 'La mémoire n’a pas pu être lue.', items: [], pending: [] };
    }
    if (!signal.aborted) draw();
    await kbza.load();
  }
  draw();
  return { element, load, refreshKbza: kbza.load };
}
