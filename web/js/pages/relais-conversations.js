import { el, button, field, toolbar, dialog, formatDate } from '../ui.js';
import { openKbzaSpaceClear, forgetImpact } from './assistant-kbza.js';

const PAGE = 30, MESSAGES = 40;
const at = value => value && Number.isFinite(new Date(value).getTime()) ? formatDate(value) : 'Date non précisée';
const idOf = value => typeof value === 'string' ? value : '';
const titleOf = value => typeof value === 'string' && value.trim() ? value : 'Conversation sans titre';
const roleOf = value => value === 'user' ? 'Vous' : 'Assistant';
const sourceList = value => Array.isArray(value) ? value.map(source => ({ key: idOf(source?.key), ticket: source?.ticket || null,
  document: source?.document || null, label: idOf(source?.label), conversation: source?.conversation || null })) : [];

// Display data only. Stored text is never turned into a system instruction, command or a pending action by this module.
export function conversationPage(value) {
  if (!value || typeof value.id !== 'string' || !Array.isArray(value.messages)) throw new Error('L’historique renvoyé est incomplet. Réessayez.');
  return {
    id: value.id, title: titleOf(value.title), restorable: value.restorable === true,
    anchor: idOf(value.anchor), before: value.before || null, hasBefore: value.hasBefore === true,
    after: value.after || null, hasMore: value.hasMore === true, unverified: value.unverified === true,
    messages: value.messages.filter(message => message && ['user', 'assistant'].includes(message.role)).map(message => ({
      id: idOf(message.id), role: message.role, content: message.withheld ? '' : idOf(message.content), at: message.at || null,
      sources: message.withheld ? [] : sourceList(message.sources), withheld: message.withheld === true, complete: message.complete !== false,
      offset: Number.isSafeInteger(message.offset) && message.offset >= 0 ? message.offset : 0,
      totalChars: Number.isSafeInteger(message.totalChars) ? message.totalChars : Array.from(idOf(message.content)).length,
      sequence: Number.isSafeInteger(message.sequence) && message.sequence >= 0 ? message.sequence : null,
      correctionNotice: idOf(message.correctionNotice), revisionGraph: idOf(message.revisionGraph),
      reference: message.reference ? { id: idOf(message.reference.id), record_type: idOf(message.reference.record_type),
        revision: message.reference.revision, sha256: idOf(message.reference.sha256) } : null
    }))
  };
}

export function mergeConversationPages(previous, next, direction = 'after') {
  if (!previous || previous.id !== next.id) return next;
  const messages = previous.messages.map(message => ({ ...message }));
  for (const part of next.messages) {
    const index = messages.findIndex(message => message.id && message.id === part.id);
    if (index < 0) {
      // A preceding page can begin with the authorized tail of a long message. Keep that fragment so the
      // next preceding page can complete it; an unexpected forward continuation still fails closed.
      messages.push(part.offset > 0 && direction !== 'before' ? { ...part, content: '', sources: [], withheld: true, complete: false } : part); continue;
    }
    const old = messages[index];
    if (part.withheld) { messages[index] = { ...part, content: '', sources: [] }; continue; }
    const same = !!old.reference && JSON.stringify(old.reference) === JSON.stringify(part.reference)
      && (old.sequence == null || part.sequence == null || old.sequence === part.sequence)
      && old.totalChars === part.totalChars;
    if (part.offset === 0 && (part.complete || !same || old.withheld)) { messages[index] = part; continue; }
    const left = Array.from(old.content), right = Array.from(part.content), end = old.offset + left.length, partEnd = part.offset + right.length;
    const start = Math.min(old.offset, part.offset), finish = Math.max(end, partEnd);
    const overlapStart = Math.max(old.offset, part.offset), overlapEnd = Math.min(end, partEnd);
    const consistent = left.slice(overlapStart - old.offset, Math.max(overlapStart, overlapEnd) - old.offset).join('')
      === right.slice(overlapStart - part.offset, Math.max(overlapStart, overlapEnd) - part.offset).join('');
    if (!old.withheld && same && end >= part.offset && partEnd >= old.offset && consistent) {
      const content = old.offset <= part.offset ? [...left, ...right.slice(Math.max(0, end - part.offset))]
        : [...right, ...left.slice(Math.max(0, partEnd - old.offset))];
      messages[index] = { ...part, offset: start, content: content.join(''), complete: start === 0 && finish === part.totalChars };
    } else messages[index] = { ...part, content: '', sources: [], withheld: true, complete: false };
  }
  if (messages.every(message => message.sequence != null)) messages.sort((a, b) => a.sequence - b.sequence);
  else if (direction === 'before') {
    const order = new Map([...next.messages, ...previous.messages].map(message => message.id).filter((id, index, ids) => ids.indexOf(id) === index).map((id, index) => [id, index]));
    messages.sort((a, b) => order.get(a.id) - order.get(b.id));
  }
  return { ...next, messages, anchor: previous.anchor || next.anchor, unverified: previous.unverified || next.unverified,
    ...(direction === 'before' ? { after: previous.after, hasMore: previous.hasMore }
      : { before: previous.before, hasBefore: previous.hasBefore }) };
}

export function relaisConversations({ api, signal, getScope, onOpen, onNew, onDelete, onRename } = {}) {
  let generation = 0, pending = null, disposed = false, sessions = [], selected = '', after = null, opened = null, timer = null, scopeKey = '';
  const modals = new Set();
  const query = el('input', { type: 'search', placeholder: 'Rechercher dans les conversations', maxLength: 600, 'aria-label': 'Rechercher dans les conversations' });
  const notice = el('p', { class: 'help', role: 'status' });
  const list = el('ul', { class: 'assistant-conversation-list', 'aria-label': 'Conversations enregistrées' });
  const more = button('Autres conversations', () => load({ append: true })); more.hidden = true;
  const previous = button('Charger les messages précédents', () => read(selected, { before: opened?.before })); previous.hidden = true;
  const next = button('Charger la suite de cette conversation', () => read(selected, { after: opened?.after })); next.hidden = true;
  const retry = button('Réessayer', () => load()); retry.hidden = true;
  const fresh = button('Nouvelle conversation', () => { pending?.abort(); generation++; selected = ''; opened = null; previous.hidden = next.hidden = true; drawSessions(); onNew?.(); }, { icon: 'plus' });
  const node = el('section', { class: 'assistant-conversations', 'aria-label': 'Historique des conversations' },
    el('h2', { text: 'Conversations' }), toolbar(fresh), field('Chercher dans les échanges', query),
    toolbar(button('Rechercher', () => load(), { icon: 'search' }), button('Actualiser', () => load(), { icon: 'refresh' })), notice, retry, list, more, previous, next);

  function scope() {
    const value = getScope?.();
    const installation = typeof value?.installation === 'string' ? value.installation.trim() : '';
    if (!['live', 'cache'].includes(value?.source) || (value.source === 'live' && !installation)) throw new Error('Choisissez une installation et une source pour retrouver ses conversations.');
    return { installation, source: value.source };
  }
  const key = value => JSON.stringify([value.installation, value.source]);
  function current(token, captured) {
    if (disposed || signal?.aborted || token !== generation) return false;
    try { return key(scope()) === key(captured); } catch { return false; }
  }
  function reset() {
    sessions = []; selected = ''; opened = null; after = null; previous.hidden = next.hidden = more.hidden = true; list.replaceChildren();
    for (const modal of modals) modal.close(); modals.clear();
  }
  function begin() {
    pending?.abort(); pending = new AbortController(); generation++;
    if (disposed || signal?.aborted) throw new DOMException('Interrompu', 'AbortError');
    let captured;
    try { captured = scope(); } catch (error) { reset(); scopeKey = ''; throw error; }
    if (scopeKey !== key(captured)) { reset(); scopeKey = key(captured); }
    retry.hidden = true;
    return { token: generation, captured, signal: pending.signal };
  }
  const operation = (action, args, request, confirmed = false) => api.call('relais.kbza.operation',
    { ...request.captured, action, arguments: args, rerank: true, ...(confirmed ? { confirmed: true } : {}) }, { signal: request.signal });
  function failed(error) {
    if (disposed || signal?.aborted || error?.name === 'AbortError' || error?.code === 'CANCELLED') return;
    notice.textContent = 'Historique indisponible : ' + (error?.message || 'la lecture n’a pas abouti.'); retry.hidden = false;
  }
  function row(item) {
    const open = button(titleOf(item.title), () => read(item.id), { attributes: { 'aria-label': 'Ouvrir ' + titleOf(item.title), 'aria-current': selected === item.id ? 'true' : null } });
    return el('li', { class: 'assistant-conversation', dataset: { conversation: item.id } }, open,
      el('p', { class: 'help', text: at(item.updatedAt || item.startedAt) + (Number.isFinite(item.messages) ? ' · ' + item.messages + ' messages' : '') }),
      toolbar(button('Renommer', () => rename(item), { attributes: { 'aria-label': 'Renommer ' + titleOf(item.title) } }),
        button('Supprimer', () => remove(item), { attributes: { 'aria-label': 'Supprimer ' + titleOf(item.title) } })));
  }
  function drawSessions() { list.replaceChildren(...sessions.map(row)); }
  async function load({ append = false } = {}) {
    let request;
    try {
      request = begin(); const text = query.value.trim();
      notice.textContent = text ? 'Recherche dans les échanges…' : 'Lecture des conversations…';
      more.hidden = true;
      const result = await operation(text ? 'glpi-conversation-search' : 'glpi-conversations', text
        ? { query: text, limit: 12 } : { query: '', limit: PAGE, ...(append && after ? { after } : {}) }, request);
      if (!current(request.token, request.captured)) return;
      if (result?.available === false) throw new Error(result.reason || result.message || 'Le composant de mémoire n’est pas disponible.');
      if (text) {
        if (!Array.isArray(result?.matches)) throw new Error('La recherche n’a pas renvoyé de liste vérifiable.');
        list.replaceChildren(...result.matches.map(match => el('li', { class: 'assistant-conversation-result' },
          button(titleOf(match.title), () => read(match.conversation, { anchor: idOf(match.message) }), { attributes: { 'aria-label': 'Ouvrir ' + titleOf(match.title) } }),
          el('p', { class: 'help', text: roleOf(match.role) + ' · ' + at(match.at) }),
          match.correctionNotice ? el('strong', { text: idOf(match.correctionNotice) }) : null,
          el('p', { text: idOf(match.excerpt) }))));
        notice.textContent = (result.matches.length ? result.matches.length + ' passages retrouvés. ' : 'Aucun passage correspondant dans la recherche effectuée. ')
          + (result.backend === 'local_native' ? 'Recherche par mots et par le sens. ' : 'Recherche par mots utilisée pour ces résultats. ')
          + (result.coverage === 'bounded' ? 'Le périmètre est celui des conversations indexées disponibles.' : '')
          + (result.withheld ? ' Certains passages ne sont plus accessibles et restent masqués.' : '');
        after = null;
      } else {
        if (!Array.isArray(result?.sessions)) throw new Error('La liste des conversations n’a pas pu être vérifiée.');
        const incoming = result.sessions.filter(item => typeof item.id === 'string');
        sessions = append ? [...sessions.filter(old => !incoming.some(item => item.id === old.id)), ...incoming] : incoming;
        after = result.after || null; more.hidden = !(result.hasMore && after); drawSessions();
        notice.textContent = sessions.length ? sessions.length + ' conversations affichées.' : 'Aucune conversation enregistrée dans cet espace.';
      }
    } catch (error) { if (!request || current(request.token, request.captured)) failed(error); }
  }
  async function read(id, { after: cursor = null, before = null, anchor = '' } = {}) {
    let request;
    try {
      request = begin(); notice.textContent = 'Vérification et ouverture de la conversation…';
      const page = conversationPage(await operation('glpi-conversation-read', { conversation: id, limit: MESSAGES,
        ...(anchor ? { anchor } : before ? { before } : cursor ? { after: cursor } : {}) }, request));
      if (!current(request.token, request.captured)) return;
      if (page.id !== id) throw new Error('La conversation renvoyée ne correspond pas à la demande.');
      if (anchor && (page.anchor !== anchor || !page.messages.some(message => message.id === anchor)))
        throw new Error('Le passage recherché n’a pas été retrouvé dans la fenêtre renvoyée. Relancez la recherche.');
      opened = (cursor || before) && opened?.id === id ? mergeConversationPages(opened, page, before ? 'before' : 'after') : page;
      selected = id; previous.hidden = !(opened.hasBefore && opened.before); next.hidden = !(opened.hasMore && opened.after);
      const masked = opened.messages.filter(message => message.withheld).length;
      notice.textContent = 'Conversation ouverte.' + (opened.hasBefore || opened.hasMore ? ' Une partie de l’historique reste à charger.' : '')
        + (!masked ? '' : opened.unverified ? ' Des messages restent masqués : leurs sources n’ont pas toutes pu être revérifiées dans GLPI.'
          : ' Des messages dont les sources ne sont plus accessibles restent masqués.')
        + (!opened.restorable ? ' La reprise de cette conversation n’est pas autorisée actuellement.' : '');
      if (!query.value.trim()) drawSessions();
      await onOpen?.({ ...opened, scope: { ...request.captured }, selectedMessageId: anchor || ((cursor || before) ? page.messages[0]?.id || '' : ''), displayOnly: true });
    } catch (error) { if (!request || current(request.token, request.captured)) failed(error); }
  }
  function modal(title, body, actions) {
    const openedModal = dialog(title, body, actions); modals.add(openedModal);
    openedModal.element.addEventListener('pilot:closed', () => modals.delete(openedModal), { once: true }); return openedModal;
  }
  function rename(item) {
    const captured = scope(), input = el('input', { type: 'text', value: titleOf(item.title), maxLength: 160 }), error = el('p', { class: 'help', role: 'alert' });
    modal('Renommer la conversation', el('div', {}, field('Nouveau titre', input), error), [
      { label: 'Annuler', action: close => close() }, { label: 'Enregistrer', primary: true, action: async close => {
        const title = input.value.trim(); if (!title) { error.textContent = 'Saisissez un titre.'; return; }
        if (key(scope()) !== key(captured)) { close(); return; }
        try {
          const result = await operation('glpi-conversation-rename', { conversation: item.id, title }, { captured, signal }, true);
          if (disposed || signal?.aborted || key(scope()) !== key(captured)) return;
          item.title = titleOf(result?.title || title); if (opened?.id === item.id) opened = { ...opened, title: item.title };
          onRename?.({ id: item.id, title: item.title }); close(); await load();
        } catch (failure) { error.textContent = failure?.message || 'Le titre n’a pas pu être enregistré.'; }
      } }
    ]); input.focus(); input.select();
  }
  async function remove(item) {
    const captured = scope(), error = el('p', { class: 'help', role: 'alert' });
    const alternative = el('div');
    const plan = item.deletePreview ? await operation('glpi-conversation-delete-plan',
      { conversation: item.id, mode: 'all' }, { captured, signal }) : null;
    if (disposed || signal?.aborted || key(scope()) !== key(captured)) return;
    if (item.deletePreview && (plan?.id !== item.id || !plan?.revision || !['ready', 'blocked'].includes(plan.state)))
      throw new Error('La portée de cet oubli doit être vérifiée de nouveau.');
    const removal = modal('Supprimer la conversation', el('div', {}, el('p', { text: 'Supprimer « ' + titleOf(item.title) + ' » et les éléments appris qui en dépendent ? Cette action est définitive.' }),
      plan ? forgetImpact(plan) : null,
      el('p', { text: [Number.isFinite(item.messages) ? item.messages + ' messages concernés' : 'Tous les messages du fil', 'Dernière activité · ' + at(item.updatedAt || item.startedAt)].join(' · ') }),
      el('p', { class: 'help', text: 'Portée limitée à cet espace. Les tickets GLPI et les documents d’origine sont conservés. Une dépendance bloquante empêche la suppression.' }), error, alternative), [
      { label: 'Annuler', action: close => close() }, { label: plan?.state === 'blocked' ? 'Examiner le blocage' : 'Supprimer définitivement', danger: true, action: async close => {
        if (key(scope()) !== key(captured)) { close(); return; }
        try {
          const result = plan?.state === 'blocked' ? { deleted: false, nextAction: 'glpi-space-clear-plan' }
            : await operation('glpi-conversation-delete', { conversation: item.id, mode: 'all', ...(plan ? { revision: plan.revision } : {}) }, { captured, signal }, true);
          if (disposed || signal?.aborted || key(scope()) !== key(captured)) return;
          if (result?.deleted !== true) {
            error.textContent = result?.message || 'La suppression est bloquée par des éléments liés. La conversation est conservée.';
            alternative.replaceChildren();
            if (result?.nextAction === 'glpi-space-clear-plan') alternative.append(
              el('p', { class: 'help', text: 'Vous pouvez examiner une autre action : effacer toutes les conversations et connaissances de cet espace. Un aperçu et une nouvelle confirmation seront demandés.' }),
              button('Examiner l’effacement de tout cet espace…', () => {
                if (disposed || signal?.aborted || key(scope()) !== key(captured)) { removal.close(); return; }
                removal.close();
                const clear = openKbzaSpaceClear({ api, signal, place: captured, getPlace: scope,
                  onCleared: async () => {
                    if (disposed || signal?.aborted || key(scope()) !== key(captured)) return;
                    pending?.abort(); generation++; reset(); onNew?.(); await load();
                  } });
                modals.add(clear); clear.element.addEventListener('pilot:closed', () => modals.delete(clear), { once: true });
              }, { danger: true }));
            return;
          }
          if (selected === item.id) { selected = ''; opened = null; previous.hidden = next.hidden = true; }
          onDelete?.(item.id); close(); await load();
          if (!disposed && key(scope()) === key(captured)) notice.textContent = 'Conversation supprimée dans cet espace · ' + formatDate(new Date().toISOString())
            + (result.receipt ? ' · reçu local ' + result.receipt.slice(-12) + ' · ' + result.impact.messages + ' messages et '
              + result.impact.proposals + ' propositions. ' + (result.nativePurged ? 'Index purgé.' : 'Purge de l’index à vérifier.') : '');
        } catch (failure) { error.textContent = failure?.message || 'La conversation n’a pas pu être supprimée.'; }
      } }
    ]);
  }
  query.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => load(), 300); });
  query.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); clearTimeout(timer); load(); } });
  function dispose() { if (disposed) return; disposed = true; generation++; pending?.abort(); clearTimeout(timer); reset(); }
  signal?.addEventListener('abort', dispose, { once: true });
  return { node, refresh: () => { clearTimeout(timer); return load(); },
    open: (id, reference = {}) => read(id, { anchor: idOf(reference.anchor) || (idOf(reference.sourceKey).startsWith('conversation:') ? reference.sourceKey.slice('conversation:'.length) : '') }),
    readMore: () => opened?.after ? read(opened.id, { after: opened.after }) : Promise.resolve(),
    search: text => { clearTimeout(timer); query.value = text.trim().slice(0, 600); query.focus(); return load(); },
    clearSearch: () => { query.value = ''; return load(); }, setSelected(id) {
      selected = idOf(id); if (opened?.id !== selected) { opened = null; previous.hidden = next.hidden = true; }
      if (!query.value.trim()) drawSessions();
    }, dispose };
}

export function conversationSourceCard(source, { onOpen, label = '' } = {}) {
  const id = idOf(source?.conversationId || source?.conversation), title = titleOf(source?.title);
  return el('article', { class: 'assistant-source assistant-conversation-source', tabIndex: -1 },
    el('strong', { text: (label || source?.key || '') + (label || source?.key ? ' · ' : '') + title }),
    el('p', { class: 'help', text: 'Conversation · ' + roleOf(source?.role) + ' · ' + at(source?.at) }),
    el('blockquote', { text: idOf(source?.text || source?.excerpt) }),
    source?.correctionNotice ? el('p', { class: 'help', text: idOf(source.correctionNotice) }) : null,
    el('p', { class: 'help', text: 'Échange passé : ce passage ne confirme pas une résolution ni l’état actuel.' }),
    id && onOpen ? button('Ouvrir cette conversation', () => onOpen(id, { sourceKey: source?.key, at: source?.at })) : null);
}

// A resumed thread is still a historical source. Compare explicit signals, never a vague follow-up such as « et ensuite ? ».
const serviceWords = [
  ['Impression', /\b(?:imprim\w*|copieur\w*|photocop\w*|toner|scanner\w*)\b/],
  ['Messagerie', /\b(?:messagerie|courriels?|e?mails?|outlook|exchange|smtp|imap|boite aux lettres)\b/],
  ['Téléphonie', /\b(?:telephon\w*|voip|sip|combine)\b/],
  ['Réseau', /\b(?:reseau|wi[ -]?fi|vpn|internet|ethernet|connexion distante)\b/],
  ['Comptes', /\b(?:mot de passe|authentification|mfa|active directory|sso)\b/],
  ['Stockage', /\b(?:disque|nas|sauvegarde\w*|lecteur partage)\b/],
  ['Affichage', /\b(?:ecran\w*|moniteur\w*|affichage)\b/]
];
function subject(text) {
  const clean = String(text || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
  const entity = clean.match(/\b(?:site|entite|agence|etablissement|antenne)\s*(?:de |du |n[o°]\s*|[:#-]\s*)?([a-z0-9][a-z0-9_-]*)\b/)?.[1] || '';
  const services = serviceWords.filter(([, words]) => words.test(clean)).map(([label]) => label);
  const named = clean.match(/\b(?:service|logiciel|application)\s*(?:de |du |[:#-]\s*)?([a-z][a-z0-9_-]{2,})\b/)?.[1];
  if (!services.length && named && !['est', 'qui', 'sur', 'dans', 'avec', 'hors'].includes(named)) services.push(named);
  return { entity, services };
}

export function guardResumption({ chat, text, signal, onContinue, onFresh }) {
  if (!chat.resumedSubject || signal?.aborted) return false;
  const before = typeof chat.resumedSubject === 'string' ? subject(chat.resumedSubject) : chat.resumedSubject;
  const origin = subject(chat.title), now = subject(text);
  // A short follow-up may omit one of the two clues. Keep each until the operator changes it.
  if (!before.services.length) before.services = origin.services;
  if (!before.entity) before.entity = origin.entity;
  const continued = { services: now.services.length ? now.services : before.services, entity: now.entity || before.entity };
  const changedService = before.services.length && now.services.length && !before.services.some(name => now.services.includes(name));
  const changedEntity = before.entity && now.entity && before.entity !== now.entity;
  if (!changedService && !changedEntity) {
    if (now.services.length || now.entity) chat.resumedSubject = continued;
    return false;
  }
  const id = chat.id;
  const describe = part => [...part.services, part.entity && 'entité ou site ' + part.entity].filter(Boolean).join(' · ');
  function decide(close, fresh) {
    close();
    if (signal?.aborted || id !== chat.id || chat.pending || chat.sending) return;
    if (fresh) onFresh();
    else { chat.resumedSubject = continued; onContinue(); }
  }
  const modal = dialog('Le sujet de la demande a changé', el('div', {},
    el('p', { text: 'Sujet repris · ' + describe(before) }), el('p', { text: 'Nouvelle demande · ' + describe(now) }),
    el('p', { text: 'Un nouveau départ laisse le fil enregistré intact et écarte ses numéros de ticket, ses sources et les souvenirs pour cette demande.' })), [
    { label: 'Revenir à la saisie', action: close => close() },
    { label: 'Continuer le même diagnostic', action: close => decide(close, false) },
    { label: 'Envoyer sans ce contexte', primary: true, action: close => decide(close, true) }
  ]);
  const stop = () => modal.close();
  signal?.addEventListener('abort', stop, { once: true });
  modal.element.addEventListener('pilot:closed', () => signal?.removeEventListener('abort', stop), { once: true });
  return true;
}

function sourceName(item, ordinal) {
  if (item.label) return item.label;
  const ticket = idOf(item.ticket).match(/:ticket:(\d+)$/i)?.[1];
  if (ticket) return 'Ticket #' + ticket;
  const passage = idOf(item.document).split('|')[2]?.split(':').at(-1);
  if (passage && /^\d+$/.test(passage)) return 'Document ' + ordinal + ' · passage ' + Number(passage);
  if (item.conversation) return 'Échange cité ' + ordinal;
  return 'Source ' + ordinal;
}

// The selection is an editable user draft. A new chat gets fresh live and history ids and no implicit tools, recall or learning.
export function branchMessage({ value, message, chat, signal, onBranch }) {
  return button('Nouvelle piste depuis ce message…', () => {
    if (chat.pending || chat.sending || chat.id !== value.id || signal.aborted) return;
    const through = value.messages.slice(0, value.messages.indexOf(message) + 1)
      .filter(m => m.complete && !m.withheld && m.reference?.sha256 && m.revisionGraph);
    const choices = [], sources = new Set(), max = chat.source === 'cache' ? 600 : 2000;
    const body = el('div', {}, el('p', { text: 'Cochez les éléments à reprendre. Seuls ces éléments iront dans le brouillon. Relisez-les avant l’envoi. Le fil d’origine restera accessible dans Conversations.' }));
    const preview = el('textarea', { rows: 5, readOnly: true }), status = el('p', { role: 'status' });
    function update() {
      const selected = choices.filter(c => c.input.checked);
      const parents = [...new Set(selected.map(c => c.parent))];
      preview.value = selected.map(c => c.text).join('\n');
      status.textContent = parents.length > 20 ? 'Sélectionnez 20 messages au maximum.'
        : preview.value.length > max ? 'Réduisez la sélection à ' + max + ' caractères.'
          : preview.value.length + ' / ' + max + ' caractères. Vous pourrez compléter la question dans le nouveau fil.';
      return parents;
    }
    function choose(list, parent, text) {
      const input = el('input', { type: 'checkbox' });
      input.addEventListener('change', update);
      list.append(el('p', {}, el('label', {}, input, ' ', text)));
      choices.push({ input, parent, text });
    }
    for (const item of through.reverse()) {
      const details = el('details', { open: item === message }, el('summary', { text: roleOf(item.role) + ' · ' + at(item.at) }));
      for (const source of item.sources) {
        const key = JSON.stringify(source);
        if (!sources.has(key)) { sources.add(key); choose(details, item, 'Source à revérifier · ' + sourceName(source, sources.size)); }
      }
      if (item.correctionNotice) details.append(el('p', { text: item.correctionNotice + ' Retrouvez la version actuelle avant de poursuivre.' }));
      else {
        const prefix = item.role === 'assistant' ? 'Hypothèse de l’assistant à vérifier · ' : 'Question initiale · ';
        const lines = item.content.split(/\n+|(?<=[.!?])\s+/).map(s => s.trim()).filter(Boolean);
        for (const line of lines) {
          const chunks = line.match(/.{1,420}(?:\s+|$)|.{1,420}/gu) || [];
          for (const chunk of chunks) choose(details, item, prefix + chunk.trim());
        }
      }
      body.append(details);
    }
    body.append(field('Éléments retenus', preview), status);
    update();
    const modal = dialog('Nouvelle piste de diagnostic', body, [
      { label: 'Annuler', action: close => close() },
      { label: 'Créer le brouillon indépendant', primary: true, action: close => {
        const parents = update();
        if (!parents.length) { status.textContent = 'Sélectionnez une source ou une hypothèse.'; return; }
        if (parents.length > 20 || preview.value.length > max) return;
        if (signal.aborted || chat.id !== value.id || chat.pending || chat.sending) { close(); return; }
        const refs = parents.map(m => ({ conversation: value.id, id: m.id, revision: m.reference.revision, sha256: m.reference.sha256, graph: m.revisionGraph }));
        close(); onBranch(preview.value, refs);
      } }
    ]);
    const stop = () => modal.close();
    signal.addEventListener('abort', stop, { once: true });
    modal.element.addEventListener('pilot:closed', () => signal.removeEventListener('abort', stop), { once: true });
  });
}
