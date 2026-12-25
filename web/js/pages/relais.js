import { openCodeActivity } from './relais-activity.js';
import { el, button, confirm as confirmAction, icon, badge, formatDate, formatNumber, isSimulation } from '../ui.js';
import { openPilot, pilotIntent } from './relais-pilot.js';
import { openRelaisFiles, workshopIntent } from './relais-files.js';
import { incidentDraft, ticketDraftEditor } from './relais-ticket-draft.js';
import { showActivity } from '../assistant-activity.js';
import { openLibraryTicket } from '../library-ticket.js';
import { hasGlpiScope, ticketFigures, watchTicketTotal } from '../ticket-total.js';
import { watchTicketHistory, historyFigures, historyBgeFigures } from '../ticket-history.js';
import { AWAKE, assistantEngines, readPreference, savePreference, readGenerationPreference, saveGenerationPreference } from '../assistant-preferences.js';
import { relaisGenerationControls, generationLabel } from './relais-generation.js';
import { relaisMemory } from './relais-memory.js';
import { assistantPower } from './assistant-power.js';
import { assistantComponents, assistantRequirements, replyComponents, selectedAssistantModel } from './relais-components.js';
import { openRelaisDocuments, openRelaisDocument, recordGuideUse, clearGuideUsage } from './relais-documents.js';
import { relaisConversations, conversationSourceCard, guardResumption, branchMessage } from './relais-conversations.js';
import { relaisJournal } from './relais-journal.js';
import { compareEvidence, isRemedy, whyNearby, writtenSource } from './relais-evidence.js';
import { turnEstimate, recordTiming, assistantQueue } from './relais-work.js';
import { readPastedPictures } from './assistant/image.js';

// The Assistant page: one conversation thread over GLPI in real time or over the tickets kept on this workstation.
// The page only shows and asks; the model, the source and the test bench are set in Réglages › Assistant.
const MAX_MESSAGES = 80, SHOWN_SOURCES = 4;
// The host forgets a live conversation after 20 minutes without use: the next question starts afresh a little before.
const LIVE_IDLE = 19 * 60 * 1000;
const LIMITS = { live: 2000, cache: 600 };
const DOUBT = 'À vérifier : ne figure pas dans les sources';
const SOURCE_LABELS = { live: 'GLPI en direct', cache: 'Fiches conservées hors connexion' };

// One conversation for the running application. Its thread element is kept, so leaving the page and coming back
// shows it unchanged; a profile change reloads the interface and so starts a new one.
const chat = {
  // The last exchange over the kept tickets, as the host gave it: it goes back with the next question, and nothing else keeps it.
  thread: null, source: '', installation: '', id: crypto.randomUUID(), liveId: '', livePermissions: null, liveRevision: null, liveUsed: 0, asked: [], exchange: null,
  pending: null, preview: null, draft: null, incident: null, sending: false, readOnly: false, title: '', scope: new AbortController()
};
// The page that shows the conversation now. Controls kept in the thread read it when they are used.
const env = { api: null, state: null, navigate: null, signal: null, user: false, agent: null, library: null, harness: null, documents: null, kbza: null, installations: [], page: null };
const memory = relaisMemory({ env, control });
const remembers = () => readPreference('memory') === 'on';
const learns = () => keepsHistory() && readPreference('learning') === 'on';
const keepsHistory = () => readPreference('history') === 'on';
const documentsEnabled = () => !env.user && readPreference('documents') === 'on';
const hasDocuments = () => documentsEnabled() && (env.documents
  ? (env.documents.documents || []).some(item => item.enabled && item.passages > 0) : !!env.library?.documentsAvailable);
// Where the memory was spoken to: the host knows the sources of a live conversation, and reads again those of the kept tickets.
function place(source) {
  return source === 'live' ? { source, conversationId: chat.liveId, installation: env.agent?.installation || '' }
    : { source, conversationId: chat.id, installation: chat.installation, cited: (chat.exchange?.said || []).slice(-8) };
}

const plural = (count, one, many) => formatNumber(count) + ' ' + (count > 1 ? many : one);
const moment = value => {
  const date = new Date(value), day = date.toDateString() === new Date().toDateString() ? '' : 'le ' + date.toLocaleDateString('fr-FR', { day: 'numeric', month: 'long' }) + ' ';
  return Number.isNaN(date.getTime()) ? '' : day + 'à ' + date.toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
};
const reduced = () => document.documentElement.dataset.motion === 'reduce';
function shortDate(value) {
  const date = value ? new Date(value) : null;
  return date && !Number.isNaN(date.getTime()) ? new Intl.DateTimeFormat('fr-FR', { dateStyle: 'medium' }).format(date) : '';
}
function hostOf(url) { try { return new URL(url).host || url; } catch { return url; } }
function elapsed(ms) {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  return seconds < 60 ? seconds + ' s' : Math.floor(seconds / 60) + ' min ' + String(seconds % 60).padStart(2, '0') + ' s';
}

// Only a search cut short by a budget or a repeated move deserves a visible line: the answer may be incomplete.
function stopNote({ stopReason, toolsUsed, toolBudget }) {
  if (stopReason === 'steps') return `Recherche arrêtée après ${toolsUsed} opérations : limite de ${toolBudget} opérations de ce mode de raisonnement. La réponse peut être incomplète.`;
  if (stopReason === 'time') return 'La recherche a atteint sa limite de temps. La réponse utilise les sources déjà lues et peut être incomplète.';
  if (stopReason === 'loop') return 'Recherche arrêtée : le modèle a proposé de répéter la même opération. La réponse s’appuie sur les observations déjà faites.';
  return '';
}
const LIVE_STOPS = {
  finish: 'Le modèle a jugé les observations suffisantes.', done: 'Recherche terminée.', clarify: 'Une précision est nécessaire.',
  workspace: 'Une vue de GLPI-AIPilot répond mieux à la demande.', conversation: 'Réponse sans consulter GLPI.',
  'invalid-plan': 'Le modèle n’a pas proposé d’opération exploitable ; la réponse s’appuie sur les observations faites.'
};

// ----- Thread -----
function operatorMessage(text) {
  return el('article', { class: 'assistant-msg is-operator', 'aria-label': 'Question' }, el('div', { class: 'assistant-bubble' }, el('p', { text })));
}
function assistantMessage() {
  const bubble = el('div', { class: 'assistant-bubble' });
  const node = el('article', { class: 'assistant-msg is-assistant', 'aria-label': 'Réponse de l’assistant' },
    el('span', { class: 'assistant-avatar', 'aria-hidden': 'true' }, icon('spark')), bubble);
  return { node, bubble };
}
function append(...nodes) {
  chat.thread.append(...nodes);
  while (chat.thread.childElementCount > MAX_MESSAGES) chat.thread.firstElementChild.remove();
  env.page?.paint();
}
function invalidatePreview() {
  const old = chat.preview; if (!old) return;
  chat.preview = null; old.button.disabled = true; old.status.textContent = 'Aperçu retiré.';
  void env.api?.call('workplace.actions.invalidate', { token: old.token }).catch(() => {});
}
function retireDraft() { chat.draft?.retire(); chat.draft = null; }
function resetContext({ keepHistory = false } = {}) {
  invalidatePreview(); retireDraft();
  chat.liveId = ''; chat.livePermissions = null; chat.liveRevision = null; chat.incident = null; chat.asked = []; chat.exchange = null; chat.id = crypto.randomUUID();
  chat.resumedSubject = ''; chat.branchRefs = null; chat.isolated = false;
  chat.readOnly = false; chat.title = ''; if (!keepHistory) env.page?.history?.setSelected('');
  proofReturn = null; latestCorrection = null; chat.scope.abort(); chat.scope = new AbortController();
}
const activity = (state = 'idle') => showActivity(state, 'relais');
function stopPending(reason) {
  if (!chat.pending) return;
  chat.pending.reason = reason; chat.pending.controller.abort();
}
// The page can disappear while a question is running. Only a change of access or data scope retires the thread.
export function clearRelaisContext() {
  if (!chat.thread) return;
  clearGuideUsage();
  activity(); stopPending('context'); resetContext(); chat.thread.replaceChildren();
  chat.isolated = false;
  const draft = document.getElementById('assistant-input');
  if (draft) draft.value = '';
  env.page?.paint();
}
function questionScope(session) {
  const profile = session?.profile;
  return JSON.stringify([session?.revision, session?.installation, session?.account, session?.sourceId, session?.accountScope, session?.entityScope, profile?.active, profile?.assigned, !!profile?.canConfigure,
    [...(profile?.choices || [])].sort(), !!session?.testMode]);
}
function watchQuestion(api, pending) {
  // Subscribe once per question, including while its thread is detached. Never replay a question on return.
  const receive = fn => event => {
    if (chat.pending === pending && !pending.controller.signal.aborted && event?.requestId === pending.requestId) fn(event);
  };
  const off = [
    api.on('relais.opencode', receive(event => pending.viewer?.update(event))),
    api.on('relais.agent.progress', receive(event => {
      pending.coverage?.update(event);
      if (event.label && pending.step.textContent !== event.label) {
        pending.viewer?.stage(event.label); pending.step.textContent = event.label; pending.phaseAt = performance.now();
      }
    })),
    api.on('relais.answer.text', receive(event => pending.show(event.text || ''))),
    api.on('relais.answer.early', receive(event => pending.early(event.text || '', event.quoted === true))),
    api.on('relais.components', receive(event => { pending.components.update(event.components); pending.viewer?.components(event.components); })),
    api.on('relais.scope.changed', receive(() => {
      clearRelaisContext();
      void env.page?.history?.clearSearch?.();
    })),
    api.on('session.changed', session => { if (questionScope(session) !== pending.scope) clearRelaisContext(); }),
    api.on('relais.chat.changed', () => { if (!env.page) clearRelaisContext(); })
  ];
  const onClear = event => {
    if (!env.page && event.detail?.source === chat.source && event.detail?.installation === place(chat.source).installation)
      clearRelaisContext();
  };
  const onClose = () => stopPending('stop');
  window.addEventListener('pilot:kbza-space-cleared', onClear);
  window.addEventListener('pagehide', onClose);
  return () => {
    for (const unsubscribe of off) unsubscribe();
    window.removeEventListener('pilot:kbza-space-cleared', onClear);
    window.removeEventListener('pagehide', onClose);
  };
}
function newConversation() {
  if (chat.sending) return;
  stopPending('stop'); resetContext(); chat.thread.replaceChildren();
  env.page?.paint(); env.page?.focus();
  void env.page?.history?.refresh();
}
function switchSource(source, { note = true } = {}) {
  if (source === chat.source || chat.pending || chat.sending) return;
  chat.source = source; resetContext(); env.kbza = null;
  if (!env.user) void env.page?.refreshComponents();
  if (note && chat.thread.childElementCount) append(el('p', { class: 'assistant-divider', text: 'Source : '
    + (source === 'cache' && hasDocuments() ? 'Tickets et documents hors connexion' : SOURCE_LABELS[source]) + '. Les questions suivantes repartent de zéro.' }));
  env.page?.paint();
  void env.page?.history?.refresh();
}

// The previous questions of this source give the context of a follow-up, as the host accepts it (600 characters).
function previousQuestions() {
  const two = chat.asked.slice(-2).join('\n');
  return two.length <= LIMITS.cache ? two : chat.asked.at(-1) || '';
}
// A new GLPI relevé or a long pause ends the live conversation on the host: say so before the next question.
function freshLiveContext() {
  if (!chat.liveId) return;
  const revision = env.state.session?.revision;
  const reason = revision !== chat.liveRevision ? 'Le relevé GLPI a changé : la conversation en direct repart de zéro.'
    : Date.now() - chat.liveUsed > LIVE_IDLE ? 'Plus de 20 minutes sans question : la conversation en direct repart de zéro.' : '';
  if (!reason) return;
  invalidatePreview(); retireDraft(); chat.liveId = ''; chat.livePermissions = null; chat.liveRevision = null; chat.incident = null;
  append(el('p', { class: 'assistant-divider', text: reason }));
}

function draftEditor(draft, conversationId) {
  return ticketDraftEditor({ api: env.api, signal: chat.scope.signal, installation: env.agent?.installation || '', conversationId,
    draft, canCopy: !env.user, hold: busy => { chat.sending = busy; env.page?.paint(); } });
}
// An explicit request for a new ticket opens local fields, never an action on an existing GLPI ticket.
function openRequest(incident = chat.incident) {
  if (env.user || chat.source !== 'live' || chat.pending || chat.sending || !env.page?.ready()) return false;
  // A slow CPU turn may outlive the host conversation. Keep only the fixed
  // labels from the selected incident, never an expired ID or a changed scope.
  const changed = chat.liveId && chat.liveRevision !== env.state.session?.revision;
  freshLiveContext();
  if (changed) incident = null;
  invalidatePreview();
  if (!chat.draft?.editing) {
    retireDraft();
    const reply = assistantMessage();
    chat.draft = draftEditor(incident || incidentDraft(''), chat.liveId);
    reply.bubble.append(el('p', { class: 'assistant-note', text: 'Complétez le brouillon sans données sensibles. La création nécessite un aperçu puis votre confirmation.' }),
      el('div', { class: 'assistant-action' }, chat.draft.element));
    append(operatorMessage('Créer une demande'), reply.node);
  }
  chat.draft.open();
  env.page.settle(chat.draft.element.closest('.assistant-msg'));
  return true;
}
function send(question, options = {}) {
  const text = String(question ?? '').trim();
  if (!text || chat.pending || chat.sending || !env.page?.ready()) return false;
  if (text.length > LIMITS[chat.source]) { env.page.hint(`La question dépasse ${formatNumber(LIMITS[chat.source])} caractères.`); return false; }
  if (!options.correcting && !options.plain && latestCorrection?.current()) {
    // Alone or followed by the right answer, it opens the correction. A question, or what happened after a try, is asked as usual.
    const feedback = /^(?:non[, ]+)?(?:(j['’ ]ai déjà essayé)|c['’ ]?est pas bon|c pas bon|ce n['’ ]est pas bon|(?:ce|le) ticket ne correspond pas)(?:[ !?.]*|\s*([:–—,-])\s*(.+))$/iu.exec(text);
    const told = feedback?.[3] || '', asks = /\?\s*$/.test(told) || !!feedback?.[1] && !!told && feedback[2] !== ':';
    if (feedback && !asks && latestCorrection.open(told)) return 'correction';
  }
  if (!env.user && !options.correcting && chat.liveId && chat.source === 'live' && /^(?:suite|continuer|reprendre la recherche|continuer la recherche)$/i.test(text))
    options = { ...options, continuing: true, resumeAccepted: true };
  if (!env.user && !options.correcting && !options.only && !options.branch) {
    const restriction = writtenSource(text);
    if (restriction === 'conflict') { env.page.hint('Deux restrictions de sources sont incompatibles. Choisissez les sources de la demande.'); return false; }
    if (restriction) options = { ...options, only: restriction };
  }
  if (!env.user && !options.only && !options.withoutMemory && !options.omitMemory && !options.resumeAccepted
      && guardResumption({ chat, text, signal: env.signal, onContinue: () => { if (send(text, { ...options, resumeAccepted: true })) env.page?.prepare('', ''); },
        onFresh: () => { newConversation(); if (send(text, { ...options, withoutMemory: true })) env.page?.prepare('', ''); } })) return false;
  if (!env.user && !options.continuing && (options.only || options.withoutMemory || options.omitMemory || chat.isolated)) {
    resetContext(); chat.isolated = !!(options.only || options.withoutMemory || options.omitMemory);
  }
  if (chat.source === 'live') {
    const creation = /^(?:merci de |peux-tu |pouvez-vous )?cr[ée]e[rz]? (?:une (?:nouvelle )?demande|un (?:nouveau )?(?:ticket|incident))(?:\s*:\s*(.+))?\s*[.!?]?$/i.exec(text.replace(/\s+/g, ' '));
    if (!env.user && !options.correcting && creation) return openRequest(creation[1] ? incidentDraft(creation[1]) : chat.incident);
    freshLiveContext();
    if (!creation || creation[1]) chat.incident = incidentDraft(creation?.[1] || text, chat.incident);
  }
  invalidatePreview(); retireDraft();
  const reply = assistantMessage();
  append(operatorMessage(options.display || text), reply.node);
  void run({ ...options, text, source: chat.source }, reply);
  env.page?.settle(reply.node);
  return true;
}
// Retrying the last reply reuses its place; an older one asks again at the end of the thread.
function retry(request, reply) {
  if (chat.pending || chat.sending) return;
  if (reply.node === chat.thread.lastElementChild && request.source === chat.source && env.page?.ready()) {
    if (request.source === 'live') freshLiveContext();
    if (reply.node === chat.thread.lastElementChild) { reply.node.classList.remove('is-error'); void run(request, reply); return; }
  }
  send(request.text, request);
}

// A count is meaningful only for this question. Never infer a ticket count from
// a log line, a tool call, the active dashboard or a potentially overlapping filter.
function progressCoverage() {
  const node = el('div', { class: 'assistant-progress-coverage', hidden: true, role: 'group', 'aria-label': 'Consultation GLPI en cours' });
  const latest = {};
  function update(event) {
    if (![event.read, event.contentCompared, event.contentTextCandidates].some(Number.isSafeInteger)) return;
    for (const key of ['read', 'searches', 'closedRead', 'activeRead', 'administrativeClosures', 'historyResolutions', 'reusedDetails',
      'contentCompared', 'contentCandidates', 'contentSolutions', 'contentTextCandidates', 'contentOverlap'])
      if (Number.isSafeInteger(event[key]) && event[key] >= 0) latest[key] = event[key];
    const metric = (key, singular, pluralLabel) => {
      const value = latest[key];
      return el('span', {}, el('strong', { text: formatNumber(value) }), ' ' + (value > 1 ? pluralLabel : singular));
    };
    const items = [];
    if (latest.contentCompared > 0) {
      items.push(metric('contentCompared', 'passage de fiche comparé par BGE', 'passages de fiches comparés par BGE'));
      if (latest.contentCandidates != null) items.push(metric('contentCandidates', 'candidat BGE', 'candidats BGE'));
      if (latest.contentSolutions > 0) items.push(metric('contentSolutions', 'candidat BGE issu d’une résolution', 'candidats BGE issus de résolutions'));
    }
    if (latest.contentTextCandidates > 0) {
      items.push(metric('contentTextCandidates', 'candidat par mots', 'candidats par mots'));
      if (latest.contentOverlap > 0) items.push(metric('contentOverlap', 'candidat commun aux deux recherches', 'candidats communs aux deux recherches'));
    }
    if (latest.searches != null) items.push(metric('searches', 'recherche GLPI', 'recherches GLPI'));
    if (latest.read != null) items.push(metric('read', 'fiche relue', 'fiches relues'));
    if (latest.read > 0) {
      if (latest.closedRead != null) items.push(metric('closedRead', 'résolue ou close', 'résolues ou closes'));
      if (latest.activeRead != null) items.push(metric('activeRead', 'active', 'actives'));
      if (latest.historyResolutions) items.push(metric('historyResolutions', 'résultat dans l’historique', 'résultats dans l’historique'));
      if (latest.administrativeClosures) items.push(metric('administrativeClosures', 'clôture écartée', 'clôtures écartées'));
      if (latest.reusedDetails) items.push(metric('reusedDetails', 'fiche réutilisée', 'fiches réutilisées'));
    }
    node.replaceChildren(...items); node.hidden = items.length === 0;
  }
  return { node, update };
}

async function run(request, reply) {
  const controller = new AbortController(), requestId = crypto.randomUUID();
  // The host names each step; the text then grows above it.
  const step = el('span', { class: 'assistant-step', text: 'Je lis votre message' });
  const clock = el('span', { class: 'assistant-elapsed', role: 'timer', 'aria-live': 'off', text: '0 s' });
  // A retry or a continuation may narrow the permissions of the original request, never widen them.
  const isolated = !!(request.only || request.withoutMemory || request.branch);
  const prior = request.permissions || (request.continuing ? chat.livePermissions || { recall: false, history: false } : {});
  const recall = !isolated && prior.recall !== false && remembers();
  const history = (!isolated || !!request.branch) && !request.omitMemory && prior.history !== false && keepsHistory();
  const learn = !isolated && history && prior.learn !== false && learns();
  request.permissions = { recall, history, learn };
  const preparing = recall && env.kbza?.state === 'preparing';
  if (!recall) step.textContent = 'Recherche sans modèle · rappel KBZA désactivé';
  else if (preparing) step.textContent = 'En attente de la préparation de KBZA…';
  const components = replyComponents({ privateTurn: !recall && !history, recall, preparing });
  const engineLabel = el('span', { text: 'Moteurs de la demande' });
  const summary = el('summary', {}, engineLabel, components.overview);
  const technical = el('details', { class: 'assistant-engine-summary' }, summary, components.node);
  const viewer = env.user || request.only ? null : openCodeActivity(step.textContent, elapsed);
  const componentNodes = (pending = false) => {
    if (!pending && components.searchOnly()) { engineLabel.textContent = 'Rédaction indisponible'; technical.dataset.searchOnly = 'true'; }
    return [pending || !components.node.hidden ? technical : null, viewer?.node].filter(Boolean);
  };
  reply.node.classList.add('is-pending'); reply.node.setAttribute('aria-busy', 'true');
  const coverage = !env.user && request.source === 'live' && !request.only ? progressCoverage() : null;
  const background = env.user ? null : el('small', { class: 'assistant-long-task', hidden: true,
    text: 'Vous pouvez consulter une autre rubrique. Gardez l’application ouverte pour que la recherche continue.' });
  const progress = el('div', { class: 'assistant-progress' },
    el('span', { class: 'assistant-dots', 'aria-hidden': 'true' }, el('i'), el('i'), el('i')), step, clock, coverage?.node, background);
  reply.bubble.replaceChildren(progress, ...componentNodes(true));
  const writing = el('div', { class: 'assistant-written is-writing' });
  // Under strict evidence a model that writes shows nothing while it writes: the passages found are shown first, then the answer replaces them.
  const earlyLabel = el('p', { class: 'assistant-early-label', text: 'Premiers éléments · vérification en cours' });
  const earlyBlock = el('div', { class: 'assistant-early' }, earlyLabel);
  // What the sources say, word for word, stays after « Arrêter ». A count that is not final does not, nor what the application takes back.
  let quoted = '';
  const early = (text, verbatim = false) => {
    if (verbatim || !text) quoted = text;
    if (!text) { earlyBlock.remove(); return; }
    earlyBlock.replaceChildren(earlyLabel, ...answerBlocks(text));
    if (!earlyBlock.parentNode) reply.bubble.insertBefore(earlyBlock, writing.parentNode ? writing : null);
    env.page?.follow(reply.node);
  };
  const show = text => {
    if (!text) { writing.remove(); early(''); return; }
    writing.replaceChildren(...answerBlocks(text));
    if (!writing.parentNode) reply.bubble.append(writing);
    earlyBlock.remove();
    env.page?.follow(reply.node);
  };
  const { api, state } = env, signal = controller.signal;
  const estimate = !env.user && request.source === 'live' && !request.only ? turnEstimate(env.agent) : '';
  if (estimate) technical.append(el('small', { class: 'assistant-estimate', text: estimate }));
  const startedPerf = performance.now(), startedWall = Date.now();
  chat.pending = { controller, requestId, reply, step, clock, show, early, components, viewer, coverage, background, recall,
    started: startedPerf, startedWall, lastTickPerf: startedPerf, lastTickWall: startedWall, sleepDetected: false,
    scope: questionScope(state.session), reason: '' };
  let hostElapsedMs = null;
  activity('working');
  function draftingFailed(result) {
    if (!result?.draftIssue) return false;
    reply.node.classList.add('is-error');
    const liveTech = request.source === 'live' && canInspectReadings() && !signal.aborted &&
      chat.pending?.requestId === requestId && chat.pending.scope === questionScope(env.state.session);
    const receipt = liveTech ? liveReceipt(result) : null;
    const leads = liveTech && result.readingsVerified === true && result.conversationId ? draftObservations(result) : [];
    const excerpts = leads.length ? unconfirmedLeads(leads, ({ source }, number) =>
      liveCard(source, number, result.conversationId, result.observedAt, '', true)) : null;
    const unavailable = !liveTech || leads.length ? '' : result.consultation?.read > 0
      ? 'Les fiches ont été consultées, mais aucun extrait vérifiable ne peut être affiché dans cette session. Précisez le symptôme ou le message d’erreur pour cibler la prochaine recherche.'
      : 'Aucun extrait de ticket vérifiable pour cette demande. Vous pouvez préciser le symptôme ou relancer la recherche.';
    // The user's screen shows nothing but published, host-verified FAQ articles: no ticket, no document, no lead.
    const faq = env.user && request.source === 'live' && !signal.aborted &&
      chat.pending?.requestId === requestId && chat.pending.scope === questionScope(env.state.session)
      ? (result.sources || []).filter(source => source.verifiedSolution === true && !source.ticketId && !source.url
          && source.label?.startsWith('FAQ GLPI · ')).slice(0, 4) : [];
    const published = faq.length ? sourcesBlock(faq.map((source, index) =>
      liveCard(source, index + 1, result.conversationId, result.observedAt, ''))) : null;
    // Keep only a current, independently verified live context. A drafting
    // failure is not a failed search, and the next clarification must not
    // detach from the incident that yielded these authorized readings.
    if (leads.length) {
      chat.livePermissions = { ...request.permissions, recall: recall && !request.omitMemory };
      chat.liveId = result.conversationId;
      chat.liveRevision = state.session?.revision;
      chat.liveUsed = Date.now();
    }
    const nextDetail = leads.length
      ? 'Les extraits relus restent disponibles comme pistes. Si aucune ne correspond, précisez le symptôme ou le message d’erreur dans ce fil.'
      : unavailable;
    reply.bubble.replaceChildren(...componentNodes(),
      el('strong', { text: published ? 'Articles de la FAQ trouvés' : leads.length ? 'Pistes GLPI disponibles' : 'Rédaction indisponible' }),
      ...(leads.length ? [el('details', { class: 'assistant-trace' }, el('summary', { text: 'Pourquoi la synthèse n’a pas été affichée' }),
        el('p', { class: 'assistant-meta', text: result.draftIssue }))] : [el('p', { class: 'assistant-error', text: result.draftIssue })]),
      ...failedNote(published ? 'L’assistant n’a pas pu rédiger de réponse. Ces articles publiés peuvent aider.' : nextDetail),
      suggestions([...(leads.length ? [{ label: 'Préciser le symptôme', run: () => {
          if (chat.thread.contains(reply.node) && chat.source === 'live') env.page?.focus();
        } }] : []),
        { label: 'Relancer la recherche et la rédaction', run: () => retry(request, reply) },
        ...(liveTech && !request.only && chat.incident?.description ? [createRequestAction()] : [])]),
      ...(published ? [] : receipt ? [receipt] : []),
      ...(published ? [] : excerpts ? [excerpts] : []),
      ...(published ? [published] : []),
      ...(result.memory?.length ? [recallNotes(result, request)] : []));
    return true;
  }
  function modelLabel(result) {
    if (!result?.modelDraft) return [];
    return [el('p', { class: 'assistant-label', text: result.modelExplanation
      ? 'Synthèse du modèle local · OpenCode et KBZA · à vérifier dans les sources'
      : 'Réponse du modèle local · OpenCode et KBZA' })];
  }
  const unwatch = watchQuestion(api, chat.pending);
  env.page?.paint();
  // A message taken for a word to the memory may be asked as it is.
  const plain = { ...(request.plain ? { plain: true } : {}), ...(request.search ? { search: true } : {}) }, ask = () => send(request.text, { display: request.display, plain: true });
  const scopeOptions = {
    ...assistantEngines(recall), history, learn,
    ...(isolated || request.omitMemory || request.continuing ? { plain: true } : {}),
    ...(request.branch ? { branchRefs: chat.branchRefs } : {}),
    ...(request.only || request.continuing ? { documents: false, sheets: false } : {}),
    ...(request.omitMemory ? { omitMemory: request.omitMemory } : {}),
    ...(request.correcting ? { correction: true } : {})
  };
  try {
    if (!env.user && request.only === 'documents') {
      const result = await api.call('relais.documents.query', { question: request.text }, { signal });
      signal.throwIfAborted();
      recordGuideUse({ sources: result.sources.map(document => ({ document })) }, request.text);
      const cards = result.sources.map((item, i) => documentCard(item, i + 1));
      reply.bubble.replaceChildren(el('p', { class: 'assistant-answer', text: cards.length
        ? 'Documents de ce poste · extraits trouvés sans modèle' : 'Recherche sans modèle. Aucun extrait correspondant dans les documents de ce poste.' }));
      if (cards.length) {
        reply.bubble.append(sourcesBlock(cards));
        const check = compareEvidence({ sources: result.sources.map(document => ({ document })) }, request.text, { cards, refChip, control });
        if (check) reply.bubble.append(check.node);
      }
      return;
    }
    if (request.source === 'cache') {
      let result = await api.call('library.relais.ask', { installation: chat.installation, question: request.text, previous: previousQuestions(),
        thread: chat.exchange, sheets: readPreference('sheets') === 'on', broad: !!request.broad,
        documents: documentsEnabled(), ...plain, conversationId: chat.id, historyConversationId: chat.id, requestId, ...reasoning(), ...readGenerationPreference(), ...scopeOptions }, { signal });
      if (signal.aborted) throw new DOMException('Interrompu', 'AbortError');
      // What speaks to the memory is neither a question nor a part of the exchange.
      components.finish(result.components);
      if (draftingFailed(result)) return;
      if (result.mode === 'memory') { reply.bubble.replaceChildren(...componentNodes(), ...memory.reply(result, { ...place('cache'), answer: chat.exchange?.answer || '' }, ask)); return; }
      // A search gives the context of the next question. Courtesy leaves the exchange as it was: a question asked after « merci »
      // still concerns the previous answer.
      if (result.mode !== 'chat' && result.mode !== 'describe') { chat.asked.push(request.text); if (chat.asked.length > 6) chat.asked.shift(); }
      if (result.thread) chat.exchange = result.thread;
      if (!env.user && documentsEnabled() && !request.only) recordGuideUse(result, request.text);
      if (!env.user && !result.sources?.length && !result.points?.length && !result.similar?.length && !['chat', 'describe', 'memory'].includes(result.mode))
        result = { ...result, notice: [result.notice, 'Recherche locale uniquement. Une absence dans l’index de ce poste ne permet pas de conclure sur GLPI.'].filter(Boolean).join(' ') };
      const local = localReply(result, request, reply);
      if (!env.user && result.points?.length) {
        const cards = local.flatMap(part => [...(part.querySelectorAll?.('.assistant-source') || [])]);
        const saved = new Map((result.sources || []).map(s => [s.key, s]));
        const sources = result.points.map(point => {
          const s = saved.get(point.sourceKey);
          if (point.document) return { document: point.document };
          return s?.ticket ? { ...s, ticketId: s.ticket.id, label: '#' + s.ticket.id + ' · ' + s.title, archived: true } : {};
        });
        const check = compareEvidence({ sources }, request.text, { cards, refChip, control });
        if (check?.conflict) {
          for (let i = local.length - 1; i >= 0; i--) {
            if (local[i]?.matches?.('.assistant-written, .assistant-lead, .assistant-memory')) local.splice(i, 1);
          }
          local.unshift(check.node);
        } else if (check) local.push(check.node);
      }
      reply.bubble.replaceChildren(...componentNodes(), ...(result.modelDraft ? [] : failedNote(result.notice)), ...failedNote(result.historyNotice), ...modelLabel(result), ...local, ...generationNote(result),
        ...[memory.learning?.(result.learning, place('cache')), judged(result)].filter(Boolean));
    } else {
      const agent = env.agent || {};
      let action = env.user || isolated || request.continuing || request.correcting || request.omitMemory ? { state: 'search' } : await api.call('library.relais.action.prepare', { question: request.text, installation: agent.installation,
        conversationId: chat.liveId, inspectOpen: !!request.inspectOpen, expectedTicketId: request.expectedTicketId || '', memory: recall, ...plain }, { signal });
      signal.throwIfAborted();
      let answer = null;
      if (action.state === 'search') {
        const args = { question: request.text, audience: audience(), conversationId: chat.liveId, historyConversationId: chat.id, sheets: readPreference('sheets') === 'on', documents: documentsEnabled(), ...readGenerationPreference(), ...plain, ...scopeOptions, requestId };
        if (!env.user) Object.assign(args, { modelId: agent.modelId || agent.selectedId || '', reasoning: readPreference('reasoning'), decisionMode: readPreference('decision') });
        answer = await api.call('relais.agent.ask', args, { signal });
        if (signal.aborted) throw new DOMException('Interrompu', 'AbortError');
        if (Number.isFinite(answer?.consultation?.elapsedMs)) hostElapsedMs = answer.consultation.elapsedMs;
        components.finish(answer.components);
        if (draftingFailed(answer)) return;
        if (answer.mode === 'memory') { reply.bubble.replaceChildren(...componentNodes(), ...memory.reply(answer, place('live'), ask)); return; }
        chat.livePermissions = { ...request.permissions, recall: recall && !request.omitMemory };
        chat.liveId = answer.conversationId; chat.liveRevision = state.session?.revision; chat.liveUsed = Date.now();
        action = env.user ? null : answer.action;
      }
      if (!env.user && answer && documentsEnabled() && !request.only) recordGuideUse(answer, request.text);
      if (!env.user && answer?.timing) answer.localTiming = recordTiming(agent, answer.timing);
      reply.bubble.replaceChildren(...(answer ? componentNodes() : []), ...(answer?.modelDraft ? [] : failedNote(answer?.steps?.find(item => item.tool === 'harness-failed')?.label)), ...failedNote(answer?.historyNotice), ...modelLabel(answer), ...liveReply(answer, action, request, reply), ...generationNote(answer),
        ...[memory.learning?.(answer?.learning, place('live')), judged(answer ?? action)].filter(Boolean));
    }
  } catch (error) {
    reply.node.classList.add('is-error');
    const stopped = signal.aborted;
    const interrupted = !stopped && error?.name === 'AbortError';
    const text = interrupted ? 'Le moteur a interrompu la demande pendant l’étape « ' + step.textContent + ' ». Les étapes restent visibles ci-dessus.'
      : !stopped ? error?.message || 'La réponse n’a pas abouti.'
      : chat.pending?.reason === 'sources' ? 'Réponse interrompue : les documents inclus dans la recherche ont changé.' : 'Réponse arrêtée.';
    components.update(null, { stopped: true });
    reply.bubble.replaceChildren(...componentNodes(), el('p', { class: 'assistant-error', text }), suggestions([{ label: 'Réessayer', run: () => retry(request, reply) }]));
    if (stopped) {
      invalidatePreview(); retireDraft();
      if (chat.pending?.reason === 'stop' && chat.pending.scope === questionScope(state.session)) {
        reply.bubble.append(el('p', { class: 'assistant-note', text: 'Réponse inachevée · brouillon et propositions d’écriture retirés.' }));
        if (quoted && !env.user) reply.bubble.append(el('div', { class: 'assistant-early' },
          el('p', { class: 'assistant-early-label', text: 'Trouvé avant l’arrêt · à vérifier dans la source citée' }), ...answerBlocks(quoted.replace(/\s*\nDites-moi [^\n]*$/, ''))));
        if (request.source === 'live' && !env.user && request.only !== 'documents')
          void offerVerifiedExtracts(reply, requestId, chat.pending.scope);
      }
    }
  } finally {
    unwatch();
    const pendingCurrent = chat.pending?.controller === controller;
    if (pendingCurrent) {
      chat.pending = null; chat.answered = Date.now();
      env.page?.stopTicker?.();
      activity(!env.page && !signal.aborted ? (reply.node.classList.contains('is-error') ? 'review' : 'ready') : 'idle');
    }
    viewer?.finish(signal.aborted ? 'Interrompu' : reply.node.classList.contains('is-error') ? 'Rédaction interrompue' : 'Terminé',
      signal.aborted ? null : hostElapsedMs);
    // A background reply must never leave a newly prepared write ready for a later click.
    if (!env.page) { invalidatePreview(); chat.draft?.pause?.(); }
    reply.node.classList.remove('is-pending'); reply.node.removeAttribute('aria-busy');
    env.page?.paint(); env.page?.settle(reply.node);
    if (!env.user) void env.page?.refreshComponents();
    // The header tells how GLPI took this question: an open session tells nothing of it.
    if (request.source === 'live') void env.page?.recheck();
    env.page?.refreshAfterReturn?.();
    if (!signal.aborted && history) { env.page?.history?.setSelected(chat.id); void env.page?.history?.refresh(); }
  }
}
// A provisional total and partially generated prose are never offered for retention: only what a source says, word for word.
async function offerVerifiedExtracts(reply, requestId, scope) {
  const signal = chat.scope.signal, api = env.api;
  const current = () => !signal.aborted && questionScope(env.state.session) === scope &&
    chat.thread.lastElementChild === reply.node && reply.node.classList.contains('is-error');
  const recover = options => api.call('relais.agent.recover', { requestId, ...options }, { signal });
  try {
    const receipt = await recover({ dropPreview: true });
    if (!current() || !receipt?.count) return;
    const many = receipt.count > 1, count = formatNumber(receipt.count);
    const told = el('p', { class: 'assistant-meta', text: many ? count + ' extraits de tickets ont été lus avant l’arrêt. GLPI est relu avant de les afficher.'
      : 'Un extrait de ticket a été lu avant l’arrêt. GLPI est relu avant de l’afficher.' });
    const actions = el('div', { class: 'assistant-row' });
    actions.append(control(many ? 'Revoir les ' + count + ' extraits' : 'Revoir l’extrait', async () => {
      if (!current()) { told.remove(); actions.remove(); return; }
      told.textContent = 'Je relis ' + (many ? 'ces extraits' : 'cet extrait') + ' dans GLPI…';
      const result = await recover({ confirmed: true }).catch(error => { told.textContent = 'GLPI n’a pas pu être relu.'; throw error; });
      if (!current()) return;
      const leads = (result.sources || []).filter(s => s.ticketId && s.text && !s.administrativeClosure).map(source => ({ source }));
      told.remove();
      actions.replaceWith(leads.length ? unconfirmedLeads(leads, ({ source }) =>
        el('article', { class: 'assistant-source', tabIndex: -1 }, el('strong', { text: source.label }), passage(source.text))) :
        el('p', { text: 'Aucun extrait encore vérifiable dans cette session.' }));
    }), control(many ? 'Écarter les extraits' : 'Écarter l’extrait', async () => { told.remove(); actions.remove(); await recover({ discard: true }); }));
    reply.bubble.append(told, actions);
  } catch { /* No content is retained by the UI if the host cannot verify the request. */ }
}

// Every reasoning mode can use OpenCode. The host chooses the actual path and reports it for this reply.
function reasoning() { return !env.user ? { reasoning: readPreference('reasoning') } : {}; }
function generationNote(answer) {
  const generation = answer?.generation && !['chat', 'describe', 'memory'].includes(answer.mode);
  if (!generation && !answer?.localTiming) return [];
  return [el('details', { class: 'assistant-trace' }, el('summary', { text: answer.localTiming ? 'Modèle et temps de calcul' : 'Réglages du modèle' }),
    generation ? el('p', { text: generationLabel(answer.generation) }) : null,
    answer.localTiming ? el('p', { text: answer.localTiming }) : null)];
}
// While a trial is recorded, the operator judges each answer where it is read.
function judged(answer) { return answer?.journal > 0 && answer.essai ? env.page?.journal?.mark(answer.journal, answer.essai) : null; }
function failedNote(text) { return text ? [el('p', { class: 'assistant-note', role: 'note', text })] : []; }
function audience() {
  return env.user ? 'user' : (env.agent?.profile || env.state.session?.profile)?.active || 'tech';
}

// ----- Answers -----
// The quote is an exact slice of the excerpt, checked by the host. It is marked in place, with some context around it.
function passageParts(text, quote, limit) {
  const at = quote ? text.indexOf(quote) : -1;
  const mark = (slice, offset) => offset < 0 ? [slice] : [slice.slice(0, offset), el('mark', { text: quote }), slice.slice(offset + quote.length)];
  if (!limit || text.length <= limit) return mark(text, at);
  let start = 0, end = limit;
  if (at >= 0) {
    start = Math.max(0, at - Math.floor(Math.max(0, limit - quote.length) / 3));
    end = Math.min(text.length, Math.max(at + quote.length, start + limit));
  }
  if (start > 0) { const space = text.indexOf(' ', start); if (space > 0 && space < (at < 0 ? end : at)) start = space + 1; }
  if (end < text.length) { const space = text.lastIndexOf(' ', end); if (space > (at < 0 ? start : at + quote.length)) end = space; }
  return [start > 0 ? '…' : '', ...mark(text.slice(start, end), at < 0 ? -1 : at - start), end < text.length ? '…' : ''];
}
function passage(text, quote = '') {
  const body = el('p', { class: 'assistant-passage' }, ...passageParts(text, quote, 420));
  if (text.length <= 420) return body;
  const more = el('button', { type: 'button', class: 'assistant-link', 'aria-expanded': 'false', text: 'Afficher tout' });
  more.addEventListener('click', () => {
    const open = more.getAttribute('aria-expanded') !== 'true';
    body.replaceChildren(...passageParts(text, quote, open ? 0 : 420));
    more.setAttribute('aria-expanded', String(open)); more.textContent = open ? 'Réduire' : 'Afficher tout';
  });
  return el('div', { class: 'assistant-passage-box' }, body, more);
}
let proofReturn = null;
let latestCorrection = null;
function rememberProof(card) {
  if (!card || !chat.thread.contains(card)) return;
  const origin = document.activeElement?.closest?.('.assistant-ref');
  const parent = card.closest('.assistant-bubble'), number = card.querySelector('.assistant-source-n')?.textContent;
  const reference = number && [...(parent?.querySelectorAll('.assistant-ref') || [])].find(ref =>
    ref.textContent === number && !ref.closest('details:not([open])'));
  proofReturn = { card, origin: origin || (proofReturn?.card === card ? proofReturn.origin : null) || reference, signal: chat.scope.signal };
}
function returnToProof(paragraph = false) {
  if (!proofReturn || proofReturn.signal.aborted || !proofReturn.card.isConnected) { proofReturn = null; return; }
  const target = paragraph && proofReturn.origin?.isConnected ? proofReturn.origin : proofReturn.card;
  if (target.closest('details:not([open])')) target.closest('details:not([open])').open = true;
  target.focus({ preventScroll: true }); target.scrollIntoView({ block: 'center' });
}
function reveal(card) {
  rememberProof(card);
  if (card.hidden) card.closest('.assistant-sources-block')?.querySelector('.assistant-more')?.click();
  card.scrollIntoView({ block: 'nearest', behavior: reduced() ? 'auto' : 'smooth' });
  card.classList.remove('is-flash'); void card.offsetWidth; card.classList.add('is-flash');
  card.focus({ preventScroll: true });
}
function refChip(number, card) {
  const origin = card.querySelector('.assistant-proof-kind')?.textContent;
  return el('button', { type: 'button', class: 'assistant-ref', text: String(number), title: ['Voir la source ' + number, origin].filter(Boolean).join(' · '),
    'aria-description': origin,
    'aria-label': 'Source ' + number, onClick: () => reveal(card) });
}
function canInspectReadings() {
  return chat.source === 'live' && !env.user && audience() !== 'user' && env.state.session?.profile?.active !== 'user';
}
// A rejected draft cannot supply quotes or determine which observations are accessible.
// Prefer the actual ticket excerpt and use a nearby ticket only when not already shown.
function draftObservations(result) {
  const seen = new Set(), closures = new Set(), leads = [];
  for (const source of result.sources || []) {
    if (source.administrativeClosure || source.context?.event === 'Clôture administrative' || source.section === 'Clôture administrative')
      closures.add(source.key);
  }
  function add(source) {
    const id = String(source.ticketId || '');
    if (!/^[1-9]\d*$/.test(id) || seen.has(id) || !source.key || !source.text?.trim() ||
        source.document || source.conversation || source.sheet || source.help || source.archived ||
        closures.has(source.key)) return;
    seen.add(id);
    leads.push({ source });
  }
  for (const source of result.sources || []) add(source);
  for (const item of result.similar || []) {
    if (item.administrativeClosure) continue;
    const parts = (item.passages || []).filter(p => p.texte?.trim() && !p.administrativeClosure && p.section !== 'Clôture administrative');
    if (!parts.length && item.passages?.length) continue;
    add({ key: item.key, ticketId: item.ticket?.id, label: (parts.length && item.title) || 'Ticket #' + item.ticket?.id,
      section: parts.length ? '' : 'Liste', text: parts.length
        ? parts.map(p => [p.section, p.texte].filter(Boolean).join('\n')).join('\n\n') : item.title });
  }
  return leads;
}
// A verified read does not prove that the intervention fits the current issue.
// Neither the subject nor the author's name belongs in a collapsed summary.
function unconfirmedLeads(leads, render) {
  const scope = questionScope(env.state.session), signal = chat.scope.signal;
  const title = plural(leads.length, 'piste GLPI à vérifier', 'pistes GLPI à vérifier');
  const events = { Suivi: 'Suivi', Tâche: 'Tâche', Solution: 'Rubrique Solution' };
  const group = el('section', { class: 'assistant-leads', 'aria-label': title },
    el('h4', { text: title }), el('p', { class: 'assistant-meta', text: 'Aucune solution validée pour cette demande. Les extraits d’origine peuvent contenir des données personnelles.' }));
  for (const [index, lead] of leads.entries()) {
    const { ticketId, context } = lead.source;
    const ticket = /^\d+$/.test(ticketId) ? 'Ticket #' + ticketId : 'Extrait ' + (index + 1);
    const label = [ticket, Object.hasOwn(events, context?.event) ? events[context.event] : '', context?.private ? 'Privé' : ''].filter(Boolean).join(' · ');
    const toggle = el('span', { text: 'Lire l’extrait' });
    const row = el('details', {}, el('summary', {}, el('strong', { text: label }), toggle));
    let card = null;
    row.addEventListener('toggle', () => {
      if (!row.open) {
        // Keep the user's choice of expanded passages on the detached card.
        card?.remove();
        toggle.textContent = 'Lire l’extrait';
        return;
      }
      if (signal.aborted || !canInspectReadings() || !chat.thread.contains(row) || questionScope(env.state.session) !== scope) {
        row.open = false;
        return;
      }
      card ??= render(lead, index + 1);
      row.append(card);
      toggle.textContent = 'Replier l’extrait';
    });
    group.append(row);
  }
  return group;
}
function sourcesBlock(cards) {
  const block = el('section', { class: 'assistant-sources-block', 'aria-label': 'Sources' },
    el('h4', { class: 'assistant-label', text: cards.length > 1 ? 'Sources · ' + cards.length : 'Source' }),
    el('div', { class: 'assistant-sources' }, ...cards));
  const reports = cards.map(card => card.querySelector('.assistant-report')).filter(Boolean);
  if (reports.length > 1) {
    const compare = el('button', { type: 'button', class: 'assistant-link' });
    const label = () => {
      const all = reports.every(report => report.open);
      compare.textContent = all ? 'Replier les constats' : 'Comparer les constats des tickets';
      compare.setAttribute('aria-expanded', String(all));
    };
    for (const report of reports) report.addEventListener('toggle', label);
    compare.addEventListener('click', () => {
      const open = !reports.every(report => report.open);
      if (open) block.querySelector('.assistant-more')?.click();
      for (const report of reports) report.open = open;
      label();
    });
    label();
    block.querySelector('h4').after(compare);
  }
  if (cards.length > SHOWN_SOURCES) {
    for (const card of cards.slice(SHOWN_SOURCES)) card.hidden = true;
    const more = el('button', { type: 'button', class: 'assistant-link assistant-more', text: `Afficher les ${cards.length - SHOWN_SOURCES} autres sources` });
    more.addEventListener('click', () => {
      // The button disappears: the keyboard goes on with the first source it revealed.
      const focused = document.activeElement === more;
      for (const card of cards) card.hidden = false;
      more.remove();
      if (focused) cards[SHOWN_SOURCES].focus();
    });
    block.append(more);
  }
  return block;
}
function trace(steps = [], stop = '', observedAt = '') {
  if (!steps.length && !stop) return null;
  return el('details', { class: 'assistant-trace' }, el('summary', { text: 'Ce que j’ai fait' }),
    steps.length ? el('ol', {}, ...steps.map(item => el('li', { text: item.label }))) : null,
    stop ? el('p', { text: 'Arrêt : ' + stop }) : null,
    observedAt ? el('p', { text: 'Observé dans GLPI le ' + formatDate(observedAt) + '.' }) : null);
}
function suggestions(items) {
  if (!items.length) return null;
  return el('div', { class: 'assistant-suggestions', role: 'group', 'aria-label': 'Suites possibles' },
    ...items.map(item => el('button', { type: 'button', class: 'assistant-chip', text: item.label, onClick: item.run })));
}
// Errors of a control stay beside it, in the thread, instead of the top of the page.
function control(label, run, options = {}) {
  const node = button(label, null, options);
  let busy = false;
  node.addEventListener('click', async () => {
    if (busy) return; busy = true; node.setAttribute('aria-busy', 'true');
    const host = node.closest('.assistant-source,.assistant-action,.assistant-bubble') || node.parentElement;
    host?.querySelector(':scope > .assistant-inline-error')?.remove();
    try { await run(); }
    catch (error) { if (error?.name !== 'AbortError') host?.append(el('p', { class: 'assistant-inline-error', role: 'alert', text: error?.message || 'L’action n’a pas abouti.' })); }
    finally { busy = false; node.removeAttribute('aria-busy'); }
  });
  return node;
}
function openFiche(key) { return openLibraryTicket({ api: env.api, signal: env.signal, state: env.state }, key); }
function ticketLink(source) {
  return el('button', { type: 'button', class: 'assistant-link', text: '#' + source.ticket.id, title: 'Lire la fiche conservée du ticket ' + source.ticket.id,
    onClick: () => openFiche(source.key) });
}

// What the application says keeps a double sign on the line of the word before it. An answer is left as it is: it may hold a command.
const spaced = text => text.replace(/ (?=[:;?!»])/g, '\u00a0').replace(/« /g, '«\u00a0');
function talkReply(text) { return el('p', { class: 'assistant-answer', text: spaced(text) }); }
function nextSteps(items) {
  return (items || []).map(item => ({ label: item.label,
    run: () => send(item.question, { display: item.broad ? item.label.replace(/ · \d+ tickets?$/, '') : item.question, broad: item.broad }) }));
}

// ----- Written answers -----
// Paragraphs and steps. Each [n] leads to its source once there are cards, and what no ticket holds is pointed out.
function answerBlocks(text, cards = null, doubts = []) {
  const escape = value => value.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
  const words = [...doubts].sort((a, b) => b.length - a.length).map(escape);
  const marks = new RegExp('\\[(\\d{1,2})\\]' + (words.length ? '|(?<![\\p{L}\\d])(' + words.join('|') + ')(?![\\p{L}\\d])' : ''), 'gu');
  const marked = line => {
    const parts = []; let last = 0;
    for (const match of line.matchAll(marks)) {
      const card = match[1] ? cards?.[Number(match[1]) - 1] : null;
      // While the text is being written, a reference has no card yet.
      const node = match[2] ? el('span', { class: 'assistant-doubt', title: DOUBT, text: match[2] }) : card ? refChip(Number(match[1]), card)
        : cards ? null : el('span', { class: 'assistant-ref', 'aria-hidden': 'true', text: match[1] });
      parts.push(line.slice(last, match.index), node); last = match.index + match[0].length;
    }
    return [...parts, line.slice(last)].filter(part => part !== null && part !== '');
  };
  // Parse only emphasis. All text still goes through the citation and doubt
  // renderer, never through an HTML or link parser.
  const inline = line => {
    const parts = []; let last = 0;
    for (const match of line.matchAll(/\*\*([^*\n]+)\*\*/gu)) {
      parts.push(...marked(line.slice(last, match.index)), el('strong', {}, ...marked(match[1])));
      last = match.index + match[0].length;
    }
    return [...parts, ...marked(line.slice(last))];
  };
  const blocks = []; let list = null;
  for (const line of text.split('\n')) {
    const item = /^\s*(?:(\d{1,2})[.)]|[-•*])\s+(.*)$/u.exec(line);
    if (!item) { list = null; if (line.trim()) blocks.push(el('p', {}, ...inline(line.trim()))); continue; }
    const tag = item[1] ? 'OL' : 'UL';
    if (list?.tagName !== tag) {
      list = el(tag.toLowerCase()); if (item[1]) list.start = Number(item[1]);
      blocks.push(list);
    }
    list.append(el('li', {}, ...inline(item[2])));
  }
  return blocks;
}
function markNote(text) { return el('p', { class: 'assistant-advice-mark', role: 'note' }, icon('spark'), el('span', { text: spaced(text) })); }
function doubtNote(doubts) {
  return doubts?.length ? el('p', { class: 'assistant-note', role: 'note', text: DOUBT + ' : ' + doubts.map(item => '« ' + item + ' »').join(', ') + '.' }) : null;
}
function isWritten(result) { return result?.mode === 'written' || result?.mode === 'advice'; }
// What the local model wrote from the tickets, with its sources; or its general advice, said to be one. The card of a ticket is
// made where the answer comes from, and so does the opening of one that was close and that the model did not keep.
function writtenReply(result, text, request, cardOf, open) {
  const sources = new Map((result.sources || []).map(source => [source.key, source]));
  const points = (result.points || []).filter(point => !env.user || !point.document && !sources.get(point.sourceKey)?.document);
  const cards = points.map((point, index) => point.conversation ? conversationCard(point.conversation, index + 1) : point.document ? documentCard(point.document, index + 1, point.quote)
    : point.sheet ? sheetCard(point.sheet, index + 1, point.quote) : cardOf(point, index + 1, sources));
  // Nothing was found, and the application says so itself.
  const unknown = result.mode === 'advice' && !result.mark;
  return [result.mark ? markNote(result.mark) : null, el('div', { class: 'assistant-written' }, ...answerBlocks(unknown ? spaced(text) : text, cards, result.unverified)),
    doubtNote(result.unverified), cards.length ? sourcesBlock(cards) : null, result.similar?.length ? similarBlock(result.named ? result.similar.length > 1 ? 'Tickets demandés' : 'Ticket demandé' : 'Tickets proches, non retenus', result.similar, open, 0, result.named ? '' : request.text) : null,
    env.user ? null : trace(result.steps, result.stopReason, result.observedAt),
    suggestions(result.mode === 'written' ? unsolved() : elsewhere(request)), memoryRow(result, text, request, points), !result.consultation ? recallNotes(result, request) : null].filter(Boolean);
}
// What an answer shows may be told to have worked or not, or kept: the sources it cites, as their cards name them.
function memoryRow(result, answer, request, points = null) {
  if (!remembers()) return null;
  const sources = new Map((result.sources || []).map(source => [source.key, source]));
  const shown = (points || [...sources.keys()].map(sourceKey => ({ sourceKey }))).map(point => {
    const source = sources.get(point.sourceKey);
    // A list, a page or a ticket read for something else is no solution: nothing is told of whether it worked.
    const document = point.document || source?.document;
    const conversation = point.conversation || source?.conversation;
    return { key: point.sourceKey, chunkKey: source?.chunkKey, linkable: !document && !conversation, solution: !document && !conversation && (!!point.sheet || isRemedy(source)),
      label: conversation ? 'Conversation · ' + conversation.title : document ? 'Document · ' + document.name + ' · ' + document.location : point.sheet ? 'Fiche intégrée · ' + point.sheet.title : source?.ticket ? '#' + source.ticket.id + ' · ' + source.title : source?.label || 'Source' };
  });
  const position = place(request.source), question = result.thread?.root || request.text;
  const signal = chat.scope.signal, access = questionScope(env.state.session);
  const current = () => remembers() && !signal.aborted && !chat.pending && !chat.sending && !chat.readOnly &&
    chat.source === request.source && (request.source !== 'live' || chat.liveId === position.conversationId && Date.now() - chat.liveUsed < LIVE_IDLE) &&
    questionScope(env.state.session) === access && row.box.closest('.assistant-msg') === chat.thread.lastElementChild;
  const revise = (value, context, reason) => {
    if (!current()) return false;
    // The correction itself comes first, then its context: the start of the first question gives way to the limit of the source.
    let room = LIMITS[chat.source];
    const take = (label, text) => {
      const part = text && room > label.length + 20 ? (label.length + text.length > room ? text : label + text).slice(0, room) : '';
      if (part) room -= part.length + 1;
      return part;
    };
    const precision = take('Précision pour la recherche : ', value), scope = take('Contexte corrigé : ', context), start = take('', question);
    const target = [start, scope, precision].filter(Boolean).join('\n');
    const refined = value || context;
    const labels = { source: 'Mauvaise source', contexte: 'Contexte à corriger', procedure: 'Procédure à revoir', essai: 'Piste déjà essayée' };
    return send(refined ? target : 'Ça n’a pas suffi.', { correcting: true, plain: true, search: true, resumeAccepted: true,
      display: refined ? [labels[reason] || 'Correction', context, value].filter(Boolean).join(' · ') : labels[reason] || 'Chercher une autre piste',
      permissions: { history: false, learn: false, recall: request.permissions?.recall !== false } });
  };
  const row = memory.row({ sources: shown, question, answer, place: position, revise, current });
  latestCorrection = { open: row.correct, current };
  return row.box;
}
// The outcome of an answer: another one for a technician, a request to the helpdesk for an end user.
function unsolved() {
  return env.user ? [{ label: 'Poursuivre le dépannage', run: () => send('Ça ne marche toujours pas') }, createRequestAction()]
    : [{ label: 'Chercher une autre piste', run: () => send('Ça n’a pas suffi.') }];
}
function createRequestAction() {
  const incident = chat.incident, scope = chat.scope, conversation = chat.liveId, access = questionScope(env.state.session);
  return { label: 'Créer une demande', run: () => {
    if (scope.signal.aborted || access !== questionScope(env.state.session) || conversation !== chat.liveId || (env.user && incident !== chat.incident)) {
      env.page?.hint('Le contexte a changé. Demandez un nouveau brouillon dans le fil actuel.'); return;
    }
    if (env.user) send('Créer une demande');
    else openRequest(incident);
  } };
}
function elsewhere(request) {
  const next = [];
  if (chat.source === 'live') next.push(createRequestAction());
  if (chat.source === 'live' && !env.user && env.installations.length) next.push({ label: 'Chercher dans les fiches conservées', run: () => {
    switchSource('cache'); send(request.text, { display: request.display });
  } });
  if (chat.source === 'cache' && (env.agent?.available || env.agent?.canConnect)) next.push({ label: 'Chercher dans GLPI en direct', run: () => {
    switchSource('live');
    if (env.page?.ready()) send(request.text, { display: request.display }); else env.page?.fill(request.text);
  } });
  next.push({ label: 'Reformuler', run: () => env.page?.fill(request.text) });
  return next;
}
// A message taken for conversation that strict evidence left unanswered: it may be searched as a question, or taken elsewhere.
function searchAnyway(request) {
  return [{ label: 'Chercher dans les sources', run: () => send(request.text, { display: request.display, search: true }) }, ...elsewhere(request)];
}
function sheetCard(sheet, number = 0, quote = '') {
  return el('article', { class: 'assistant-source is-sheet', tabIndex: -1, 'aria-label': (number ? 'Source ' + number + ' · ' : '') + 'fiche intégrée' },
    el('header', { class: 'assistant-source-head' }, number ? el('span', { class: 'assistant-source-n', text: String(number) }) : null,
      el('strong', { class: 'assistant-source-title', text: 'Fiche intégrée · ' + sheet.title })),
    el('p', { class: 'assistant-meta', text: 'Savoir général livré avec l’application' }),
    sheet.text ? el('details', { class: 'assistant-trace' }, el('summary', { text: 'Lire l’extrait intégral' }),
      el('p', { class: 'assistant-passage' }, ...passageParts(sheet.text, quote, 0))) : null);
}

function documentCard(document, number, quote = '') {
  return el('article', { class: 'assistant-source is-document', tabIndex: -1, 'aria-label': 'Source ' + number + ' · document ' + document.name },
    el('header', { class: 'assistant-source-head' }, el('span', { class: 'assistant-source-n', text: String(number) }),
      el('strong', { class: 'assistant-source-title', text: document.name })),
    el('p', { class: 'assistant-meta' }, badge('Document'), el('span', { text: document.location || 'Passage du document' })),
    document.provenance ? el('p', { class: 'assistant-meta', text: 'Origine déclarée · ' + document.provenance }) : null,
    /\.xlsx$/i.test(document.name) ? el('small', { text: 'Valeurs mémorisées lors de l’import. Les formules ne sont pas recalculées.' }) : null,
    passage(document.excerpt || '', quote),
    el('div', { class: 'assistant-row' }, control('Lire le passage', () => openRelaisDocument({ api: env.api, signal: env.signal }, document), { icon: 'log' })));
}

function conversationCard(source, number) {
  return conversationSourceCard(source, { label: 'Source ' + number, onOpen: (id, reference) => env.page?.history?.open(id, reference) });
}

// Tickets kept on this workstation: each documented solution is quoted exactly and credited to its tickets.
function localReply(result, request, reply) {
  if (isWritten(result)) return writtenReply(result, result.message, request, localCard, item => openFiche(item.key));
  // Courtesy, a question about the answer or a request to describe the problem: no ticket was read.
  if (result.mode === 'chat' || result.mode === 'describe') {
    const done = trace(result.steps, result.stopReason);
    const examples = result.mode === 'describe' ? nextSteps(result.suggestions) : [];
    return [talkReply(result.message), examples.length ? el('p', { class: 'assistant-lead', text: 'Sujets fréquents dans les fiches conservées :' }) : null,
      suggestions(result.searchable ? searchAnyway(request) : examples), done].filter(Boolean);
  }
  const points = (result.points || []).filter(point => !env.user || !point.document), sources = new Map((result.sources || []).map(source => [source.key, source]));
  const cards = points.map((point, index) => point.conversation ? conversationCard(point.conversation, index + 1) : point.document ? documentCard(point.document, index + 1, point.quote)
    : point.sheet ? sheetCard(point.sheet, index + 1, point.quote) : localCard(point, index + 1, sources));
  const parts = [el('p', { class: 'assistant-lead', text: result.message }), recallNotes(result, request)];
  if (points.length) parts.push(el('ol', { class: 'assistant-points', 'aria-label': points.some(point => point.sheet || point.document || point.conversation || !isRemedy(sources.get(point.sourceKey))) ? 'Passages des sources' : 'Solutions documentées' }, ...points.map((point, index) => {
    const source = sources.get(point.sourceKey), others = isRemedy(source) ? (point.also || []).filter(key => isRemedy(sources.get(key))).length : 0;
    if (point.conversation) return el('li', {}, el('q', { text: point.quote || point.conversation.text }), ' ', refChip(index + 1, cards[index]),
      el('span', { class: 'assistant-point-from', text: 'Conversation · ' + point.conversation.title + ' · ' + formatDate(point.conversation.at) }));
    if (point.document) return el('li', {}, el('q', { text: point.quote || point.document.excerpt }), ' ', refChip(index + 1, cards[index]),
      el('span', { class: 'assistant-point-from', text: point.document.name + ' · ' + point.document.location }));
    if (point.sheet) return el('li', {}, 'Fiche intégrée · ' + point.sheet.title, ' ', refChip(index + 1, cards[index]));
    return el('li', {}, el('q', { text: point.quote }), ' ', refChip(index + 1, cards[index]),
      el('span', { class: 'assistant-point-from', text: '#' + source.ticket.id + ' · ' + source.title + (others ? ' · même solution dans ' + plural(others, 'autre ticket', 'autres tickets') : '') }));
  })));
  if (cards.length) parts.push(sourcesBlock(cards));
  if (result.similar?.length) {
    const label = result.mode === 'incidents' ? 'Tickets retrouvés' : 'Semblables, sans solution documentée';
    parts.push(similarBlock(label, result.similar, item => openFiche(item.key), result.similarCount, request.text));
  }
  if (result.sheet) parts.push(el('section', { class: 'assistant-sources-block', 'aria-label': 'Fiche intégrée proche de la question' },
    el('h4', { class: 'assistant-label', text: 'Peut aider' }), sheetCard(result.sheet)));
  const next = nextSteps(result.suggestions);
  if (result.mode === 'changed') next.push({ label: 'Réessayer', run: () => retry(request, reply) });
  if (['empty', 'undocumented'].includes(result.mode)) next.push(...elsewhere(request));
  // The sub-topics of a question to clarify are its answer: they come before the trace.
  const done = trace(result.steps, result.stopReason);
  parts.push(...(result.mode === 'clarify' ? [suggestions(next), done] : [done, suggestions(next)]));
  if (points.length) parts.push(memoryRow(result, result.message, request, points));
  return parts.filter(Boolean);
}
function proofKind(source, draftFailed = false) {
  const event = env.user ? '' : source.context?.event || source.section;
  const closure = source.administrativeClosure || event === 'Clôture administrative';
  const valid = isRemedy(source) && !draftFailed && !closure;
  const label = closure ? 'Clôture administrative · sans résolution'
    : event === 'Liste' ? 'Ligne de liste · sans détail'
    : draftFailed ? 'Extrait du ticket · pertinence à vérifier'
    : !valid ? 'Piste à vérifier'
    : event === 'Suivi' || event === 'Tâche' ? 'Résolution dans l’historique'
    : 'Solution documentée';
  const origin = !closure && event && event !== 'Liste' && !(valid && event === 'Solution') ?
    (event === 'Solution' ? 'Rubrique Solution' : event) + ' · ' : '';
  const tag = badge(origin + label, valid ? 'success' : closure || draftFailed ? 'warning' : '');
  tag.classList.add('assistant-proof-kind');
  return tag;
}
function localCard(point, number, sources) {
  const source = sources.get(point.sourceKey), session = env.state.session || {};
  const card = el('article', { class: 'assistant-source', tabIndex: -1, 'aria-label': 'Source ' + number + ' · ticket ' + source.ticket.id },
    el('header', { class: 'assistant-source-head' }, el('span', { class: 'assistant-source-n', text: String(number) }),
      el('strong', { class: 'assistant-source-title', text: '#' + source.ticket.id + ' · ' + source.title })),
    el('p', { class: 'assistant-meta' }, proofKind(source), el('span', { text: ['Fiche conservée', shortDate(source.solvedAt || source.readAt)].filter(Boolean).join(' · ') })),
    passage(source.excerpt, point.quote));
  const also = (point.also || []).map(key => sources.get(key)).filter(Boolean);
  if (also.length) card.append(el('p', { class: 'assistant-source-also' }, isRemedy(source) && also.every(isRemedy) ? 'Même solution · ' : 'Même extrait · ', ...also.flatMap((item, index) => [index ? ', ' : '', ticketLink(item)])));
  card.append(el('div', { class: 'assistant-row' }, control('Lire la fiche', () => openFiche(source.key), { icon: 'ticket' }),
    session.cachedSource || isSimulation(session) ? null : control('Ouvrir dans GLPI', () => env.api.call('library.open', { key: source.key }), { icon: 'arrow' })));
  return card;
}
// Tickets that are listed, not cited.
function similarBlock(label, tickets, open, total = 0, question = "") {
  if (env.user) return null;
  const count = Math.max(total || 0, tickets.length);
  return el('section', { class: 'assistant-similar', 'aria-label': label },
    el('h4', { class: 'assistant-label', text: label + (count > tickets.length ? ` · ${tickets.length} sur ${count}` : ` · ${count}`) }),
    el('ul', {}, ...tickets.map(item => el('li', {},
      el('div', {}, control('#' + item.ticket.id + ' · ' + item.title, () => open(item), { title: 'Lire ce ticket', attributes: { class: 'assistant-link' } }),
        question || item.passages?.length ? el('details', {},
          el('summary', { text: item.passages?.length ? plural(item.passages.length, 'extrait à vérifier', 'extraits à vérifier') : 'Pourquoi ce ticket ?' }),
          question ? el('p', { class: 'assistant-meta', text: whyNearby(question, [item.title, ...(item.passages || []).map(p => p.texte)].join(' ')) }) : null,
          ...(item.passages || []).map(part => el('div', {}, el('span', { class: 'assistant-meta', text: part.section }), passage(part.texte)))) : null),
      item.state || item.date ? el('span', { class: 'assistant-similar-date',
        text: [item.state, shortDate(item.date)].filter(Boolean).join(' · '),
        title: item.observed ? 'Relevé du ' + shortDate(item.observed) : null }) : null))));
}

// GLPI in real time: the answer, the sources read and, for a technician, the write previews.
function recallNotes(answer, request) {
  if (!answer?.memory?.length) return null;
  const applied = answer.memory.some(item => item.kind === 'correction' && item.match === 'Correction retenue appliquée');
  const title = applied ? 'Correction retenue appliquée · Rappels de mémoire · ' + answer.memory.length
    : 'Rappels de mémoire · ' + answer.memory.length;
  return el('details', { class: 'assistant-meta', open: applied }, el('summary', { text: title }), memory.notes(answer.memory,
    env.user || !request || answer.ticketDraft || answer.action ? null : id => {
      if (chat.pending || chat.sending || chat.source !== request.source) return;
      env.page?.prepare(request.text, 'omit', id);
    }));
}
function liveReceipt(answer) {
  const x = answer?.consultation;
  if (!x || env.user) return null;
  // Written answers carry built-in sheets in points only. Several citations can refer to the same ticket.
  const points = answer.points || [];
  const sheets = new Set(points.filter(p => p.sheet).map(p => p.sourceKey || p.sheet.title)).size;
  const cited = new Set(points.filter(p => !p.sheet && !p.document && !p.conversation).map(p => p.sourceKey));
  const solutions = new Set((answer.sources || []).filter(s => s.ticketId && isRemedy(s) && !s.document && !s.conversation &&
    (!points.length || cited.has(s.key))).map(s => s.ticketId)).size;
  const consulted = x.searches || x.lookups || x.read;
  const compared = Number.isSafeInteger(x.contentCompared) && x.contentCompared > 0;
  const passages = compared ? plural(x.contentCompared, 'passage comparé par BGE', 'passages comparés par BGE') : '';
  const textual = Number.isSafeInteger(x.contentTextCandidates) && x.contentTextCandidates > 0;
  const textMatches = textual ? plural(x.contentTextCandidates, 'candidat par mots', 'candidats par mots') : '';
  const content = [];
  if (Number.isSafeInteger(x.contentCompared) && x.contentCompared >= 0) {
    content.push(passages || 'Aucun passage de fiche comparé par BGE pour cette demande.');
    if (compared && Number.isSafeInteger(x.contentCandidates) && x.contentCandidates >= 0)
      content.push(plural(x.contentCandidates, 'ticket proposé par BGE', 'tickets proposés par BGE') +
        (Number.isSafeInteger(x.contentSolutions) && x.contentSolutions >= 0 && x.contentSolutions <= x.contentCandidates
          ? ', dont ' + formatNumber(x.contentSolutions) + ' à partir de passages de résolution' : ''));
  }
  if (textual) content.push(plural(x.contentTextCandidates, 'ticket proposé par mots', 'tickets proposés par mots') +
    (Number.isSafeInteger(x.contentOverlap) && x.contentOverlap > 0
      ? ', dont ' + plural(x.contentOverlap, 'également proposé par BGE', 'également proposés par BGE') : ''));
  if (x.contentCandidates > 0 || textual) content.push('Ces pistes peuvent se recouper. Le compteur de lecture ne retient que les fiches consultées.');
  const activity = !consulted ? (compared || textual || x.titles ? 'Aucune fiche relue en direct' :
    answer.searchIncomplete || x.incomplete ? 'GLPI · aucune lecture aboutie' : 'Tickets GLPI non consultés')
    : 'GLPI · ' + (x.searches && x.empty === x.searches && !x.read ? '0 résultat · ' : '') +
      [x.searches ? plural(x.searches, 'recherche', 'recherches') : '', plural(x.read, 'fiche relue', 'fiches relues') +
        (x.closedRead > 0 ? ' dont ' + plural(x.closedRead, 'résolue ou close', 'résolues ou closes') : '')].filter(Boolean).join(' · ');
  const statuses = { all: 'tous statuts, résolus et clos inclus', closed: 'résolus et clos', active: 'actifs',
    1: 'nouveaux', 2: 'attribués', 3: 'planifiés', 4: 'en attente', 5: 'résolus', 6: 'clos' };
  const filters = Array.isArray(x.filters) ? x.filters : [];
  const more = filters.some(f => f.more);
  const coverage = [];
  if (Number.isSafeInteger(x.closedRead) && Number.isSafeInteger(x.activeRead) && x.read) {
    const group = (name, read, fixed) => name + ' · ' + plural(read, 'fiche relue', 'fiches relues')
      + (Number.isSafeInteger(fixed) && read ? ', ' + formatNumber(fixed) + ' avec résolution dans la fiche' : '');
    if (x.closedRead || filters.some(f => ['all', 'closed', '5', '6'].includes(f.status)))
      coverage.push(group('Résolus et clos', x.closedRead, x.closedWithSolution));
    if (x.activeRead || filters.some(f => ['all', 'active', '1', '2', '3', '4'].includes(f.status)))
      coverage.push(group('Actifs', x.activeRead, x.activeWithSolution));
    const other = x.read - x.activeRead - x.closedRead;
    if (other > 0) coverage.push('Statut non confirmé · ' + formatNumber(other));
  }
  if (x.knowledgeMatch) coverage.unshift('Résolution retrouvée par KBZA et vérifiée dans GLPI');
  if (x.historyResolutions > 0) coverage.push(plural(x.historyResolutions, 'fiche avec résultat confirmé dans l’historique', 'fiches avec résultat confirmé dans l’historique'));
  if (x.administrativeClosures > 0) coverage.push(plural(x.administrativeClosures, 'clôture administrative écartée', 'clôtures administratives écartées'));
  if (x.unrelatedRemedies > 0) coverage.push(plural(x.unrelatedRemedies, 'résolution écartée faute de lien avec le problème', 'résolutions écartées faute de lien avec le problème'));
  if (x.reusedDetails) coverage.push(plural(x.reusedDetails, 'fiche locale à jour réutilisée', 'fiches locales à jour réutilisées'));
  if (x.readCalls > x.read) coverage.push(plural(x.readCalls, 'lecture', 'lectures') + ' sur ' + plural(x.read, 'ticket distinct', 'tickets distincts'));
  const detail = [activity, passages, textMatches, !answer.draftIssue && (consulted || compared || textual || solutions || sheets) ? plural(solutions, 'ticket cité avec résolution', 'tickets cités avec résolution') : '',
    sheets && !answer.draftIssue ? plural(sheets, 'fiche générale citée', 'fiches générales citées') : '',
    x.incomplete || answer.searchIncomplete ? 'Recherche partielle' : more ? 'Autres pages disponibles' : ''].filter(Boolean);
  const info = [x.lookups ? plural(x.lookups, 'vérification par numéro', 'vérifications par numéro') : '',
    x.memoryRanked ? plural(x.memoryRanked, 'souvenir classé', 'souvenirs classés') : '',
    x.documentsRanked ? plural(x.documentsRanked, 'extrait de document classé', 'extraits de documents classés') : '',
    x.sourcesRanked ? plural(x.sourcesRanked, 'ticket classé', 'tickets classés') : '',
    x.firstReadMs != null ? 'Première fiche après ' + elapsed(x.firstReadMs) : '',
    x.firstUsefulMs != null ? 'Première réponse utile après ' + elapsed(x.firstUsefulMs) : '',
    x.elapsedMs != null ? 'Durée ' + elapsed(x.elapsedMs) : ''].filter(Boolean);
  if (x.phases) {
    const p = x.phases;
    const last = p.finalPassMs > 0 ? 'passe finale ' + elapsed(p.finalPassMs) + (p.finalPassTimedOut ? ', plafond atteint' : '') : '';
    const parts = [
      p.startMs > 0 ? 'démarrage ' + elapsed(p.startMs) : '',
      p.searchMs > 0 ? 'recherche ' + elapsed(p.searchMs) : '',
      p.readMs > 0 ? 'lecture ' + elapsed(p.readMs) : '',
      p.rerankMs > 0 ? 'reclassement ' + elapsed(p.rerankMs) : '',
      // The final pass is part of the starting and writing times.
      p.draftMs > 0 ? 'rédaction ' + elapsed(p.draftMs) + (last ? ' (dont ' + last + ')' : '') : last
    ].filter(Boolean);
    if (parts.length) info.push('Phases · ' + parts.join(' · '));
  }
  if (x.observedTitles) info.push(plural(x.observedTitles, 'titre indexé pour cette question', 'titres indexés pour cette question'));
  if (x.observedDetails) info.push(plural(x.observedDetails, 'fiche indexée pour cette question', 'fiches indexées pour cette question'));
  if (x.observedIndexFailed) info.push('Index local indisponible pour cette recherche. Les lectures GLPI restent utilisables.');
  const queries = filters.map(f => {
    const field = f.field === 'title' ? 'Titre' : f.field === 'description' ? 'Description' : 'Filtre';
    return field + ' (' + (statuses[f.status] || 'statut ciblé') + ') · ' +
      (Number.isSafeInteger(f.total) ? plural(f.total, 'ticket pour ce filtre', 'tickets pour ce filtre') : 'nombre de tickets non vérifié') +
      ', ' + plural(f.rows, 'ligne reçue', 'lignes reçues') + (f.more ? ', autres pages disponibles' : '');
  });
  if (x.titles) {
    const t = x.titles;
    info.push((t.previous ? 'Dernier index complet consulté pendant l’actualisation' : 'Index local consulté') + ' · ' +
      formatNumber(t.count) + (t.expected > 0 ? ' / ' + formatNumber(t.expected) : '') + ' titres · ' +
      (statuses[t.status] || 'statuts filtrés') + ' · ' + (t.complete ? 'complet pour ses filtres' : 'partiel') +
      (Number.isSafeInteger(t.embedded) ? ' · ' + formatNumber(t.embedded) + ' titres vectorisés par BGE' : ''));
  }
  const section = (title, items) => items.length ? el('section', {}, el('strong', { text: title }),
    el('ul', {}, ...items.map(text => el('li', { text })))) : null;
  return el('details', { class: 'assistant-receipt' }, el('summary', { title: 'Détail de cette recherche', 'aria-label': detail.join(' · ') },
    ...detail.map(text => el('span', { text }))),
    el('div', { class: 'assistant-receipt-grid' },
      section('Recherche dans les fiches locales', content), section('Fiches consultées', coverage),
      section('Résultats par filtre GLPI', queries), section('Index et traitement', info)),
    queries.length ? el('p', { text: 'Recherche directe dans les entités autorisées, indépendante du tableau. Les filtres peuvent se recouper. Les lignes reçues sont des pistes. Seules les fiches relues permettent de vérifier une intervention.' }) : null);
}

function liveReply(answer, action, request, reply) {
  const parts = [];
  if (answer?.consultation) parts.push(liveReceipt(answer));
  if (answer?.mode === 'incidents') {
    parts.push(el('p', { class: 'assistant-lead', text: answer.answer }), similarBlock('Tickets retrouvés', answer.similar || [],
      item => env.api.call('relais.agent.open', { conversationId: answer.conversationId, key: item.key }), 0, request.text));
  } else if (isWritten(answer)) parts.push(...writtenReply(answer, answer.answer, request, (point, number, sources) =>
    liveCard(sources.get(point.sourceKey), number, answer.conversationId, answer.observedAt, point.quote),
    item => env.api.call('relais.agent.open', { conversationId: answer.conversationId, key: item.key })));
  else if (answer) {
    const conversation = answer.conversationId, sources = (answer.sources || []).filter(source => !env.user || !source.document);
    // A verified synthesis ends with « quote » [Sn]: the quote is marked in the card of its source.
    const cited = answer.talk ? null : /\n\n« ([\s\S]+) » \[(S\d+)\]$/.exec(answer.answer || '');
    const cards = sources.map((source, index) => liveCard(source, index + 1, conversation, answer.observedAt, cited?.[2] === source.key ? cited[1] : ''));
    const refs = new Map(sources.map((source, index) => [source.key, { number: index + 1, card: cards[index] }]));
    if (answer.talk) parts.push(talkReply(answer.answer || ''));
    else if (!env.user && answer.modelExplanation && !answer.points?.length && !cited) {
      // With no points, NumberDraft returns "(source N)" in the original source order.
      // Never bind a hidden or missing card to the next visible item.
      const text = (answer.answer || '').replace(/\(source ([1-9]\d?)\)/g, (original, n) => cards[n - 1] ? '[' + n + ']' : original);
      parts.push(el('div', { class: 'assistant-written' }, ...answerBlocks(text, cards, answer.unverified)));
    } else parts.push(answerText(cited ? answer.answer.slice(0, cited.index) : answer.answer || '', refs));
    if (cited) {
      const ref = refs.get(cited[2]);
      parts.push(el('p', { class: 'assistant-quote' }, el('q', { text: cited[1] }), ref ? ' ' : null, ref ? refChip(ref.number, ref.card) : null));
    }
    const note = env.user ? '' : stopNote(answer);
    if (note) parts.push(el('p', { class: 'assistant-note', text: note }));
    if (cards.length) parts.push(sourcesBlock(cards));
    if (answer.ticketDraft) {
      // While GLPI creates the ticket the conversation is neither reset nor continued: its receipt must reach the thread.
      // The server can offer a draft, but never copy raw request or ticket text into its fields.
      chat.draft = draftEditor(chat.incident || incidentDraft(''), conversation);
      parts.push(el('div', { class: 'assistant-action' }, chat.draft.element));
    }
    if (!env.user) parts.push(trace(answer.steps, stopNote(answer) || LIVE_STOPS[answer.stopReason] || '', answer.observedAt));
    const next = [];
    // A conversation the host has already forgotten has no next page: the divider says so instead of asking « Suite » afresh.
    if (answer.hasMore && !answer.resume) next.push({ label: answer.searchIncomplete || answer.consultation?.incomplete || stopNote(answer) ? 'Continuer après la dernière page lue' : 'Voir la suite', run: () => {
      if (chat.pending || chat.sending || reply.node !== chat.thread.lastElementChild) return;
      freshLiveContext();
      if (chat.liveId === conversation) send('Suite', { display: 'Voir la suite' });
    } });
    if (!env.user && answer.workspace && env.navigate) {
      const workspace = answer.workspace;
      next.push({ label: 'Ouvrir « ' + workspace.label + ' »', run: () => env.navigate(workspace.page, workspace.panel ? { panel: workspace.panel } : {}) });
    }
    if (answer.talk && answer.searchable) next.push(...searchAnyway(request));
    if (env.user && !answer.ticketDraft && sources.length) next.push(...unsolved());
    if (!env.user && answer.ticketDraft && env.installations.length) next.push({ label: 'Chercher dans les fiches conservées', run: () => {
      switchSource('cache'); send(request.text, { display: request.display });
    } });
    parts.push(suggestions(next));
    if (!answer.ticketDraft && !answer.talk && sources.length) parts.push(memoryRow(answer, answer.answer || '', request));
  }
  if (!env.user && answer?.resume) parts.push(suggestions([{ label: 'Continuer après la dernière lecture vérifiée', run: () => {
    if (chat.pending || chat.sending || reply.node !== chat.thread.lastElementChild) return;
    freshLiveContext();
    if (chat.liveId === answer.conversationId) send('Continuer', { display: 'Continuer la recherche' });
  } }]));
  if (!env.user && answer && answer.consultation?.read === 0 && !answer.talk && !answer.ticketDraft && !answer.hasMore &&
      answer.consultation?.searches && !answer.sources?.length)
    parts.push(el('p', { class: 'assistant-note', text: 'Aucune fiche relue. Précisez le code d’erreur ou le nom du service pour cibler la prochaine recherche.' }));
  if (!env.user && (answer?.searchIncomplete || answer?.consultation?.incomplete))
    parts.push(el('p', { class: 'assistant-note', text: 'Recherche partielle. Seuls les passages vérifiés sont retenus. D’autres tickets peuvent correspondre.' }));
  if (answer?.memory?.length && (answer.consultation || !isWritten(answer))) parts.push(recallNotes(answer, request));
  if (!env.user && answer && !action && !answer.ticketDraft && !answer.talk && answer.mode !== 'memory') {
    const cards = parts.filter(Boolean).flatMap(part => [...(part.querySelectorAll?.('.assistant-source') || [])]);
    const check = compareEvidence(answer, request.text, {
      cards, refChip, control, refine: (source, dimension) => env.api.call('relais.agent.open',
        { conversationId: answer.conversationId, key: source.key, dimension }, { signal: chat.scope.signal })
    });
    if (check?.conflict) {
      // Even if a generic synthesis escaped the server-side arbitration, keep the two
      // incompatible source excerpts separate. Do not retain an actionable hybrid.
      for (let i = parts.length - 1; i >= 0; i--) {
        if (parts[i]?.matches?.('.assistant-answer, .assistant-written, .assistant-quote, .assistant-memory')) parts.splice(i, 1);
      }
      parts.unshift(check.node);
    } else if (check) parts.push(check.node);
    const tools = el('details', { class: 'assistant-meta' }, el('summary', { text: 'Poursuivre ou transmettre' }));
    const group = el('div', { class: 'assistant-row' });
    group.append(control('Nouvelle piste sans mémoire', () => {
      if (chat.pending || chat.sending) return;
      resetContext();
      append(el('p', { class: 'assistant-divider', text: 'Nouvelle piste · aucun contexte repris' }));
      env.page?.prepare(request.text, 'isolated');
    }));
    if (answer.memory?.length && !request.withoutMemory) group.append(control('Reposer sans les souvenirs', () =>
      env.page?.prepare(request.text, 'isolated')));
    if (check?.brief) {
      const brief = check.brief;
      const preview = el('details', {}, el('summary', { text: 'Relire la passation' }), el('p', { class: 'assistant-answer', text: brief }));
      preview.append(control('Copier les extraits GLPI', async () => {
        await env.api.call('app.copy', { text: brief }, { signal: chat.scope.signal });
        preview.querySelector('summary').textContent = 'Passation copiée';
      }));
      tools.append(preview);
    }
    tools.append(group); parts.push(tools);
  }
  if (action) parts.push(actionCard(action, request));
  return parts.filter(Boolean);
}
function answerText(text, refs) {
  const node = el('p', { class: 'assistant-answer' });
  let last = 0;
  for (const match of text.trimEnd().matchAll(/\[([SDC]\d+)\]/g)) {
    const ref = refs.get(match[1]);
    node.append(text.slice(last, match.index), ref ? refChip(ref.number, ref.card) : match[0]);
    last = match.index + match[0].length;
  }
  node.append(text.trimEnd().slice(last));
  return node;
}
function liveCard(source, number, conversation, observedAt, quote, draftFailed = false) {
  if (source.conversation) return conversationCard(source.conversation, number);
  if (source.document) return documentCard(source.document, number, quote);
  const context = env.user ? null : source.context;
  const eventInfo = [context?.date, context?.author].filter(Boolean).join(' · ');
  const result = !draftFailed && isRemedy(source) ? context?.confirmation : null;
  const card = el('article', { class: 'assistant-source', tabIndex: -1, 'aria-label': 'Source ' + number },
    el('header', { class: 'assistant-source-head' }, el('span', { class: 'assistant-source-n', text: String(number) }),
      el('strong', { class: 'assistant-source-title', text: source.label })),
    el('p', { class: 'assistant-meta' }, source.ticketId || source.administrativeClosure ? proofKind(source, draftFailed)
      : isRemedy(source) ? badge('Solution documentée', 'success') : null,
      context?.private ? badge('Passage privé', 'warning') : null,
      el('span', { text: 'GLPI en direct' + (observedAt ? ' · ' + formatDate(observedAt) : '') })),
    context?.reserve ? el('p', { class: 'assistant-note', text: context.reserve + '. Issue à vérifier.' }) : null,
    eventInfo ? el('small', { text: eventInfo }) : null,
    passage(source.text || '', quote));
  if (result?.text) {
    card.append(el('section', { class: 'assistant-confirmation' },
      el('strong', { text: ['Résultat confirmé dans ce ticket', result.event, result.date].filter(Boolean).join(' · ') }), passage(result.text, '')));
  }
  if (source.ticketId && context?.problem && !source.text?.includes(context.problem)) {
    card.append(el('details', { class: 'assistant-report' },
      el('summary', { text: 'Constat de la fiche' }), passage(context.problem)));
  }
  const attempts = [...new Set(context?.attempts || [])].filter(text => text &&
    ![source.text, context?.problem, result?.text].some(shown => shown?.includes(text)));
  if (attempts.length) card.append(el('details', {}, el('summary', { text: 'Autres suivis et tâches du ticket · visibilité à vérifier · ' + attempts.length }),
    ...attempts.map(text => passage(text))));
  // Tickets, objects and searches open in GLPI; a summary of an observation has nothing to open.
  if (!env.user && (source.ticketId || /#\d/.test(source.label) || source.label.startsWith('Recherche GLPI')))
    card.append(el('div', { class: 'assistant-row' },
      control('Ouvrir dans GLPI', async () => {
        rememberProof(card);
        const result = await env.api.call('relais.agent.open', { conversationId: conversation, key: source.key,
          passage: source.ticketId && source.context?.event !== 'Liste' && (source.context || source.verifiedSolution)
            ? (quote && source.text.includes(quote) ? quote : source.text || '').slice(0, 1400) : '' }, { signal: chat.scope.signal });
        if (result?.matched === false && !card.querySelector('.assistant-changed')) card.append(el('p', {
          class: 'assistant-note assistant-changed', text: 'Le passage a changé ou n’est plus identifiable de manière unique. Aucun autre passage n’a été sélectionné.' }));
      }, { icon: 'ticket' })));
  return card;
}
// A write is prepared, shown, then confirmed by a separate click on that preview only, once, before it expires.
function actionCard(action, request) {
  const box = el('section', { class: 'assistant-action', 'aria-label': 'Modification demandée' }, el('p', { text: action.message }));
  if (action.state === 'form') box.append(el('div', { class: 'assistant-row' },
    control('Ouvrir le formulaire GLPI', () => env.api.call('workplace.ticket.browser', { ticketKey: action.ticketKey })),
    control('Relire le formulaire ouvert', () => send(request.text, { display: request.display, inspectOpen: true, expectedTicketId: action.ticketId }))));
  if (action.state === 'preview') {
    const info = action.preview, status = el('p', { class: 'assistant-action-status', role: 'status' });
    const commit = control('Confirmer cette modification dans GLPI', async () => {
      if (chat.sending || chat.pending || chat.preview?.token !== info.token) return;
      if (!(Date.parse(info.expiresAt) > Date.now())) { invalidatePreview(); status.textContent = 'Aperçu expiré. Reformulez la demande.'; return; }
      chat.sending = true; chat.preview = null; commit.hidden = true; status.textContent = 'Envoi en cours…'; env.page?.paint();
      try { status.textContent = (await env.api.call('workplace.actions.confirm', { ticketKey: action.ticketKey, token: info.token, confirmed: true })).message; }
      catch (error) { status.textContent = ''; throw error; }
      finally { chat.sending = false; env.page?.paint(); }
    }, { primary: true });
    chat.preview = { token: info.token, button: commit, status };
    box.append(el('pre', { class: 'assistant-preview', text: info.text }), el('p', { class: 'assistant-meta', text: 'Aperçu valable jusqu’au ' + formatDate(info.expiresAt) }),
      el('div', { class: 'assistant-row' }, commit), status);
  }
  return box;
}

// ----- Page -----
export async function renderRelais(ctx) {
  const { root, api, state, signal } = ctx;
  chat.thread ??= el('div', { class: 'assistant-items' });
  // The host serializes operations. On return, render the thread and Stop immediately instead of queuing
  // status calls behind the very answer the operator wants to see or interrupt.
  const enteringScope = questionScope(state.session);
  if ((chat.pending?.scope ?? chat.displayScope ?? enteringScope) !== enteringScope) clearRelaisContext();
  chat.displayScope = enteringScope;
  const returning = chat.pending && !chat.pending.controller.signal.aborted;
  let connecting = null, statusRead = 0, harnessRead = 0;
  let agent = returning ? env.agent : null, library = returning ? env.library : null;
  let harness = returning ? env.harness : null, documents = returning ? env.documents : null;
  let contextStatus = returning ? env.contextStatus : null;
  if (!returning) {
    try { agent = await api.call('relais.agent.status', {}, { signal }); }
    catch (error) {
      if (signal.aborted) return;
      if (state.session?.profile?.active === 'user') { root.append(el('p', { class: 'notice danger', role: 'alert', text: error?.message || 'L’assistance est indisponible.' })); return; }
    }
  }
  const user = state.session?.profile?.active === 'user' || agent?.profile?.active === 'user';
  if (!returning && !user) {
    const reads = await Promise.allSettled([api.call('library.relais.status', {}, { signal }), api.call('relais.harness.status', {}, { signal }),
      api.call('relais.documents.status', {}, { signal })]);
    if (reads[0].status === 'fulfilled') library = reads[0].value;
    harness = reads[1].status === 'fulfilled' && reads[1].value ? reads[1].value : { unreadable: true };
    if (reads[2].status === 'fulfilled' && Array.isArray(reads[2].value?.documents)) documents = reads[2].value;
  }
  if (signal.aborted) return;
  if (!returning) {
    try { contextStatus = await api.call('relais.chat.status', {}, { signal }); } catch { /* The host still checks the saved rules before every question. */ }
  }
  if (signal.aborted) return;
  Object.assign(env, { api, state, navigate: ctx.navigate || null, signal, user, agent, library, harness, documents, contextStatus, installations: library?.installations || [] });
  if (!returning) { env.kbza = null; adoptSources(); }
  const documentSources = value => [documentsEnabled(), ...(value?.documents || []).filter(item => item.enabled).map(item => item.id).sort()].join('|');
  let documentSourceKey = documentSources(documents);
  function acceptDocuments(value) {
    const next = documentSources(value);
    if (next !== documentSourceKey) { stopPending('sources'); resetContext(); documentSourceKey = next; }
    if (value) env.documents = value;
  }

  // Source controls and the complementary components of the conversation.
  const sourceButtons = user ? [] : ['live', 'cache'].map(source => el('button', { type: 'button', 'aria-pressed': 'false', dataset: { source },
    text: source === 'live' ? 'GLPI en direct' : 'Hors connexion', onClick: () => { switchSource(source); input.focus(); } }));
  const dot = el('span', { class: 'assistant-dot', 'aria-hidden': 'true' }), stateText = el('span');
  const stateAgain = el('button', { type: 'button', class: 'assistant-link', hidden: true, onClick: () => reachAgain() });
  const filesAllowed = !user && !isSimulation(state.session) && ['tech', 'admin'].includes(state.session?.profile?.active || agent?.profile?.active);
  function openWorkshop(section = 'files', fromChat = false) {
    if (!filesAllowed || chat.pending || chat.sending || signal.aborted) return;
    const latest = chat.thread.lastElementChild;
    const answer = latest?.matches('.assistant-msg.is-assistant:not(.is-error)')
      ? [...latest.querySelectorAll('.assistant-bubble > :is(.assistant-written,.assistant-answer,.assistant-lead,.assistant-quote,.assistant-points)')]
        .map(part => part.innerText.trim()).filter(Boolean).join('\n\n') : '';
    openRelaisFiles({ api, signal, scope: chat.scope.signal, session: state.session, section, fromChat,
      lastAnswer: answer, recall: remembers() && !oneShot?.value });
  }
  function pilot(initial = '') {
    if (!filesAllowed || chat.pending || chat.sending || signal.aborted) return;
    const restricted = !!oneShot?.value;
    openPilot({ ctx, scope: chat.scope.signal, remembers: () => !restricted && remembers(), initial });
  }
  const pilotButton = filesAllowed && ctx.navigate && ctx.pages?.length ? button('Piloter', () => pilot(), {
    icon: 'panel', title: 'Demander une vue de GLPI-AIPilot et confirmer son ouverture' }) : null;
  const workshop = filesAllowed ? button('Fichiers et Web', () => openWorkshop(), { icon: 'folder',
    title: 'Préparer une copie, masquer des colonnes, rédiger un fichier ou effectuer une recherche publique' }) : null;
  const fresh = el('button', { type: 'button', class: 'button', onClick: newConversation }, icon('plus'), el('span', { text: 'Nouvelle conversation' }));
  const power = assistantPower(api, signal, () => { if (chat.pending) stopPending('stop'); });
  const bar = el('div', { class: 'assistant-bar' },
    el('strong', { text: contextStatus?.active?.name || (user ? 'Assistance utilisateurs' : 'Chat technique') }),
    user ? null : el('div', { class: 'assistant-switch', role: 'group', 'aria-label': 'Source des réponses' }, ...sourceButtons),
    el('span', { class: 'assistant-state' }, dot, stateText, stateAgain), el('span', { class: 'assistant-bar-gap' }), pilotButton, workshop, isSimulation(state.session) ? null : power.control, fresh);
  const scopeLine = el('span', { class: 'assistant-coverage', hidden: true,
    style: { flex: '1 1 100%', minWidth: '0', whiteSpace: 'normal', overflowWrap: 'anywhere', fontSize: '12px', color: 'var(--muted)' } });
  if (!user) bar.append(scopeLine);
  let ticketTotal, historySync;
  function paintCoverage() {
    if (user || signal.aborted) return;
    scopeLine.hidden = !hasGlpiScope(state);
    if (scopeLine.hidden) { scopeLine.textContent = scopeLine.title = ''; return; }
    const offline = chat.source === 'cache';
    const other = offline && chat.installation && env.agent?.installation && chat.installation !== env.agent.installation;
    if (other) {
      scopeLine.textContent = scopeLine.title = 'Hors connexion · Fiches d’une autre installation · Total GLPI non vérifié';
      return;
    }
    const { total, date, table, titles } = ticketFigures(state.session, ticketTotal);
    const mode = offline ? 'Hors connexion · réponses locales uniquement' : state.session.cachedSource ? 'Tableau en cache' : '';
    const synced = historyFigures(historySync);
    const bge = historyBgeFigures(historySync, { compact: true });
    const search = offline || state.session.cachedSource ? '' : 'Recherche GLPI indépendante du tableau';
    scopeLine.textContent = [mode, offline ? 'Source configurée · ' + total : total, date, synced || titles, bge, table, search].filter(Boolean).join(' · ');
    scopeLine.title = (bge ? historyBgeFigures(historySync) + '. ' : '') +
      'Dernier total GLPI vérifié tous statuts hors corbeille dans les entités autorisées. ' +
      (offline || state.session.cachedSource ? 'Seules les données locales sont interrogées.' : 'La recherche directe est indépendante des filtres du tableau et de l’index local.') +
      ' Ces compteurs décrivent les données disponibles. Les sources consultées sont précisées dans chaque réponse.';
  }
  const offTotal = user ? () => {} : watchTicketTotal(api, state, receipt => { ticketTotal = receipt.value; paintCoverage(); });
  const components = user ? null : assistantComponents({ compact: true,
    navigate: setting => env.navigate?.('settings', { section: 'assistant', setting }) });
  let generationRead = 0;
  const generation = relaisGenerationControls({ choice: readGenerationPreference(), onChange: choice => {
    saveGenerationPreference(choice); void readGeneration();
  } });
  async function readGeneration() {
    const revision = ++generationRead;
    try {
      const value = await api.call('relais.generation.status', { ...readGenerationPreference(), ...reasoning() }, { signal });
      if (!signal.aborted && revision === generationRead) generation.update({ description: value.generation });
    } catch { /* Each ask validates the same immutable choices. */ }
  }
  const searchDepth = user ? null : el('select', { 'aria-label': 'Profondeur de recherche' },
    ...[['fast', 'Rapide'], ['balanced', 'Équilibrée'], ['deep', 'Approfondie']].map(([value, text]) => el('option', { value, text, selected: value === readPreference('reasoning') })));
  searchDepth?.addEventListener('change', () => { savePreference('reasoning', searchDepth.value); void readGeneration(); });
  const useMemory = el('input', { type: 'checkbox', checked: remembers() });
  const learnMemory = el('input', { type: 'checkbox', checked: learns() });
  const keepHistory = el('input', { type: 'checkbox', checked: keepsHistory() });
  useMemory.addEventListener('change', () => { savePreference('memory', useMemory.checked ? 'on' : 'off'); paint(); });
  learnMemory.addEventListener('change', () => savePreference('learning', learnMemory.checked ? 'on' : 'off'));
  keepHistory.addEventListener('change', () => { savePreference('history', keepHistory.checked ? 'on' : 'off'); paint(); });
  const indexStatus = el('span', { class: 'help', role: 'status' });
  const forgetIndex = user ? null : button('Effacer l’index du chat', async () => {
    if ((!!chat.pending || chat.sending) || !await confirmAction('Effacer l’index local de cette session GLPI ?',
      'Les titres et fiches indexés automatiquement pour ce compte et ces entités seront effacés sur ce poste. La bibliothèque, les conversations et les souvenirs KBZA sont gérés séparément.', 'Effacer')) return;
    if (signal.aborted || (!!chat.pending || chat.sending)) return;
    forgetIndex.disabled = true;
    try {
      const result = await api.call('relais.observed.forget', { confirmed: true }, { signal });
      indexStatus.textContent = 'Index du chat effacé · ' + formatNumber(result.count) + ' entrée(s) supprimée(s).';
    } catch (error) { indexStatus.textContent = error.message || 'Impossible d’effacer cet index.'; }
    finally { forgetIndex.disabled = (!!chat.pending || chat.sending); }
  });
  const preferences = el('details', { class: 'assistant-conversation-preferences' },
    el('summary', { text: 'Modèle, réflexion et mémoire' }),
    el('p', { class: 'help', text: user ? 'Le modèle disponible dépend de la configuration de ce poste.'
      : 'Modèle sélectionné : ' + (selectedAssistantModel(agent)?.name || 'aucun modèle installé') + '. Le catalogue se trouve dans Réglages › Assistant.' }),
    el('p', { class: 'help', text: assistantRequirements }),
    searchDepth ? el('label', {}, 'Profondeur de recherche ', searchDepth) : null, generation.node,
    el('label', {}, useMemory, ' Autoriser le rappel KBZA pour l’IA conversationnelle'),
    el('label', {}, keepHistory, ' Conserver mes conversations pour les retrouver et les continuer'),
    el('label', {}, learnMemory, ' Apprendre de mes conversations'),
    user ? null : el('div', {}, el('p', { class: 'help', text: 'En direct, avec rappel, conservation et apprentissage, le chat indexe les titres et les fiches consultés sur ce poste. Pour effacer cet index, connectez-vous au même périmètre GLPI.' }), forgetIndex, indexStatus),
    el('p', { class: 'help', text: 'Vous pouvez conserver les échanges sans en extraire de nouveaux souvenirs. Si la conservation est désactivée, les nouveaux échanges ne sont pas enregistrés ni appris.' }),
    el('p', { class: 'help', text: 'Les réponses proposées sont conservées comme propositions. Une résolution n’est retenue comme confirmée que si son résultat est établi. Les souvenirs peuvent être consultés, corrigés et oubliés.' }));
  const documentSwitch = user ? null : el('input', { type: 'checkbox', checked: documentsEnabled() });
  const documentState = el('span', { class: 'assistant-documents-scope-state', role: 'status' });
  const documentScope = user ? null : el('div', { class: 'assistant-documents-scope' },
    button('Documents', () => openRelaisDocuments({ api, signal,
      navigate: setting => env.navigate?.('settings', { section: 'assistant', setting }),
      onChange: value => {
        if (signal.aborted) return;
        ++statusRead; acceptDocuments(value);
        if (!chat.thread.childElementCount && !env.agent?.available && hasDocuments() && readPreference('source') === 'auto') switchSource('cache', { note: false });
        paint();
      } }), { icon: 'folder' }),
    el('label', { class: 'assistant-document-enabled' }, documentSwitch, 'Chercher dans les documents'), documentState);
  const oneShot = user ? null : el('select', { 'aria-label': 'Sources pour la prochaine demande', title: 'Une seule demande. Tickets seuls, documents seuls et recherche sans rappel se font sans modèle ni enregistrement.' },
    ...[['', 'Sources habituelles'], ['tickets', 'Tickets seuls'], ['documents', 'Documents seuls'], ['conversations', 'Chercher dans mes conversations'], ['isolated', 'Sans rappel ni modèle']]
      .map(([value, text]) => el('option', { value, text })));
  let omit = null;
  if (oneShot) documentScope.append(oneShot);
  function clearOmission() {
    omit = null; oneShot?.querySelector('option[value="omit"]')?.remove();
  }
  oneShot?.addEventListener('change', () => { clearOmission(); paint(); });
  documentSwitch?.addEventListener('change', () => {
    savePreference('documents', documentSwitch.checked ? 'on' : 'off');
    // Sources excluded from a later question must not survive in its conversational context.
    acceptDocuments(env.documents); paint();
  });

  // Empty state, thread and composer.
  const intro = el('div', { class: 'assistant-empty' });
  const log = el('div', { class: 'assistant-thread', role: 'log', 'aria-live': 'polite', 'aria-label': 'Conversation' }, chat.thread);
  const gate = el('div', { class: 'assistant-gate', role: 'status' });
  const input = el('textarea', { class: 'assistant-input', id: 'assistant-input', rows: 1, spellcheck: true, 'aria-describedby': 'assistant-hint' });
  const label = el('label', { class: 'assistant-sr', htmlFor: 'assistant-input', text: user ? 'Décrire le problème' : 'Question à l’assistant' });
  const sendButton = el('button', { type: 'button', class: 'button primary assistant-send', onClick: event => {
    if (!chat.pending) submit();
    else if (event.detail <= 1) stopPending('stop');
  } });
  // A refused question is announced; the keyboard hint is written again only after a warning, never at each key.
  const hint = el('p', { class: 'assistant-hint', id: 'assistant-hint', 'aria-live': 'polite' });
  const composer = el('form', { class: 'assistant-composer', onSubmit: event => { event.preventDefault(); submit(); } },
    label, el('div', { class: 'assistant-compose-box' }, input, sendButton), hint);
  const journal = user ? null : relaisJournal({ api, signal, thread: chat.thread });
  const queue = user ? null : assistantQueue();
  const shortcuts = el('details', { class: 'assistant-shortcuts' }, el('summary', { text: 'Navigation au clavier' }),
    el('p', { text: 'Alt+Q rejoint la saisie. Entrée envoie la question, Maj+Entrée crée une ligne et Alt+S arrête la réponse.' }),
    el('p', { text: 'Dans la palette, choisissez Dernière réponse, Première source ou Source suivante. Entrée ouvre la fiche. Revenez dans l’application avec Alt+Tab, puis Alt+R rejoint le renvoi d’origine.' }));
  const page = el('section', { class: 'assistant' + (user ? ' is-user' : ''), 'aria-label': 'Assistant' },
    bar, queue?.node, shortcuts, components ? el('details', { class: 'assistant-status-fold', open: !chat.thread.childElementCount && !window.matchMedia('(max-width: 760px), (max-height: 820px)').matches },
      el('summary', {}, 'Moteurs, index et reclasseur', components.caption), components.node) : null, preferences, documentScope, journal?.node, el('div', { class: 'assistant-stage' }, intro, log), gate, composer);
  const history = relaisConversations({ api, signal,
    getScope: () => ({ source: chat.source, installation: chat.source === 'live' ? env.agent?.installation || '' : chat.installation }),
    onNew: newConversation,
    onOpen: value => {
      if (chat.pending || chat.sending || signal.aborted) return;
      resetContext({ keepHistory: true }); chat.id = value.id; chat.title = value.title; chat.readOnly = !value.restorable;
      chat.resumedSubject = value.messages.filter(m => !m.withheld && m.complete && m.role === 'user').at(-1)?.content || value.title;
      chat.thread.replaceChildren(el('h2', { class: 'assistant-history-title', text: value.title }),
        el('div', { class: 'assistant-row' }, el('small', { text: 'Sujet repris. Si le service ou l’entité a changé, repartez sans ce contexte.' }),
          control('Repartir sans ce contexte', newConversation)));
      for (const message of value.messages) {
        const content = message.withheld ? 'Message masqué : ses sources ne sont plus accessibles dans votre session.' : message.content;
        let item;
        if (message.role === 'user') item = operatorMessage(content);
        else { const reply = assistantMessage(); reply.bubble.append(el('p', { class: 'assistant-history-text', text: content })); item = reply.node; }
        item.dataset.message = message.id;
        item.querySelector('.assistant-bubble')?.append(el('p', { class: 'assistant-meta', text: formatDate(message.at)
          + (!message.complete ? ' · Passage incomplet : chargez les messages précédents ou la suite.' : '') }));
        if (message.correctionNotice) item.querySelector('.assistant-bubble')?.append(el('p', { class: 'assistant-history-correction', text: message.correctionNotice }));
        if (!user && !message.withheld && message.complete) item.querySelector('.assistant-bubble')?.append(branchMessage({
          value, message, chat, signal, onBranch: (text, refs) => { newConversation(); chat.branchRefs = refs; env.page?.prepare(text, 'branch'); }
        }));
        chat.thread.append(item);
      }
      chat.thread.append(el('p', { class: 'assistant-divider', text: value.hasBefore || value.hasMore
        ? 'Une partie du fil reste à charger dans Conversations. La prochaine question reprendra les derniers échanges autorisés.'
        : 'Conversation conservée. Les accès aux sources sont vérifiés à nouveau pour chaque question.' }));
      history.setSelected(value.id); paint();
      if (value.selectedMessageId) [...chat.thread.children].find(item => item.dataset.message === value.selectedMessageId)?.scrollIntoView({ block: 'center' });
      if (value.restorable) input.focus({ preventScroll: true });
    },
    onDelete: id => { if (chat.id === id) newConversation(); },
    onRename: value => { if (chat.id === value.id) { chat.title = value.title; const title = chat.thread.querySelector('.assistant-history-title'); if (title) title.textContent = value.title; } }
  });
  root.classList.add('assistant-layout');
  const historyPanel = el('details', { class: 'assistant-history-panel' }, el('summary', { text: 'Mes conversations' }), history.node);
  root.append(el('div', { class: 'assistant-workspace' }, historyPanel, page));
  // Follow the actual two-column layout, including zoom and the navigation rail.
  // Choose only the initial state so resizing never overrides a manual toggle.
  historyPanel.open = getComputedStyle(historyPanel).position === 'sticky';

  input.addEventListener('keydown', event => {
    if (event.key !== 'Enter' || event.shiftKey || event.altKey || event.ctrlKey || event.metaKey || event.isComposing) return;
    // Enter never stops a reply: a question typed meanwhile waits for the send button.
    event.preventDefault(); if (!chat.pending) submit();
  });
  // After a few minutes without a question the engine leaves the memory of the computer. It comes back while the next question is being written.
  let woken = 0;
  const warm = () => {
    woken = Date.now();
    void Promise.resolve(api.call('relais.warm', { ...assistantEngines(), ...reasoning(), ...readGenerationPreference() }, { signal })).catch(() => {});
  };
  input.addEventListener('input', () => {
    if (!chat.pending && !chat.sending && Date.now() - Math.max(woken, chat.answered || 0) > AWAKE) warm();
    invalidatePreview();
    if (hint.hasAttribute('data-said')) { hint.classList.remove('is-warning'); paintHint(); }
    fit();
  });
  readPastedPictures(input, { api, signal, limit: () => input.maxLength, tell(text, wrong) { if (wrong) hintWarning(text); else { hint.classList.remove('is-warning'); paintHint(text); } } });
  sendButton.setAttribute('aria-keyshortcuts', 'Alt+S');
  input.setAttribute('aria-keyshortcuts', 'Alt+Q');
  page.addEventListener('focusin', event => {
    const card = event.target.closest?.('.assistant-source');
    if (card && proofReturn?.card !== card) rememberProof(card);
  }, { signal });
  document.addEventListener('keydown', event => {
    if (event.isComposing || event.defaultPrevented || !page.isConnected || document.querySelector('dialog[open]')) return;
    if (event.altKey && !event.ctrlKey && !event.shiftKey && !event.metaKey) {
      if (event.code === 'KeyQ') { event.preventDefault(); input.focus(); }
      if (event.code === 'KeyS' && chat.pending) { event.preventDefault(); stopPending('stop'); input.focus(); }
      if (event.code === 'KeyR') { event.preventDefault(); returnToProof(true); }
    } else if (event.key === 'Enter' && event.target.classList?.contains('assistant-source')) {
      const open = event.target.querySelector('.assistant-row button');
      if (open) { event.preventDefault(); rememberProof(event.target); open.click(); }
    }
  }, { signal });
  window.addEventListener('focus', () => {
    if (proofReturn?.away) { proofReturn.away = false; returnToProof(true); }
  }, { signal });
  window.addEventListener('blur', () => {
    if (proofReturn && proofReturn.card.contains(document.activeElement)) proofReturn.away = true;
  }, { signal });
  const compact = window.matchMedia('(max-width: 760px), (max-height: 580px)');
  const fold = () => {
    const engines = page.querySelector('.assistant-status-fold');
    if (compact.matches) {
      if (engines) engines.open = false;
      preferences.open = false; historyPanel.open = false;
      for (const section of page.querySelectorAll('.assistant-engine-summary')) if (!section.dataset.searchOnly) section.open = false;
    }
  };
  compact.addEventListener('change', fold, { signal }); fold();
  // The field grows with the question, up to the height set by the style sheet.
  function fit() { input.style.height = 'auto'; input.style.height = input.scrollHeight + 'px'; }
  function submit() {
    if (chat.pending || chat.sending) return;
    let mode = oneShot?.value;
    const intent = filesAllowed && mode !== 'conversations' && workshopIntent(input.value);
    if (intent) {
      openWorkshop(intent, true);
      input.value = ''; fit(); clearOmission(); oneShot.value = ''; paint();
      return;
    }
    if (pilotButton && !mode && pilotIntent(ctx, input.value)) {
      pilot(input.value.trim()); input.value = ''; fit(); return;
    }
    if (!user && !mode) mode = writtenSource(input.value);
    if (mode === 'conflict') { hintWarning('Choisissez les sources de la demande. Les restrictions indiquées sont incompatibles.'); return; }
    if (mode === 'conversations' && input.value.trim()) {
      historyPanel.open = true; void history.search(input.value); oneShot.value = ''; paint(); return;
    }
    if (mode === 'branch' && !chat.branchRefs) { hintWarning('Sélectionnez les hypothèses dans la conversation d’origine.'); return; }
    if (mode === 'omit' && (!omit || omit.id !== chat.id || input.value.trim() !== omit.question)) {
      clearOmission(); hintWarning('Question modifiée. Choisissez à nouveau les sources.'); return;
    }
    const sent = send(input.value, mode === 'omit' ? { omitMemory: omit.item } : mode === 'branch' ? { branch: true } : mode === 'isolated' ? { withoutMemory: true } : mode ? { only: mode } : {});
    if (sent) {
      clearOmission(); if (oneShot) oneShot.value = ''; input.value = ''; fit();
      if (!chat.draft?.editing && sent !== 'correction') input.focus();
    }
  }
  function ready() { return !chat.readOnly && (chat.source === 'live' ? !!env.agent?.available : !user); }
  function paintHint(text = '') {
    hint.toggleAttribute('data-said', !!text);
    hint.replaceChildren(...(text ? [text] : [el('kbd', { text: 'Entrée' }), ' envoyer · ', el('kbd', { text: 'Maj+Entrée' }), ' nouvelle ligne · ',
      el('kbd', { text: 'Alt+Q' }), ' saisie · ', el('kbd', { text: 'Alt+S' }), ' arrêter · ', el('kbd', { text: 'Alt+R' }), ' retour à la citation']));
  }

  let ticker = 0, asking = false;
  const recallEnabled = () => chat.pending?.recall ?? (remembers() && !['tickets', 'documents', 'conversations', 'isolated', 'branch'].includes(oneShot?.value));
  function paintComponents() {
    components?.update({ agent: env.agent, library: env.library, harness: env.harness, documents: env.documents, kbza: env.kbza,
      history: chat.source === 'live' ? historySync : null, recall: recallEnabled(), source: chat.source });
  }
  const offHistory = user ? () => {} : watchTicketHistory(ctx, ({ model }) => {
    historySync = model;
    paintCoverage();
    paintComponents();
  });
  function paint() {
    if (signal.aborted) return;
    const live = chat.source === 'live', available = ready(), busy = !!chat.pending || chat.sending;
    const noModel = !recallEnabled();
    generation.update({ disabled: busy || noModel });
    useMemory.disabled = keepHistory.disabled = busy;
    if (forgetIndex) forgetIndex.disabled = busy;
    learnMemory.disabled = busy || !keepHistory.checked;
    learnMemory.checked = learns();
    if (oneShot) oneShot.disabled = busy;
    history.node.inert = busy; history.node.setAttribute('aria-busy', String(busy));
    if (searchDepth) searchDepth.disabled = busy;
    for (const node of sourceButtons) { node.setAttribute('aria-pressed', String(node.dataset.source === chat.source)); node.disabled = busy; }
    // The session stays open on this computer while GLPI is down, or after GLPI has ended it.
    const reach = live && available ? env.agent?.reach?.state : '', silent = reach === 'silent', closed = reach === 'closed';
    const tone = available ? (silent || closed ? 'warn' : 'ok') : live && env.agent?.canConnect ? 'warn' : 'off';
    dot.dataset.tone = tone;
    stateAgain.hidden = user || !silent && !closed; stateAgain.disabled = busy || asking;
    stateAgain.textContent = closed ? 'Ouvrir GLPI' : 'Réessayer';
    stateText.textContent = asking ? 'GLPI est interrogé de nouveau…' : silent ? 'GLPI n’a pas répondu ' + moment(env.agent.reach.at) : closed ? 'Session GLPI à rouvrir'
      : user ? (available ? 'Connecté à GLPI' : 'Connexion requise')
      : live ? (available ? 'Session GLPI ouverte' : env.agent?.canConnect ? 'Session GLPI à ouvrir' : 'Indisponible avec la source actuelle')
        : chat.installation ? 'Fiches de ' + hostOf(chat.installation) : hasDocuments() ? 'Documents de ce poste' : 'Conversation et mémoire de ce poste';
    power.update(env.agent?.sleeping);
    if (env.agent?.sleeping) stateText.textContent += ' · IA en veille jusqu’à la prochaine question';
    else if (noModel) stateText.textContent += ' · Recherche sans modèle';
    else if (env.kbza?.state === 'preparing') stateText.textContent += ' · En attente de KBZA';
    else if (env.kbza?.available === false) stateText.textContent += ' · Recherche sans modèle (KBZA indisponible)';
    paintCoverage();
    paintComponents();
    queue?.show(env, !!chat.pending);
    if (documentSwitch) {
      documentSwitch.checked = documentsEnabled(); documentSwitch.disabled = busy;
      const activeDocuments = (env.documents?.documents || []).filter(item => item.enabled), passages = activeDocuments.reduce((sum, item) => sum + (item.passages || 0), 0);
      const indexed = activeDocuments.reduce((sum, item) => sum + (item.indexed || 0), 0), job = env.documents?.job;
      documentState.textContent = !documentsEnabled() ? 'Exclus de la recherche'
        : job?.state === 'working' || job?.state === 'paused' ? job.message || 'Préparation des documents en cours'
          : activeDocuments.length ? plural(activeDocuments.length, 'document activé', 'documents activés') + ' · BGE ' + formatNumber(indexed) + ' / ' + formatNumber(passages) + ' passages'
            : 'Importez vos procédures et tableaux';
    }
    if (workshop) workshop.disabled = busy;
    if (pilotButton) pilotButton.disabled = busy;
    fresh.disabled = chat.sending;
    input.maxLength = LIMITS[chat.source] || LIMITS.live;
    input.placeholder = user ? 'Appareil, logiciel, message d’erreur…' : live ? 'Question, numéro de ticket ou modification…' : 'Symptôme, logiciel ou message d’erreur…';
    composer.hidden = !available; gate.hidden = available;
    if (available) { fit(); gateKey = ''; }
    sendButton.disabled = chat.sending;
    // While a reply runs, the button stops it: a plain button, not the call to action.
    sendButton.classList.toggle('is-stop', !!chat.pending);
    sendButton.classList.toggle('primary', !chat.pending);
    sendButton.replaceChildren(icon(chat.pending ? 'close' : 'arrow'), el('span', { text: chat.pending ? 'Arrêter' : 'Envoyer' }));
    paintIntro(available); if (!available) paintGate();
    clearInterval(ticker);
    if (chat.pending) { tick(); ticker = setInterval(tick, 1000); }
  }
  function tick() {
    if (!chat.pending) return clearInterval(ticker);
    const now = performance.now(), wall = Date.now();
    const deltaPerf = Math.max(0, now - (chat.pending.lastTickPerf ?? now));
    const deltaWall = Math.max(0, wall - (chat.pending.lastTickWall ?? wall));
    // Another page stops the ticker too: only the gap between the two clocks tells then that the workstation slept.
    const away = chat.pending.away === true; chat.pending.away = false;
    if (Math.abs(deltaWall - deltaPerf) >= 15000 || !away && deltaWall >= 20000) chat.pending.sleepDetected = true;
    chat.pending.lastTickPerf = now;
    chat.pending.lastTickWall = wall;
    const totalMs = Math.max(now - chat.pending.started, wall - (chat.pending.startedWall ?? wall));
    if (chat.pending.background && totalMs >= 45000) chat.pending.background.hidden = false;
    chat.pending.clock.dataset.elapsedUi = String(Math.round(totalMs));
    chat.pending.clock.textContent = 'Total ' + elapsed(totalMs)
      + (chat.pending.phaseAt ? ' · étape ' + elapsed(now - chat.pending.phaseAt) : '')
      + (chat.pending.sleepDetected ? ' · reprise après pause' : '');
  }
  // The empty state and the gate are rebuilt only when what they say changes: a refresh of the header keeps the focus
  // where it is, an error beside the connection stays, and the gate is not announced again.
  let introKey = '', gateKey = '';
  function paintIntro(available) {
    intro.hidden = chat.thread.childElementCount > 0;
    const live = chat.source === 'live', meaning = env.agent?.meaning;
    const offered = available && !user && !!meaning && !meaning.installed && !!selectedAssistantModel(env.agent);
    const key = [live, available, offered, hasDocuments(), !!chat.installation].join('|');
    if (intro.hidden || key === introKey) return;
    introKey = key;
    const [title, text] = user ? ['Décrire le problème', 'L’assistant cherche une solution vérifiée dans GLPI. Sans solution, il prépare une demande à relire avant son envoi au service informatique.']
      : live ? ['Interroger GLPI en direct', 'Rechercher des tickets, lire une fiche, retrouver une solution ou préparer une modification. Chaque réponse cite ses sources ; aucune modification ne part sans confirmation.']
        : hasDocuments() ? ['Interroger vos connaissances', 'L’assistant cherche dans les documents activés et les tickets conservés. Chaque citation ouvre le passage exact de sa source.']
          : ['Poser une question', 'Comme à un collègue : l’assistant cherche dans les tickets résolus de ce poste, explique ce qui a réglé le problème et montre d’où vient chaque phrase.'];
    intro.replaceChildren(...[el('span', { class: 'assistant-empty-icon', 'aria-hidden': 'true' }, icon('spark')), el('h2', { text: title }), el('p', { text }),
      offered ? el('p', { class: 'assistant-empty-note' }, 'Le modèle a besoin de BGE. Pour l’utiliser, ', el('button', { type: 'button', class: 'assistant-link',
        text: 'ajoutez la recherche par le sens (' + formatNumber(meaning.downloadBytes / 1e9, { maximumFractionDigits: 1 }) + ' Go)',
        onClick: () => env.navigate?.('settings', { section: 'assistant', setting: 'assistant-meaning' }) }), '.') : null].filter(Boolean));
  }
  function paintGate() {
    const live = chat.source === 'live', parts = [];
    const key = [chat.readOnly, live, !!connecting, !!env.agent?.canConnect, env.installations.length > 0, hasDocuments()].join('|');
    if (key === gateKey) return;
    gateKey = key;
    if (chat.readOnly) parts.push(el('p', { text: 'Cette conversation est consultable en lecture seule. Ouvrez une nouvelle conversation pour poser une question dans votre périmètre actuel.' }),
      el('div', { class: 'assistant-row' }, button('Nouvelle conversation', newConversation, { icon: 'plus' })));
    else if (connecting) parts.push(el('p', { text: 'Terminer la connexion dans la fenêtre GLPI. La conversation s’ouvre au retour.' }),
      el('div', { class: 'assistant-row' }, el('button', { type: 'button', class: 'button', text: 'Interrompre la connexion', onClick: () => connecting?.abort() })));
    else if (live) {
      parts.push(el('p', { text: env.agent?.canConnect ? (user ? 'Connexion avec le compte GLPI requise pour ouvrir l’assistance.' : 'Ouvrir une session GLPI pour interroger les tickets en direct.')
        : user ? 'La connexion est indisponible sur ce poste. Contacter le service informatique.' : 'GLPI en direct est indisponible avec la source actuelle : fichier, simulation ou portail non configuré.' }));
      const actions = [];
      if (env.agent?.canConnect) actions.push(el('button', { type: 'button', class: 'button primary', onClick: connect }, icon('arrow'), el('span', { text: 'Se connecter à GLPI' })));
      if (!user && env.installations.length) actions.push(el('button', { type: 'button', class: 'button', text: 'Interroger les fiches conservées', onClick: () => switchSource('cache') }));
      if (!user && hasDocuments()) actions.push(el('button', { type: 'button', class: 'button', text: 'Interroger les documents', onClick: () => switchSource('cache') }));
      if (actions.length) parts.push(el('div', { class: 'assistant-row' }, ...actions));
    } else {
      parts.push(el('p', { text: 'Aucune fiche conservée sur ce poste. Les tickets résolus se collectent depuis Données.' }),
        el('p', { class: 'help', text: 'Vous pouvez aussi importer des procédures et tableaux avec le bouton Documents, puis activer leur recherche.' }));
      if (env.navigate) parts.push(el('div', { class: 'assistant-row' }, el('button', { type: 'button', class: 'button', text: 'Ouvrir Données', onClick: () => env.navigate('data') })));
    }
    // A button of the gate that changes keeps the keyboard in the gate.
    const focused = gate.contains(document.activeElement);
    gate.replaceChildren(...parts);
    if (focused) gate.querySelector('button')?.focus();
  }
  /** A session of GLPI was just opened. When it is not the one of the person before, nothing of their conversation stays. */
  function entered(session) {
    const former = state.session?.account;
    state.session = session;
    if (former && session.account && former !== session.account) { clearRelaisContext(); void history.clearSearch(); }
    chat.displayScope = questionScope(session);
  }
  async function connect() {
    if (connecting) return;
    const pending = new AbortController(); connecting = pending;
    const stop = () => pending.abort(); signal.addEventListener('abort', stop, { once: true });
    paint();
    try {
      const connected = await api.call('relais.agent.connect', {}, { signal: pending.signal });
      if (signal.aborted || pending.signal.aborted) return;
      if (connected.session) entered(connected.session);
      env.agent = await api.call('relais.agent.status', {}, { signal });
      if (signal.aborted) return;
      connecting = null; switchSource('live'); paint();
      if (ready()) input.focus();
    } catch (error) {
      if (!pending.signal.aborted && !signal.aborted) { connecting = null; paint(); gate.append(el('p', { class: 'assistant-inline-error', role: 'alert', text: error?.message || 'La connexion n’a pas abouti.' })); }
    } finally {
      if (connecting === pending) connecting = null;
      signal.removeEventListener('abort', stop);
      if (!signal.aborted && !gate.querySelector('.assistant-inline-error')) paint();
    }
  }
  /** GLPI is asked again when the person wants to know, never by itself. Where the session is over, its window comes forward for the sign-in. */
  async function reachAgain() {
    if (asking || connecting || chat.pending) return;
    const over = env.agent?.reach?.state === 'closed';
    asking = true; paint();
    let refused = null;
    try {
      const opened = await api.call(over ? 'collect.connect' : 'relais.agent.connect', {}, { signal });
      if (!over && opened?.session) entered(opened.session);
    } catch (error) { refused = error; }
    asking = false;
    if (signal.aborted) return;
    await recheck();
    const reach = env.agent?.reach?.state;
    if (over && !refused) hintWarning('Connectez-vous dans la fenêtre de GLPI, puis posez votre question.');
    else if (reach === 'silent') hintWarning('GLPI ne répond toujours pas.' + (env.installations.length ? ' « Hors connexion » interroge les fiches de ce poste.' : ''));
    else if (refused) hintWarning(refused.message || 'GLPI n’a pas pu être ouvert.');
    else { hint.classList.remove('is-warning'); paintHint('GLPI répond de nouveau.'); }
    input.focus();
  }
  // The header after an answer: how GLPI took it. A user whose session ended is shown the connection again.
  async function recheck() {
    const latest = await api.call('relais.agent.status', {}, { signal }).catch(() => null);
    if (latest && !signal.aborted) { env.agent = latest; paint(); }
  }
  async function refreshComponents() {
    const generation = ++harnessRead;
    const [latest, kbza] = await Promise.all([
      api.call('relais.harness.status', {}, { signal }).catch(() => null),
      api.call('relais.kbza.status', { source: chat.source, installation: chat.source === 'live' ? env.agent?.installation || '' : chat.installation, rerank: true }, { signal }).catch(() => ({ unreadable: true }))
    ]);
    if (signal.aborted || generation !== harnessRead || env.page?.paint !== paint) return;
    env.harness = latest || { unreadable: true };
    env.kbza = kbza;
    paint();
  }
  // A reply that fits above the composer is shown whole at the end of the thread; a longer one is read from its question.
  function settle(node) {
    const scroller = root.closest('.workspace,.relais-user-main');
    if (signal.aborted || !node.isConnected || !scroller) return;
    const behavior = reduced() ? 'auto' : 'smooth';
    const question = node.previousElementSibling?.classList.contains('is-operator') ? node.previousElementSibling : node;
    const room = scroller.clientHeight - (composer.hidden ? gate : composer).offsetHeight - 24;
    if (node.getBoundingClientRect().bottom - question.getBoundingClientRect().top <= room) scroller.scrollTo({ top: scroller.scrollHeight, behavior });
    else question.scrollIntoView({ block: 'start', behavior });
  }
  // While a text grows, the end stays in view for whoever is already reading it there.
  function follow(node) {
    const scroller = root.closest('.workspace,.relais-user-main');
    if (signal.aborted || !node.isConnected || !scroller) return;
    if (scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 160) scroller.scrollTop = scroller.scrollHeight;
  }
  function fill(text) { input.value = text; fit(); input.focus(); input.select(); }
  function hintWarning(text) { paintHint(text); hint.classList.add('is-warning'); }
  activity(chat.pending ? 'working' : 'idle');
  env.page = { ready, paint, settle, follow, fill, stopTicker: () => clearInterval(ticker), prepare(text, mode, item) {
    clearOmission();
    if (oneShot && mode === 'omit') {
      omit = { item, question: text, id: chat.id };
      oneShot.append(el('option', { value: 'omit', text: 'Un souvenir écarté · envoyer pour relancer' }));
    }
    if (oneShot && mode === 'branch' && !oneShot.querySelector('option[value="branch"]'))
      oneShot.append(el('option', { value: 'branch', text: 'Nouvelle piste · hypothèses choisies' }));
    if (oneShot) { oneShot.value = mode; paint(); }
    fill(text);
  }, recheck, refreshComponents, history, journal, hint: hintWarning, focus: () => input.focus() };

  const offVectors = user ? () => {} : api.on('relais.vectors.progress', event => {
    if (!event || !env.agent || signal.aborted) return;
    env.agent.vectors = event;
    paintComponents();
  });
  // The state shown in the header follows the session and the library while the page is open.
  let refresh = 0;
  const reread = () => {
    clearTimeout(refresh);
    refresh = setTimeout(async () => {
      const generation = ++statusRead, harnessGeneration = ++harnessRead;
      try {
        const [nextAgent, nextLibrary, nextHarness, nextDocuments] = await Promise.all([api.call('relais.agent.status', {}, { signal }),
          user ? Promise.resolve(null) : api.call('library.relais.status', {}, { signal }),
          user ? Promise.resolve(null) : api.call('relais.harness.status', {}, { signal }).catch(() => ({ unreadable: true })),
          user ? Promise.resolve(null) : api.call('relais.documents.status', {}, { signal }).catch(() => null)]);
        if (signal.aborted || generation !== statusRead) return;
        env.agent = nextAgent; if (nextLibrary) { env.library = nextLibrary; env.installations = nextLibrary.installations || []; }
        if (harnessGeneration === harnessRead) env.harness = nextHarness;
        if (Array.isArray(nextDocuments?.documents)) acceptDocuments(nextDocuments);
        adoptSources({ refresh: true }); paint(); void history.refresh();
      } catch { /* The header keeps its last state. */ }
    }, 300);
  };
  const offSession = api.on('session.changed', session => {
    const next = questionScope(session);
    if (chat.displayScope !== next) {
      clearRelaisContext(); chat.displayScope = next;
      void history.clearSearch();
    }
    reread();
  }), offLibrary = user ? () => {} : api.on('library.changed', reread);
  const offPower = api.on('relais.power', event => {
    if (signal.aborted) return;
    if (env.agent) env.agent.sleeping = event.sleeping;
    if (!event.sleeping) env.kbza = null;
    paint();
    reread();
    if (!event.sleeping && !chat.pending) {
      void history.refresh();
      if (!user) void refreshComponents();
    }
  });
  const offChat = api.on('relais.chat.changed', () => { stopPending('sources'); resetContext(); chat.thread.replaceChildren(); reread(); });
  const offKbza = api.on('relais.kbza.stored', event => { memory.stored(event); void history.refresh(); if (!user) void refreshComponents(); });
  const onSpaceCleared = event => {
    const currentInstallation = chat.source === 'live' ? env.agent?.installation || '' : chat.installation;
    if (signal.aborted || event.detail?.source !== chat.source || event.detail?.installation !== currentInstallation) return;
    stopPending('memory'); resetContext(); chat.thread.replaceChildren();
    paint(); void history.clearSearch();
    if (!user) void refreshComponents();
  };
  window.addEventListener('pilot:kbza-space-cleared', onSpaceCleared, { signal });
  const offHarness = user ? () => {} : api.on('relais.harness.progress', reread), offInstall = user ? () => {} : api.on('relais.agent.install.progress', reread);
  const offIndex = user ? () => {} : api.on('library.index.progress', event => {
    if (env.agent && event?.state) env.agent.titleActivity = { state: event.state, phase: event.phase, running: ['working','paused'].includes(event.state) };
    queue?.show(env, !!chat.pending); reread();
  });
  const offDocuments = user ? () => {} : api.on('relais.documents.progress', event => {
    if (env.documents && event) env.documents.job = event.job || event;
    paint(); reread();
  });
  let left = false;
  const leave = () => {
    if (left) return; left = true;
    if (chat.pending) chat.pending.away = true;
    clearInterval(ticker); clearTimeout(refresh); offSession(); offLibrary(); offVectors(); offHarness(); offInstall(); offDocuments(); offIndex(); offPower(); offChat(); offKbza(); offTotal(); offHistory(); journal?.dispose();
    window.removeEventListener('pilot:kbza-space-cleared', onSpaceCleared);
    invalidatePreview(); chat.draft?.pause?.();
    history.dispose();
    if (env.page?.paint === paint) env.page = null;
    chat.thread.remove();
  };
  signal.addEventListener('abort', leave, { once: true });
  if (returning) env.page.refreshAfterReturn = () => {
    delete env.page.refreshAfterReturn;
    reread(); void readGeneration();
    if (!user) void journal.load();
  };
  paintHint(); paint();
  history.setSelected(chat.id); if (!returning) void history.refresh();
  if (chat.thread.lastElementChild) requestAnimationFrame(() => {
    if (signal.aborted || !chat.thread.lastElementChild) return;
    chat.pending?.viewer?.refresh();
    settle(chat.thread.lastElementChild);
  });
  const handed = ctx.params?.question;
  if (handed) {
    // The assistant's page passes on what GLPI itself must answer. It is read once: a refresh must not ask it again.
    delete ctx.params.question;
    if (!chat.pending && !chat.sending && ready()) {
      append(el('p', { class: 'assistant-divider', text: 'Demande transmise par l’assistant.' }));
      if (!send(handed)) input.value = handed;
    } else input.value = handed;
    fit();
  }
  if (returning) return leave;
  if (!user) input.focus({ preventScroll: true });
  // The host reads in advance what never changes, so that a first answer starts at once. Nothing here waits for it.
  void readGeneration();
  if (!user) { void refreshComponents(); void journal.load(); }
  warm();
  return leave;
}

// The source of a new conversation follows the preference of Réglages when the page opens; an open thread keeps its own,
// and a refresh of the header never overrides the source chosen on the page.
function adoptSources({ refresh = false } = {}) {
  const installations = env.installations, preferred = readPreference('installation');
  const installation = installations.includes(preferred) ? preferred : installations.includes(chat.installation) ? chat.installation : installations[0] || '';
  if (installation !== chat.installation) {
    // Without any installation left, the gate of the page says why instead.
    if (chat.source === 'cache' && chat.installation && installation && chat.thread.childElementCount)
      append(el('p', { class: 'assistant-divider', text: 'Fiches conservées de ' + hostOf(installation) + '. Les questions suivantes repartent de zéro.' }));
    if (chat.installation) { stopPending('sources'); resetContext(); chat.thread.replaceChildren(); }
    chat.installation = installation; chat.asked = []; chat.exchange = null;
  }
  if (env.user) { chat.source = 'live'; return; }
  if (chat.source && (refresh || chat.thread.childElementCount)) return;
  const preference = readPreference('source');
  chat.source = preference === 'live' || preference === 'cache' ? preference : env.agent?.available ? 'live' : 'cache';
}

export const pages = [{ id: 'relais', title: 'Atelier', icon: 'layers', group: 'Espaces', render: renderRelais }];
