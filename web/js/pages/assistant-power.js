import { button, confirm } from '../ui.js';

// This is a process lifetime control, independent from installation or removal of weights.
export function assistantPower(api, signal, beforeStop) {
  let sleeping = false, working = false;
  const control = button('Tout décharger', async () => {
    if (working) return;
    if (!sleeping && !await confirm('Décharger les moteurs locaux ?',
      'La question en cours sera interrompue. Le modèle, OpenCode, BGE, le reclasseur et KBZA seront mis en veille. Les fichiers et les conversations restent sur le disque. La prochaine question relancera les moteurs nécessaires.',
      'Tout décharger')) return;
    if (signal.aborted) return;
    const resume = sleeping;
    if (!resume) beforeStop?.();
    working = true;
    label(resume ? 'Reprise…' : 'Déchargement…');
    try {
      // Navigation must not cancel an explicit release that is already in progress.
      const state = await api.call(resume ? 'relais.agent.resume' : 'relais.agent.unload', {});
      sleeping = !!state.sleeping;
    } finally { working = false; paint(); }
  });
  const label = text => { control.querySelector('span').textContent = text; };
  function paint() {
    label(sleeping ? 'Réactiver l’IA' : 'Tout décharger');
    control.title = sleeping ? 'Reprendre les traitements locaux. Une question les réactive aussi.'
      : 'Libérer la mémoire de l’assistant en conservant les modèles sur le disque';
  }
  paint();
  return { control, update(value) { sleeping = !!value; if (!working) paint(); } };
}
