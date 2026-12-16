import { el, card, field, select } from '../ui.js';

const CHOICES = [
  { value: 'auto', label: 'Automatique' },
  { value: 'toujours', label: 'Toujours' },
  { value: 'jamais', label: 'Jamais, le processeur seul' }
];

export function relaisGraphicsCard({ api, signal }) {
  const choice = select(CHOICES, 'auto');
  const state = el('p', { class: 'help', role: 'status' });
  const node = card('Puce graphique',
    field('Utiliser la puce graphique', choice, 'Elle lit et écrit à la place du processeur. Le mode automatique la réserve aux puces assez rapides. Si elle s’arrête, le processeur répond aussitôt.'),
    state);
  node.hidden = true;
  async function run(operation, args = {}) {
    try {
      const status = await api.call('relais.graphics.' + operation, args, { signal });
      if (signal.aborted || !status) return;
      node.hidden = !status.available;
      choice.value = status.use;
      state.textContent = status.active ? 'La puce graphique est en service.'
        : status.use === 'jamais' ? 'Le processeur calcule les réponses.'
        : status.cause ? status.cause + ' Le processeur a pris le relais.'
        : 'Elle servira à la prochaine question.';
    } catch (error) { if (!signal.aborted) state.textContent = error.message || 'L’état de la puce graphique n’a pas pu être lu.'; }
  }
  choice.addEventListener('change', () => run('use', { use: choice.value }));
  return { node, load: () => run('status') };
}
