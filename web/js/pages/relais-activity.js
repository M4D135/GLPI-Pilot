import { el, formatNumber } from '../ui.js';

const phases = {
  'question.wait': 'En attente du moteur local', 'question.begin': 'Préparation du moteur',
  'engine.ready': 'Moteur chargé', 'component.ready': 'OpenCode connecté', 'tools.ready': 'Outils disponibles',
  'question.prompt': 'Demande transmise au modèle', 'question.retry': 'Nouvel essai du modèle',
  'question.continue-search': 'Poursuite de la recherche', 'tool.announced': 'Appel d’outil demandé',
  'tool.begin': 'Appel', 'tool.end': 'Retour', 'tool.failed': 'Échec', 'tool.cancelled': 'Appel annulé',
  'answer.first': 'Premier texte reçu', 'answer.after-tool': 'Rédaction après lecture',
  'question.stop': 'Fin de l’appel au modèle', 'question.cancelled': 'Appel interrompu'
};
const names = { kbza: 'KBZA', meaning: 'BGE', rerank: 'Reclasseur', opencode: 'OpenCode' };
const states = { working: 'en cours', used: 'utilisé', fallback: 'à vérifier' };
const seconds = ms => (ms / 1000).toLocaleString('fr-FR', { maximumFractionDigits: 1 }) + ' s';

// Keep a single node through repaints and navigation. Only the open/closed
// preference survives a new question. No stream text goes to storage.
let expanded = true;
export function openCodeActivity(initial, elapsed) {
  const started = performance.now(), seen = new Map();
  const current = el('span'), info = el('span', { class: 'assistant-acp-metrics' });
  const title = el('strong', { text: 'OpenCode en direct' });
  const summary = el('summary', {}, title, current, info);
  const trail = el('ol', { class: 'assistant-acp-trail', 'aria-label': 'Étapes de la demande', tabIndex: 0 });
  const notes = el('div', { class: 'assistant-acp-notes', tabIndex: 0, dir: 'auto' });
  const thoughts = el('section', { hidden: true },
    el('strong', { text: 'Réflexion du modèle local · non vérifiée' }), notes);
  const node = el('details', { open: expanded, class: 'assistant-acp' }, summary, trail, thoughts);
  node.addEventListener('toggle', () => { expanded = node.open; });
  let last = '', previous, callAt, toolAt, done = false;
  function follow(element, add) {
    const bottom = element.scrollTop + element.clientHeight >= element.scrollHeight - 24;
    add();
    if (bottom) element.scrollTop = element.scrollHeight;
  }
  function stage(text) {
    if (done || !text || last === text) return;
    last = text;
    current.textContent = text;
    follow(trail, () => {
      trail.append(el('li', {}, el('span', { text: elapsed(performance.now() - started) }), el('span', { text })));
      if (trail.childElementCount > 160) trail.firstElementChild.remove();
    });
  }
  stage(initial);
  function components(snapshot) {
    for (const [id, label] of Object.entries(names)) {
      const item = snapshot?.[id];
      if (!item || !states[item.state]) continue;
      const signature = item.state + (item.detail || '');
      if (seen.get(id) === signature) continue;
      seen.set(id, signature);
      stage(label + ' · ' + (item.detail || states[item.state]));
    }
  }
  function update({ phase, tool, calls, characters, cpuMs, note }) {
    if (done) return;
    if (phase === 'model.note') {
      if (!note) return;
      if (thoughts.hidden) { thoughts.hidden = false; stage('Réflexion reçue du modèle'); }
      follow(notes, () => notes.append(document.createTextNode(note)));
      return;
    }
    const now = performance.now();
    if (phase === 'question.pulse') {
      const parts = [characters ? formatNumber(characters) + ' caractères reçus' : 'En attente du premier texte'];
      if (calls) parts.push(calls + (calls > 1 ? ' appels' : ' appel'));
      if (Number.isFinite(cpuMs)) {
        if (previous && cpuMs >= previous.cpu && now - previous.at > 500)
          parts.push('Moteur · ' + seconds(cpuMs - previous.cpu) + ' CPU en ' + seconds(now - previous.at));
        previous = { at: now, cpu: cpuMs };
      }
      info.textContent = parts.join(' · ');
      return;
    }
    if (!Object.hasOwn(phases, phase)) return;
    let text = phases[phase];
    if (phase === 'question.begin') { callAt = now; previous = null; info.textContent = ''; }
    if (phase === 'tool.begin') toolAt = now;
    if (tool) text += ' · ' + tool;
    if (phase === 'question.stop' || phase === 'question.cancelled') {
      if (callAt != null) text += ' · ' + seconds(now - callAt);
      info.textContent = ''; callAt = toolAt = null;
    } else if (toolAt != null && ['tool.end', 'tool.failed', 'tool.cancelled'].includes(phase)) {
      text += ' · ' + seconds(now - toolAt); toolAt = null;
    }
    stage(text);
  }
  function finish(state) {
    if (done) return;
    stage(state);
    title.textContent = 'Activité OpenCode';
    info.textContent = elapsed(performance.now() - started);
    done = true;
  }
  return { node, stage, components, update, finish };
}
