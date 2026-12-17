import { el, badge, formatNumber } from '../ui.js';
import { historyBgeFigures } from '../ticket-history.js';

export const assistantRequirements = 'L’IA conversationnelle exige OpenCode, KBZA complet avec le rappel activé, BGE et le reclasseur. Le modèle attend la préparation de KBZA et la vérification du rappel. Quand un prérequis manque, la rédaction est suspendue et peut être relancée.';

// Availability belongs to the workstation. Use belongs to one reply and is reported by the host only.
const labels = { opencode: 'OpenCode · Recherche et lecture', kbza: 'KBZA · Conversations et mémoire', meaning: 'BGE · Recherche par le sens',
  rerank: 'Reclasseur · Ordre des sources' };
const states = { waiting: ['En attente', ''], unreported: ['Non confirmé', 'warning'], skipped: ['Non utilisé', ''], working: ['En cours', 'accent'], used: ['Utilisé', 'success'],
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
  const caption = el('span', { class: 'assistant-engine-overview' });
  const tiles = {};
  for (const [id, title, setting] of [['meaning', 'BGE', 'assistant-meaning'], ['opencode', 'OpenCode', 'assistant-harness'], ['kbza', 'KBZA', 'assistant-memory'], ['model', 'Modèle local', 'assistant-model'], ['ranking', 'Reclasseur', 'assistant-ranking']]) {
    const state = el('span', { class: 'assistant-component-state' }), detail = el('span', { class: 'assistant-component-detail' });
    const content = [el('span', { class: 'assistant-component-title', text: title }), state, detail];
    const tile = navigate ? el('button', { type: 'button', class: 'assistant-component' + (compact && id === 'model' ? ' assistant-model-link' : ''), onClick: () => navigate(setting) }, ...content)
      : el('div', { class: 'assistant-component' }, ...content);
    tile.dataset.component = id; tiles[id] = { tile, state, detail }; node.append(tile);
  }
  function set(id, state, detail, tone = '') {
    const item = tiles[id]; item.state.textContent = state; item.detail.textContent = detail; item.tile.dataset.tone = tone;
  }
  function update({ agent, library, history, harness, documents, kbza, recall = true, source = 'live' } = {}) {
    if (agent?.sleeping) {
      caption.textContent = 'En veille';
      for (const id of Object.keys(tiles)) set(id, 'En veille', id === 'model'
        ? 'La prochaine question relancera les moteurs nécessaires.'
        : 'Traitement suspendu à votre demande.', 'muted');
      return;
    }
    const ranked = !!agent?.ranking?.installed;
    set('ranking', !agent ? 'Lecture de l’état…' : !ranked ? 'À installer' : agent.rankingIssue ? 'Installé · à vérifier' : 'Installé · activé',
      agent?.rankingIssue || 'Le classement est demandé à chaque question. La réponse précise si des sources ont pu être classées.',
      ranked && !agent?.rankingIssue ? 'ready' : 'muted');
    const selected = selectedAssistantModel(agent);
    const model = source === 'cache' ? (library?.installed ? library.model : selected?.name) : selected?.name;
    const meaning = agent?.meaning, vectors = agent?.vectors || {};
    const meaningInstalled = typeof vectors.installed === 'boolean' ? vectors.installed : !!meaning?.installed;
    const indexState = { paused: 'Indexation en pause', preparing: 'Index en préparation', partial: 'Index partiel', failed: 'Indexation interrompue', unavailable: 'Moteur indisponible' };
    const activeDocuments = (documents?.documents || []).filter(item => item.enabled), passages = activeDocuments.reduce((sum, item) => sum + (item.passages || 0), 0);
    const documentReady = activeDocuments.reduce((sum, item) => sum + (item.indexed || 0), 0);
    const documentJob = documents?.job, indexingDocuments = documentJob?.phase === 'embedding'
      && activeDocuments.some(item => !documentJob.documentId || item.id === documentJob.documentId);
    const jobs = [];
    if (documentJob && ['working', 'paused'].includes(documentJob.state))
      jobs.push((documentJob.state === 'paused' ? 'Documents en attente de reprise' : 'Préparation des documents') +
        (documentJob.total ? ' · ' + documentJob.completed + ' / ' + documentJob.total : '') +
        (documentJob.waiting?.length ? ' · ' + documentJob.waiting.length + ' en file' : ''));
    if (vectors.state === 'paused') jobs.push('Bibliothèque en pause pendant la question ou le verrouillage.');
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
    const indexed = meaningInstalled && vectors.total ? 'Bibliothèque locale · ' + count(vectors.ready) + ' / ' + count(vectors.total) + ' résolutions prêtes.' : '';
    const sync = historyBgeFigures(history, { compact: true });
    const coverage = agent?.titleCoverage;
    const titles = coverage && !sync ? ('Index de titres · ' + count(coverage.indexed) + (coverage.expected == null ? '' : ' / ' + count(coverage.expected))
      + ' titres collectés · ' + count(coverage.embedded) + ' vectorisés' + (coverage.complete ? '' : ' · partiel')
      + (coverage.updatedAt ? ' · ' + new Date(coverage.updatedAt).toLocaleString('fr-FR') : '')
      + ' · ' + [coverage.status === 'all' ? 'tous statuts' : coverage.status, coverage.group, coverage.entity, coverage.dateFrom, coverage.dateTo].filter(Boolean).join(' · ') + '.') : '';

    const documentIndex = meaningInstalled && passages ? count(documentReady) + ' / ' + count(passages) + ' passages de documents prêts.' : '';
    const meaningDetail = [sync && sync + '.', titles, indexed, documentIndex, ...jobs,
      !meaningInstalled ? 'Retrouve tickets et documents formulés autrement.' : vectors.detail && (!sync || vectors.state === 'failed' || vectors.state === 'unavailable')
        ? vectors.detail : indexed || titles || sync || documentIndex ? '' : 'Couverture des index à vérifier.',
      documentError && documentError.trim() + ' Les tickets et passages déjà prêts restent disponibles.'].filter(Boolean).join(' ');
    const contentRunning = sync && history.enabled && history.contentBge?.state === 'running';
    set('meaning', contentRunning && meaningInstalled ? 'Indexation des titres et passages' : meaningState,
      meaningDetail, meaningInstalled && vectors.state !== 'unavailable' ? 'ready' : 'muted');
    set('kbza', !recall ? 'Rappel désactivé' : !kbza ? 'Lecture de l’état…' : kbza.unreadable ? 'État indisponible' : !kbza.installed ? 'Pack à compléter'
      : kbza.state === 'preparing' ? 'Préparation en cours' : !kbza.available ? 'À vérifier' : kbza.working ? 'Indexation des échanges' : 'Disponible',
      !recall ? 'Recherche sans modèle. La conservation reste un choix séparé.' : kbza?.state === 'preparing' ? 'Le modèle attend la préparation de KBZA et la vérification du rappel.' : kbza?.available ? 'Conversations, rappel, consolidation, corrections et oubli. Fonctionne sans modèle de chat.'
        : 'Ouvrir les réglages de mémoire pour vérifier le journal et ses index.', recall && kbza?.available ? 'ready' : 'muted');
    const usable = harness?.available && harness.installed && harness.enabled && !harness.suspended && harness.engineInstalled && harness.modelReady;
    const unavailable = [
      harness && !harness.unreadable && !usable && 'OpenCode',
      kbza && !kbza.unreadable && !kbza.available && kbza.state !== 'preparing' && 'KBZA',
      (vectors.installed === false || vectors.installed == null && meaning?.installed === false || vectors.state === 'unavailable') && 'BGE',
      (agent?.ranking?.installed === false || agent?.rankingIssue) && 'reclasseur'
    ].filter(Boolean);
    const reason = !recall ? 'rappel KBZA désactivé' : unavailable.length ? 'à vérifier · ' + unavailable.join(', ') : '';
    const pending = kbza?.state === 'preparing';
    const ready = model && !reason && !pending && usable && kbza?.available && ranked && meaningInstalled;
    caption.textContent = [model, reason || (pending ? 'En attente de KBZA' : ready ? 'Prêt pour les questions' :
      !model && agent ? 'Modèle à choisir' : 'Vérification des moteurs')].filter(Boolean).join(' · ');
    set('model', model || (agent ? 'À installer' : 'Lecture de l’état…'),
      reason ? 'Rédaction indisponible · ' + reason + '.' : pending ? 'En attente de KBZA et du rappel.'
        : !model ? 'Choisir le modèle de réponse.' : ready ? 'OpenCode peut rédiger après vérification du rappel.' : 'Vérification des moteurs requise.',
      ready ? 'ready' : 'muted');
    set('opencode', !harness ? 'Lecture de l’état…' : harness.unreadable ? 'État indisponible' : !harness.available ? 'Indisponible' : !harness.installed ? 'À installer'
      : !harness.enabled ? 'Activation requise' : harness.suspended ? 'Suspendu' : !usable ? 'À compléter' : 'Prêt pour les questions',
      !harness ? 'Son utilisation sera indiquée pour chaque réponse.' : harness.unreadable ? 'Ouvrir les réglages pour vérifier le composant.' : !harness.available ? 'Composant indisponible sur ce poste.'
        : !harness.installed ? 'Organise les recherches et lit tickets et documents avec le modèle.' : !harness.enabled ? 'Activer pour les questions avec le modèle local.'
          : harness.suspended ? 'Relancer depuis les réglages après ses échecs.' : !harness.engineInstalled ? 'Le serveur du modèle manque.'
            : !harness.modelReady ? 'Choisir un modèle compatible installé.'
              : 'Pilote le modèle local dans chaque mode de raisonnement.', usable ? 'ready' : 'muted');
  }
  update();
  return { node, update, caption };
}

export function replyComponents({ privateTurn = false, recall = true, preparing = false } = {}) {
  const node = el('section', { class: 'assistant-components-used', 'aria-label': 'Moteurs de cette réponse', hidden: true });
  const overview = el('span', { class: 'assistant-engine-overview' });
  let latest = {}, finished = false;
  const searchOnly = () => latest.opencode?.state === 'fallback' && /recherche sans modèle/i.test(latest.opencode.detail || '');
  function update(components, { complete = false, stopped = false } = {}) {
    if (finished) return node;
    finished = complete || stopped;
    if (components) latest = { ...latest, ...components };
    const working = [], attention = [], used = [];
    node.replaceChildren(...Object.entries(labels).map(([id, title]) => {
      const entry = latest[id];
      // Initial host snapshots use skipped until the first call. Only a final receipt
      // can establish that there was nothing to compare or rank.
      const prepared = id === 'meaning' && entry?.state === 'skipped' && entry.texts > 0;
      const vectorized = prepared && /vecteur de la question/i.test(entry.detail || '');
      const waiting = !entry || !Object.hasOwn(states, entry.state) || (!finished && entry.state === 'skipped' && !vectorized);
      const state = waiting || finished && entry.state === 'working'
        ? stopped ? 'stopped' : complete ? 'unreported' : 'waiting' : entry.state;
      let [label, tone] = states[state];
      let detail = entry?.detail || '';
      if (state === 'waiting' && id === 'kbza' && privateTurn) {
        label = 'Hors périmètre'; detail = 'Rappel et conservation désactivés pour cette demande.';
      }
      else if (state === 'waiting' && !recall && id === 'kbza') {
        label = 'Rappel désactivé'; detail = 'La conservation est gérée séparément.';
      }
      else if (state === 'waiting' && !recall && id === 'opencode') {
        label = 'Rédaction indisponible'; detail = 'Le modèle exige le rappel KBZA.';
      }
      else if (state === 'waiting' && preparing && id === 'kbza') detail = 'Le modèle attend la préparation de KBZA et la vérification du rappel.';
      else if (state === 'waiting') detail = 'En attente du compte rendu du moteur.';
      else if (state === 'stopped' && entry?.state !== 'stopped') detail = 'Demande interrompue avant le compte rendu final.';
      else if (state === 'unreported') detail = 'Le moteur n’a transmis aucun compte rendu final.';
      else if (id === 'opencode' && searchOnly()) label = 'Rédaction indisponible';
      else if (vectorized) { label = 'Question vectorisée'; tone = 'accent'; }
      else if (prepared) { label = 'Textes préparés'; tone = 'accent'; }
      else if (id === 'rerank' && state === 'skipped' && /aucune? (source|candidat|passage)/i.test(detail)) label = 'Aucun candidat';
      else if (id === 'kbza' && state === 'skipped' && /aucun (souvenir|passage)/i.test(detail)) label = 'Aucun résultat';
      const name = title.split(' · ')[0];
      if (state === 'working') working.push(name);
      if (tone === 'warning') attention.push(name);
      if (state === 'used') used.push(name);
      return el('div', { class: 'assistant-component-used', dataset: { component: id, state } },
        el('div', { class: 'assistant-row' }, el('strong', { text: title }), badge(label, tone)),
        el('p', { text: detail }));
    }));
    node.hidden = !node.childElementCount;
    overview.dataset.warning = String(attention.length > 0);
    overview.textContent = [
      working.length ? 'En cours · ' + working.join(', ') : '',
      attention.length ? 'À vérifier · ' + attention.join(', ') : '',
      finished && used.length ? 'Utilisé' + (used.length > 1 ? 's' : '') + ' · ' + used.join(', ') : ''
    ].filter(Boolean).join(' / ');
    return node;
  }
  update();
  return { node, overview, update, searchOnly, finish: components => update(components, { complete: true }) };
}
