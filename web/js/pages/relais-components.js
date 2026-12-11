import { el, badge, formatNumber } from '../ui.js';

// Availability belongs to the workstation. Use belongs to one reply and is reported by the host only.
const labels = { meaning: 'BGE · Recherche par le sens', opencode: 'OpenCode · Recherche et lecture', kbza: 'KBZA · Conversations et mémoire',
  rerank: 'Reclasseur · Ordre des sources' };
const states = { skipped: ['Non sollicité', ''], working: ['En cours', 'accent'], used: ['Utilisé', 'success'],
  fallback: ['Repli', 'warning'], stopped: ['Interrompu', 'warning'] };
const count = value => formatNumber(Math.max(0, Number(value) || 0));

// The selected model can be a preserved legacy installation outside the current catalogue.
// An explicit host snapshot wins over a stale catalogue row; older hosts still use that row.
export function selectedAssistantModel(agent) {
  const id = agent?.modelId || agent?.selectedId || agent?.selectedModel?.id;
  if (agent?.selectedModel !== undefined)
    return agent.selectedModel?.id === id && agent.selectedModel?.installed ? agent.selectedModel : null;
  return agent?.models?.find(model => model.installed && model.id === id) || null;
}

export function assistantComponents({ navigate, compact = false } = {}) {
  const node = el('div', { class: 'assistant-components' + (compact ? ' is-compact' : ''), role: 'group', 'aria-label': 'Moteurs de l’assistant' });
  const tiles = {};
  for (const [id, title, setting] of [['meaning', 'BGE', 'assistant-meaning'], ['opencode', 'OpenCode', 'assistant-harness'], ['kbza', 'KBZA', 'assistant-memory'], ['model', 'Modèle local', 'assistant-model']]) {
    const state = el('span', { class: 'assistant-component-state' }), detail = el('span', { class: 'assistant-component-detail' });
    const content = [el('span', { class: 'assistant-component-title', text: title }), state, detail];
    const tile = navigate ? el('button', { type: 'button', class: 'assistant-component' + (compact && id === 'model' ? ' assistant-model-link' : ''), onClick: () => navigate(setting) }, ...content)
      : el('div', { class: 'assistant-component' }, ...content);
    tile.dataset.component = id; tiles[id] = { tile, state, detail }; node.append(tile);
  }
  function set(id, state, detail, tone = '') {
    const item = tiles[id]; item.state.textContent = state; item.detail.textContent = detail; item.tile.dataset.tone = tone;
  }
  function update({ agent, library, harness, documents, kbza, source = 'live', useModel = true } = {}) {
    const selected = selectedAssistantModel(agent);
    const model = source === 'cache' ? (library?.installed ? library.model : selected?.name) : selected?.name;
    const enabled = useModel;
    set('model', !enabled ? 'Rédaction désactivée' : model || (agent ? 'À installer' : 'Lecture de l’état…'),
      !enabled ? 'Les passages des sources sont cités directement.' : model ? 'Rédige à partir des sources retenues.' : 'Choisir le modèle de réponse.', enabled && model ? 'ready' : 'muted');
    const meaning = agent?.meaning, vectors = agent?.vectors || {};
    const meaningInstalled = typeof vectors.installed === 'boolean' ? vectors.installed : !!meaning?.installed;
    const indexState = { paused: 'Indexation en pause', preparing: 'Index en préparation', partial: 'Index partiel', failed: 'Indexation interrompue', unavailable: 'Moteur indisponible' };
    const activeDocuments = (documents?.documents || []).filter(item => item.enabled), passages = activeDocuments.reduce((sum, item) => sum + (item.passages || 0), 0);
    const documentReady = activeDocuments.reduce((sum, item) => sum + (item.indexed || 0), 0);
    const documentJob = documents?.job, indexingDocuments = documentJob?.phase === 'embedding'
      && activeDocuments.some(item => !documentJob.documentId || item.id === documentJob.documentId);
    const documentFailures = activeDocuments.filter(item => item.indexState === 'failed');
    const documentError = documentFailures.length
      ? 'Indexation interrompue pour ' + count(documentFailures.length) + ' document' + (documentFailures.length > 1 ? 's' : '') + '. '
        + (documentFailures.find(item => item.indexDetail)?.indexDetail || '')
      : indexingDocuments && documentJob.state === 'failed' ? documentJob.message || 'Indexation des documents interrompue.' : '';
    const meaningState = !agent ? 'Lecture de l’état…' : !meaning && vectors.installed === undefined ? 'État indisponible' : !meaningInstalled ? 'À installer'
      : vectors.state === 'unavailable' ? indexState.unavailable
        : indexingDocuments && documentJob.state === 'working' ? 'Indexation en cours'
          : indexingDocuments && documentJob.state === 'paused' ? indexState.paused
            : vectors.state === 'paused' || vectors.state === 'preparing' ? indexState[vectors.state]
              : vectors.working ? 'Indexation en cours' : documentReady < passages ? indexState.partial
                : indexState[vectors.state] || 'Disponible';
    const indexed = meaningInstalled && vectors.total ? count(vectors.ready) + ' / ' + count(vectors.total) + ' tickets prêts sur ce poste.' : '';
    const documentIndex = meaningInstalled && passages ? count(documentReady) + ' / ' + count(passages) + ' passages de documents prêts.' : '';
    const meaningDetail = [indexed, documentIndex, vectors.detail || (!meaningInstalled ? 'Retrouve tickets et documents formulés autrement.'
      : indexed || documentIndex ? '' : 'Recherche par le sens ; aucune source indexée sur ce poste.'),
      documentError && documentError.trim() + ' Les tickets et passages déjà prêts restent disponibles.'].filter(Boolean).join(' ');
    set('meaning', meaningState, meaningDetail, meaningInstalled && vectors.state !== 'unavailable' ? 'ready' : 'muted');
    set('kbza', !kbza ? 'Lecture de l’état…' : kbza.unreadable ? 'État indisponible' : !kbza.installed ? 'Pack à compléter'
      : kbza.state === 'preparing' ? 'Préparation en cours' : !kbza.available ? 'À vérifier' : kbza.working ? 'Indexation des échanges' : 'Disponible',
      kbza?.state === 'preparing' ? kbza.message : kbza?.available ? 'Conversations, rappel, consolidation, corrections et oubli. Fonctionne sans modèle de chat.'
        : 'Ouvrir les réglages de mémoire pour vérifier le journal et ses index.', kbza?.available ? 'ready' : 'muted');
    const usable = harness?.available && harness.installed && harness.enabled && !harness.suspended && harness.engineInstalled && harness.modelReady;
    set('opencode', !harness ? 'Lecture de l’état…' : harness.unreadable ? 'État indisponible' : !harness.available ? 'Indisponible' : !harness.installed ? 'À installer'
      : !harness.enabled ? 'Désactivé' : harness.suspended ? 'Suspendu' : !usable ? 'À compléter' : !enabled ? 'Rédaction désactivée' : 'Prêt pour les questions',
      !harness ? 'Son utilisation sera indiquée pour chaque réponse.' : harness.unreadable ? 'Ouvrir les réglages pour vérifier le composant.' : !harness.available ? 'Composant indisponible sur ce poste.'
        : !harness.installed ? 'Organise les recherches et lit tickets et documents avec le modèle.' : !harness.enabled ? 'Activer pour les questions avec le modèle local.'
          : harness.suspended ? 'Relancer depuis les réglages après ses échecs.' : !harness.engineInstalled ? 'Le serveur du modèle manque.'
            : !harness.modelReady ? 'Choisir un modèle compatible installé.' : !enabled ? 'Réactiver le modèle pour lui confier les recherches.'
              : 'Recherche, lit et compte selon la question ; tous les modes.', usable && enabled ? 'ready' : 'muted');
  }
  update();
  return { node, update };
}

export function replyComponents() {
  const node = el('section', { class: 'assistant-components-used', 'aria-label': 'Moteurs de cette réponse', hidden: true });
  let latest = {};
  function update(components, stopped = false) {
    if (components) latest = { ...latest, ...components };
    node.replaceChildren(...Object.entries(labels).filter(([id]) => latest[id] && states[latest[id].state]).map(([id, title]) => {
      const entry = latest[id], state = stopped && entry.state === 'working' ? 'stopped' : entry.state;
      const [label, tone] = states[state];
      return el('div', { class: 'assistant-component-used', dataset: { component: id, state } },
        el('div', { class: 'assistant-row' }, el('strong', { text: title }), badge(label, tone)),
        el('p', { text: state === 'stopped' && entry.state === 'working' ? 'Travail interrompu avant son aboutissement.' : entry.detail || '' }));
    }));
    node.hidden = !node.childElementCount;
    return node;
  }
  return { node, update };
}
