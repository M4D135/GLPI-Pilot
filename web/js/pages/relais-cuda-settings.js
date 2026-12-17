import { el, button, card, toolbar, confirm } from '../ui.js';

export function relaisCudaCard({ api, signal }) {
  const state = el('p', { class: 'help', role: 'status' });
  const result = el('p', { class: 'help' });
  const actions = el('div');
  const node = card('Moteur de génération NVIDIA', state, result, actions);
  node.hidden = true;
  let off, revision = 0;
  async function run(operation, args = {}) {
    const current = ++revision;
    try {
      const status = await api.call('relais.cuda.' + operation, args, { signal });
      if (!signal.aborted && current === revision && status) draw(status);
    } catch (error) { if (!signal.aborted && current === revision) result.textContent = error.message || 'Opération CUDA interrompue.'; }
  }
  async function install() {
    if (await confirm('Télécharger le moteur NVIDIA ?', 'Les deux archives officielles de llama.cpp représentent 662 Mo. Les bibliothèques NVIDIA sont soumises à la licence CUDA. Le pilote NVIDIA doit déjà être installé sur ce poste.', 'Télécharger'))
      await run('install');
  }
  async function remove() {
    if (await confirm('Retirer le moteur NVIDIA ?', 'Les prochaines générations utiliseront le processeur. Les modèles restent disponibles.', 'Retirer')) await run('remove');
  }
  function draw(s) {
    node.hidden = !s.available;
    if (node.hidden) return;
    state.textContent = s.downloading ? 'Réception et vérification des fichiers CUDA…' : s.enabled
      ? 'CUDA0 sélectionné pour la génération et OpenCode. BGE et le reclasseur utilisent le processeur.'
      : s.bundled ? 'CUDA 13.5 est inclus. Son utilisation nécessite un pilote NVIDIA compatible sur ce poste.' : 'CUDA 13.5 est facultatif et son gain sur ce poste reste à mesurer.';
    result.textContent = [s.message, s.last].filter(Boolean).join(' ');
    const controls = s.downloading ? [button('Interrompre', () => run('cancel'))] : [
      ...(s.bundled ? [] : [button(s.removable ? 'Vérifier et réparer' : 'Télécharger (662 Mo)', install)]),
      ...(s.installed || s.enabled ? [button(s.enabled ? 'Revenir au processeur' : 'Essayer CUDA0', () => run('enable', { on: !s.enabled })),
        ...(s.enabled && s.installed ? [button('Réessayer CUDA0', () => run('enable', { on: true }))] : [])] : []),
      ...(!s.bundled && s.removable ? [button('Retirer', remove, { danger: true })] : []),
      button('Actualiser le diagnostic', () => run('status'))
    ];
    actions.replaceChildren(toolbar(...controls),
      button('Licence et notices NVIDIA CUDA', () => api.call('relais.cuda.licence', {}, { signal })));
  }
  async function load() {
    off ??= api.on('relais.cuda.changed', status => {
      if (!signal.aborted && status) { ++revision; draw(status); }
    });
    await run('status');
  }
  return { node, load, dispose: () => off?.() };
}
