import { el, badge, dialog, field, input, select, formatNumber } from './ui.js';

// What the Assistant page and Réglages › Assistant › Mémoire share: the fields of a memory, and how it is forgotten.
export const KINDS = [
  { value: 'consigne', label: 'Consigne', help: 'Une phrase montrée au-dessus des réponses du même sujet.' },
  { value: 'correction', label: 'Correction', help: 'Ce qu’une réponse disait mal, montré au-dessus des réponses du même sujet.' },
  { value: 'vocabulaire', label: 'Vocabulaire', help: 'Un mot employé sur place et ce qu’il veut dire : la recherche emploie les deux.' }
];
export const LIMITS = { text: 600, term: 80 };
export const plural = (count, one, many) => formatNumber(count) + ' ' + (count > 1 ? many : one);
export function longDate(value) {
  const date = value ? new Date(value) : null;
  return date && !Number.isNaN(date.getTime()) ? new Intl.DateTimeFormat('fr-FR', { dateStyle: 'long' }).format(date) : '';
}

/** The fields of a memory. A kind that is given and fixed shows no choice. */
export function memoryFields({ kind = 'consigne', text = '', term = '', meaning = '' } = {}, { fixed = false } = {}) {
  const choice = select(KINDS, kind);
  const sentence = el('textarea', { rows: 3, maxLength: LIMITS.text, value: text, spellcheck: true });
  const word = input(term, { maxLength: LIMITS.term }), sense = input(meaning, { maxLength: LIMITS.term });
  const help = el('p', { class: 'help' });
  const sentenceField = field('Phrase à retenir', sentence), wordFields = el('div', { class: 'assistant-memory-words' }, field('Le mot', word), field('Ce qu’il veut dire', sense));
  const paint = () => {
    const vocabulary = choice.value === 'vocabulaire';
    sentenceField.hidden = vocabulary; wordFields.hidden = !vocabulary;
    help.textContent = KINDS.find(item => item.value === choice.value)?.help || '';
  };
  choice.addEventListener('change', paint); paint();
  return {
    element: el('div', { class: 'assistant-memory-fields' }, fixed ? null : field('Type', choice), fixed ? null : help, sentenceField, wordFields),
    focus: () => (choice.value === 'vocabulaire' ? word : sentence).focus(),
    value: () => choice.value === 'vocabulaire' ? { kind: choice.value, text: '', term: word.value.trim(), meaning: sense.value.trim() }
      : { kind: choice.value, text: sentence.value.trim(), term: '', meaning: '' }
  };
}

/** What a memory says, in one line. */
export function memoryLine(item) {
  return el('p', { class: 'assistant-memory-line' }, badge(item.label, item.kind === 'solution' && !item.works ? 'warning' : ''), el('span', { text: item.text }), item.context ? el('small', { class: 'assistant-meta', text: 'Contexte : ' + item.context }) : null);
}

/** Shows what leaves, then forgets it on a second click. Without ids, everything leaves. Returns how many left, or null. */
export async function forget(api, ids = null, signal = undefined) {
  const preview = await api.call(ids ? 'relais.memory.forget.preview' : 'relais.memory.clear.preview', ids ? { ids } : {}, { signal });
  if (signal?.aborted) return null;
  if (!preview.token) return 0;
  const shown = preview.items || [], unreadable = preview.unreadable || 0;
  const content = el('div', { class: 'assistant-memory-forget' },
    el('p', { text: preview.total ? (preview.all ? 'Tout ce qui suit sera effacé de ce poste : ' : 'Sera effacé de ce poste : ') + plural(preview.total, 'élément.', 'éléments.')
      : 'Le fichier de la mémoire sera supprimé de ce poste.' }),
    shown.length ? el('ul', { class: 'assistant-memory-list' }, ...shown.map(item => el('li', {}, memoryLine(item),
      el('p', { class: 'assistant-meta', text: item.pending ? 'En attente de confirmation' : 'Retenu le ' + longDate(item.date) + (item.current ? '' : ' · ancienne version') })))) : null,
    preview.total - unreadable > shown.length ? el('p', { class: 'help', text: 'Et ' + plural(preview.total - unreadable - shown.length, 'autre élément.', 'autres éléments.') }) : null,
    unreadable ? el('p', { class: 'help', text: 'Dont ' + plural(unreadable, 'élément illisible', 'éléments illisibles') + ' : le texte ne peut pas être montré (autre compte Windows, ou fichier abîmé).' }) : null,
    el('p', { class: 'help', text: preview.all ? 'L’effacement est définitif. Exportez d’abord la mémoire pour en garder une copie lisible.'
      : 'L’effacement est définitif : le texte disparaît du fichier, et ce souvenir ne revient pas tout seul.' }));
  return new Promise(resolve => {
    const modal = dialog(preview.all ? 'Tout effacer ?' : 'Oublier ?', content, [{ label: 'Annuler', action: close => close(null) },
      { label: preview.all ? 'Tout effacer' : 'Oublier définitivement', danger: true, action: async close => {
        const result = await api.call('relais.memory.forget', { token: preview.token, confirmed: true });
        close(result.forgotten);
      } }]);
    modal.element.addEventListener('pilot:closed', event => resolve(event.detail ?? null), { once: true });
  });
}
