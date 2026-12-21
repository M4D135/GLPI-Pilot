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
  const started = performance.now(), startedWall = Date.now(), seen = new Map();
  const current = el('span'), info = el('span', { class: 'assistant-acp-metrics' });
  const title = el('strong', { text: 'OpenCode en direct' });
  const summary = el('summary', {}, title, current, info);
  const trail = el('ol', { class: 'assistant-acp-trail', 'aria-label': 'Étapes de la demande', tabIndex: 0 });
  const notes = el('div', { class: 'assistant-acp-notes', tabIndex: 0, dir: 'auto', role: 'region',
    'aria-label': 'Réflexion du modèle local, non vérifiée' });
  const thoughts = el('section', {},
    el('strong', { text: 'Réflexion du modèle local · non vérifiée' }), notes);
  const stream = el('div', { class: 'assistant-acp-stream' }, trail);
  const latest = el('button', { type: 'button', class: 'assistant-link assistant-acp-latest', hidden: true });
  const node = el('details', { open: expanded, class: 'assistant-acp', 'aria-live': 'off' }, summary, stream, latest);
  let last = '', previous, callAt, toolAt, done = false, thinking = false;
  // Keep the reader's place while they inspect an earlier step. A closed panel
  // or detached thread has no scroll geometry; resume tracking once visible.
  const panels = [trail, notes], paused = new Set();
  const atEnd = element => element.scrollTop + element.clientHeight >= element.scrollHeight - 24;
  function refresh() {
    if (!node.isConnected || !node.open) return;
    for (const element of panels) {
      if (element.clientHeight && !paused.has(element)) element.scrollTop = element.scrollHeight;
    }
    const label = done ? 'Aller à la dernière étape' : 'Revenir au direct';
    if (latest.textContent !== label) latest.textContent = label;
    latest.hidden = paused.size === 0;
  }
  for (const element of panels) element.addEventListener('scroll', () => {
    if (!node.open || !element.clientHeight) return;
    if (atEnd(element)) paused.delete(element); else paused.add(element);
    refresh();
  });
  latest.addEventListener('click', () => {
    const target = paused.has(trail) ? trail : notes;
    paused.clear(); refresh(); target.focus({ preventScroll: true });
  });
  node.addEventListener('toggle', () => {
    if (!done) expanded = node.open;
    if (node.open) refresh();
  });
  function follow(element, add) {
    const bottom = !paused.has(element) && (!element.clientHeight || atEnd(element));
    add();
    if (bottom && node.open && element.clientHeight) element.scrollTop = element.scrollHeight;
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
      const detail = item.detail || states[item.state];
      stage(detail.startsWith(label + ' ') ? detail : label + ' · ' + detail);
    }
  }
  function update({ phase, tool, calls, characters, cpuMs, note }) {
    if (done) return;
    if (phase === 'model.note') {
      if (!note) return;
      if (!thoughts.parentNode) { stream.append(thoughts); refresh(); }
      if (!thinking) { thinking = true; stage('Réflexion reçue du modèle'); }
      follow(notes, () => notes.append(document.createTextNode(note)));
      return;
    }
    const now = performance.now();
    if (phase === 'question.pulse') {
      const parts = [characters ? formatNumber(characters) + ' caractères reçus' :
        toolAt != null ? 'Outil en cours' : thinking ? 'Réflexion reçue' : 'En attente du premier texte'];
      if (calls) parts.push(calls + (calls > 1 ? ' appels d’outil' : ' appel d’outil'));
      if (Number.isFinite(cpuMs)) {
        if (previous && cpuMs >= previous.cpu && now - previous.at > 500) {
          parts.push('CPU cumulé · ' + seconds(cpuMs - previous.cpu) + ' en ' + seconds(now - previous.at));
          info.title = 'Le temps CPU cumule le calcul sur tous les cœurs du processeur.';
        }
        previous = { at: now, cpu: cpuMs };
      }
      info.textContent = parts.join(' · ');
      return;
    }
    if (!Object.hasOwn(phases, phase)) return;
    let text = phases[phase];
    if (phase === 'question.begin') { callAt = now; previous = toolAt = null; thinking = false; info.textContent = info.title = ''; }
    if (phase === 'tool.begin') toolAt = now;
    if (tool) text += ' · ' + tool;
    if (phase === 'question.stop' || phase === 'question.cancelled') {
      if (callAt != null) text += ' · ' + seconds(now - callAt);
      info.textContent = info.title = ''; callAt = toolAt = null;
    } else if (toolAt != null && ['tool.end', 'tool.failed', 'tool.cancelled'].includes(phase)) {
      text += ' · ' + seconds(now - toolAt); toolAt = null;
    }
    stage(text);
  }
  function finish(state, hostElapsedMs = null) {
    if (done) return;
    stage(state);
    title.textContent = 'Activité OpenCode';
    const perfMs = Math.max(0, performance.now() - started);
    const wallMs = Math.max(0, Date.now() - startedWall);
    const uiMs = Math.max(perfMs, wallMs);
    info.dataset.clockState = state === 'Interrompu' ? 'stopped' : state === 'Rédaction interrompue' ? 'error' : 'done';
    info.dataset.elapsedUi = String(Math.round(uiMs));
    if (Number.isFinite(hostElapsedMs) && hostElapsedMs >= 0) {
      info.dataset.elapsedHost = String(Math.round(hostElapsedMs));
      if (Math.abs(uiMs - hostElapsedMs) >= 5000) {
        info.textContent = 'Traitement ' + elapsed(hostElapsedMs) + ' · compteur UI ' + elapsed(uiMs);
        info.title = 'Durée mesurée par l’application comparée au temps affiché par l’interface (veille ou reprise possible).';
      } else {
        info.textContent = elapsed(hostElapsedMs);
        info.title = 'Durée mesurée par l’application';
      }
    } else {
      info.textContent = elapsed(uiMs);
      info.title = 'Durée totale de la demande';
    }
    done = true;
    // Keep diagnostics available without pushing the finished answer off screen.
    // Closing a finished turn must not change the live preference for the next one.
    if (!node.contains(document.activeElement) && !paused.size) node.open = false;
    refresh();
  }
  return { node, stage, components, update, finish, refresh };
}
