import { el, button, icon, replaceChildren, showError, dialog, isSimulation } from '../../ui.js';
import { openLibraryTicket } from '../../library-ticket.js';
import { AWAKE, readPreference, readGenerationPreference } from '../../assistant-preferences.js';
import { showActivity } from '../../assistant-activity.js';
import { words, plain, spaced } from './mots.js';
import { shown, talk, newTalk, clearAssistantContext, sessionScope, sameScope, joinScope, ask, retire, stop, again, gestures, activeKey, mark, exhausted, setAside, citedSources, ticketHere, host, LONGEST } from './question.js';
import { inquiry, elapsedLine } from './enquete.js';
import { answer, answerText, notice, naming } from './reponse.js';
import { notebook, remember, takeBack } from './carnet.js';
import { openSheet, copy, freeMemory, previousQuestions, moreMenu } from './actions.js';
import { guide, under, current } from './demandeur.js';
import { readPastedPictures } from './image.js';
import { relaisMemory } from '../relais-memory.js';

const OPENS = /^(?:(?:peux[- ]tu|merci de|tu peux) )?(?:ouvre|ouvrir|affiche|afficher|montre|montrer)(?:[- ]moi)? (?:ce|cette|le|la) (?:ticket|fiche|demande)(?:\s*(?:n[°º]\s*|#\s*)?(\d+))?\s*[.!?]*$/i;
const OPEN_QUESTION = /^\s*(?:(?:à|de|depuis|sur|dans|pour|par|avec|en|vers|chez|et)\s+)?(?:qu[’']|(?:quel(?:le)?s?|où|qui|quoi|que|combien|comment|pourquoi|les?quel(?:le)?s?|laquelle|quand(?![^?]*,))(?=[\s?]))|\sou\s(?!non[\s?])/i;
const OWN_REQUESTS = /\boù en (?:est|sont)\b|\b(?:affiche[rz]?|liste[rz]?|montre[rz]?|voir|quel(?:le)?s sont)\b.{0,20}\bmes (?:tickets|demandes)\b|^mes (?:tickets|demandes)\b/i;
// « Crée un ticket, s’il te plaît » : the order alone, without a word of the problem.
const ORDER_ALONE = /^\s*(?:(?:peux-tu|pouvez-vous|merci de)\s+)?(?:(?:me|nous)\s+|m[’'])?(?:cré|cre|ouvr|prépar|prepar|déclar|declar)\p{L}*(?:[\s-]+(?:moi|nous))?\s+(?:un|une|le|ma)\s+(?:nouve(?:au|lle)\s+)?(?:ticket|demande|incident)[\s,]*(?:svp|stp|merci|s[’']il (?:te|vous) pla[iî]t)?[\s.!?]*$/iu;

/** The page draws what question.js holds. It can be left and found again while the answer is being prepared. */
const DESKTOP = [
  ['diagnostic', 'Diagnostic du poste'], ['sound', 'Son'], ['display', 'Affichage'], ['printers', 'Imprimantes'],
  ['network', 'Réseau'], ['bluetooth', 'Bluetooth'], ['storage', 'Stockage'], ['updates', 'Windows Update']
];
function desktopRequest(text) {
  const request = text.toLocaleLowerCase('fr-FR').replace(/[.!?]$/, '').trim();
  if (/^(?:lance (?:un |le )?)?diagnostic (?:du|de ce) poste$/.test(request)) return 'diagnostic';
  const label = /^(?:ouvre|affiche) (?:les (?:paramètres|réglages) (?:du |de |d’|d'|des )?)?(.+)$/.exec(request)?.[1];
  return DESKTOP.find(([, name]) => name.toLocaleLowerCase('fr-FR') === label)?.[0];
}

export async function renderAssistant(ctx) {
  const { root, api, state, signal } = ctx;
  if (!sameScope(talk.scope, sessionScope(state.session))) clearAssistantContext();
  const env = { api, state, signal, user: state.session?.profile?.active === 'user', installation: '', agent: null, navigate: ctx.navigate, notify: ctx.notify };
  if (env.user) talk.mode = 'user';
  const given = ctx.params?.ticket;
  if (given?.id) {
    // The page reads its parameters once: a refresh must not start the inquiry again.
    delete ctx.params.ticket;
    const otherServer = host(given.url) && host(talk.ticket?.url) && host(given.url) !== host(talk.ticket?.url);
    if (String(given.id) !== String(talk.ticket?.id) || otherServer) newTalk({ mode: env.user ? 'user' : 'tech', ticket: { id: String(given.id), title: given.title || '', url: given.url || '' } });
  }
  if (talk.pending) env.installation = talk.installation;

  const thread = el('div', { class: 'as-thread' }), scroll = el('div', { class: 'as-scroll' }, thread), side = el('div', { class: 'as-side' });
  const top = el('header', { class: 'as-top' }), tools = el('div', { class: 'as-tools' }), decide = el('div', { class: 'as-decide' }), below = el('div', { class: 'as-under' });
  const live = el('p', { class: 'as-live', role: 'status', 'aria-live': 'polite', 'aria-atomic': 'true' });
  const box = el('textarea', { rows: 1, 'aria-label': words.input, value: talk.typed, spellcheck: true, 'data-focus': 'input', 'aria-keyshortcuts': 'Alt+Q', 'aria-describedby': 'as-hint' });
  const hint = el('p', { class: 'as-hint', id: 'as-hint', role: 'alert', hidden: true }), note = el('p', { class: 'as-hint is-note', hidden: true });
  const send = button(words.send, () => submit(), { icon: 'arrow', primary: true, attributes: { 'data-focus': 'send' } });
  const composer = el('form', { class: 'as-composer', onSubmit: event => { event.preventDefault(); void submit(); } }, decide, el('div', { class: 'as-write' }, box, send), hint, note);
  const page = el('div', { class: 'as-page' }, top, el('div', { class: 'as-body' }, scroll, side), el('div', { class: 'as-dock' }, tools, composer, below), live);
  // Left alone for a few minutes, the model leaves the memory of the computer. It comes back while the next question is being written, not once it is sent.
  let woken = 0;
  const warm = () => { woken = Date.now(); return api.call('relais.warm', { assistant: true, memory: readPreference('memory') === 'on', rerank: true, ...readGenerationPreference() }, { signal }); };
  const wake = () => { if (!talk.pending && !self.sending && Date.now() - woken > AWAKE) void warm().catch(() => {}); };
  box.addEventListener('input', () => { talk.typed = box.value; hint.hidden = true; wake(); });
  const pictures = readPastedPictures(box, { api, signal, limit: () => LONGEST, tell(text, wrong) {
    hint.hidden = !wrong; note.hidden = !!wrong || !text;
    if (wrong) hint.textContent = text; else { note.textContent = text; announce(text); }
  } });
  box.addEventListener('keydown', event => { if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) { event.preventDefault(); void submit(); } });

  const self = Object.assign(Object.create(null), { env, root: page, signal, navigate: ctx.navigate, paint, focus, stop, origin: '', request: null, sending: false,
    ticket: () => ticketHere(env.installation) ? talk.ticket : null, again: recheck, fresh, connect,
    sheet: kind => openSheet(self, kind), toldLine, saidBlock, pastMessages, openTicket, openOngoing, formerPage, connectNotice, choose, worked, failed, undo: undone,
    showProof(node, label) { page.querySelectorAll('.as-passage.is-shown').forEach(item => item.classList.remove('is-shown')); node.classList.add('is-shown'); node.scrollIntoView({ block: 'nearest' }); node.focus({ preventScroll: true }); announce(words.announce.shown(label)); } });

  // ----- Drawing -----
  const requester = () => talk.mode === 'user';
  function paint() {
    if (signal.aborted) return;
    const active = document.activeElement, inside = thread.contains(active) || side.contains(active) || tools.contains(active) || decide.contains(active) || top.contains(active) || below.contains(active);
    const key = inside ? active.closest('[data-focus]')?.dataset.focus : '', at = scroll.scrollTop;
    page.dataset.mode = requester() ? 'user' : 'tech'; page.dataset.state = talk.state;
    // A form in progress is worth more than a fresh drawing of it.
    if (!self.sending) {
      const parts = requester() ? guide(self) : inquiryOrAnswer();
      // Keep an alert and the way to report it first, even with a long list of memories.
      if (talk.memory?.aside && !talk.request) parts.splice(talk.view?.warning ? parts.length : 1, 0, memoryBlock());
      replaceChildren(thread, ...parts);
    }
    paintTop(); paintSide(); paintDock();
    scroll.scrollTop = at;
    // A field of a form that was put back as it was keeps the cursor.
    if (inside && !key && active.isConnected) active.focus({ preventScroll: true });
    else if (inside && !focus(key)) focus('title');
  }
  function focus(key) {
    const node = key ? page.querySelector(`[data-focus="${CSS.escape(key)}"]`) : null;
    node?.focus({ preventScroll: key === 'title' });
    return !!node && document.activeElement === node;
  }
  function announce(text) { if (!signal.aborted && text) live.textContent = text; }
  const question = text => el('h2', { class: 'as-question', tabIndex: -1, 'data-focus': 'title', text });
  function toldLine() { return talk.told.length ? el('p', { class: 'as-told' }, el('span', { text: words.told + ' ' }), talk.told.join(' · ')) : null; }
  function inquiryOrAnswer() {
    const handed = talk.handed ? notice(words.notices.handed, { symbol: 'ticket', action: button(words.openWorkshop, handOver, { primary: true, attributes: { 'data-focus': 'notice' } }) }) : null;
    if (talk.state === 'empty') return [talk.notice ? notice(talk.notice) : null, handed, ...(talk.ticket ? [question(talk.ticket.title || `${words.ticket} #${talk.ticket.id}`), el('div', { class: 'as-row' },
      talk.ticket.title || self.ticket() ? button(words.aboutTicket, () => submit(talk.ticket.title || words.ticketAsked(talk.ticket.id), false), { icon: 'search', primary: true, attributes: { 'data-focus': 'inquire' } }) : null,
      self.ticket() ? button(words.tellTicket, () => submit(words.tellAsked(talk.ticket.id), false), { icon: 'log', attributes: { 'data-focus': 'tell' } }) : null)]
      : [question(words.welcome), el('p', { class: 'as-muted', text: words.welcomeHelp })])];
    const head = [question(talk.title), toldLine(), handed];
    if (talk.state === 'working') return [...head, talk.lead ? notice(talk.lead, { symbol: 'search' }) : null, ...inquiry(self)];
    if (talk.state === 'resumed') return [...head, ...pastMessages()];
    if (talk.state === 'said') return [...head, letterCard() || saidBlock()];
    return [...head, letterCard(), ...answer(self), notes()];
  }
  /** A text that the assistant wrote alone. The person reads it again, then copies it: nothing is sent from here. */
  function letterCard() {
    const { letter } = talk;
    return letter ? el('section', { class: 'as-card as-letter', 'aria-label': words.letter.label }, talk.view ? el('p', { class: 'as-muted', text: spaced('« ' + letter.asked + ' »') }) : null,
      el('p', { class: 'as-said as-letter-text', text: letter.text }), letter.sources?.length ? naming(self, letter.sources, letter.named) : null, el('p', { class: 'as-muted', text: spaced(letter.note) }), el('div', { class: 'as-row' },
        button(words.letter.copy, async () => { await copy(self, letter.whole || letter.text); announce(words.actions.copied); }, { icon: 'layers', primary: true, attributes: { 'data-focus': 'copyLetter', 'aria-keyshortcuts': 'Alt+C' } }),
        letter.open ? button(words.aboutTicket, () => submit(words.ticketAsked(letter.about.ticket), false), { icon: 'search', attributes: { 'data-focus': 'inquireLetter' } }) : null,
        letter.about ? button(words.proof.open, () => openTicket({ ticket: letter.about.ticket, url: letter.about.url }), { icon: 'ticket', attributes: { 'data-focus': 'openLetter' } }) : null,
        letter.fresh ? button(words.letter.search, () => { box.focus(); return ask(env, letter.asked, { search: true }); }, { icon: 'search', attributes: { 'data-focus': 'searchLetter' } }) : null,
        letter.named ? button(words.letter.explain, () => { box.focus(); return ask(env, letter.asked, { explain: true }); }, { icon: 'help', attributes: { 'data-focus': 'explainLetter' } }) : null,
        talk.view ? button(words.letter.close, () => { talk.letter = null; paint(); box.focus(); }, { attributes: { 'data-focus': 'closeLetter' } }) : null)) : null;
  }
  /** What the assistant says of itself, of its memory, or to have the problem described: words, without a source. */
  function saidBlock() {
    if (talk.memory && !talk.memory.aside) return memoryBlock();
    return el('section', { class: 'as-card' }, el('p', { class: 'as-said', text: spaced(talk.message) }), talk.notice ? el('p', { class: 'as-muted', text: talk.notice }) : null);
  }
  function memoryBlock() {
    const { result, text } = talk.memory;
    // The card keeps its fields and its receipts: it is built once for one answer.
    if (self.card?.for !== talk.memory) self.card = { for: talk.memory, node: el('section', { class: 'as-card' }, ...relaisMemory({ env, control: (label, run, options) => button(label, run, options) })
      .reply(result, { source: 'cache', installation: env.installation, conversationId: talk.id }, () => ask(env, text, { plain: true }))) };
    return self.card.node;
  }
  function pastMessages() {
    return [el('p', { class: 'as-muted', text: talk.passing ? words.reread : words.resumed }), el('ol', { class: 'as-past' }, ...talk.messages.map(message => el('li', { class: message.role === 'user' ? 'is-person' : '' },
      el('strong', { text: message.role === 'user' ? words.you : words.assistant }), el('p', { text: message.withheld ? words.withheld : message.content }))))];
  }
  /** Where there is no room beside the answer, the notebook folds under it. */
  function notes() {
    return talk.notes.length ? el('details', { class: 'as-notes-fold' }, el('summary', { text: words.notebookFold(talk.notes.length) }), notebook(self)) : null;
  }
  function paintSide() { replaceChildren(side, !requester() && talk.notes.length ? notebook(self) : null); page.dataset.side = String(!requester() && talk.notes.length > 0); }

  const mode = (id, label) => el('button', { type: 'button', 'aria-pressed': String(talk.mode === id), 'data-focus': 'mode:' + id, text: label, onClick: () => { if (talk.mode !== id) { newTalk({ mode: id }); forget(); paint(); box.focus(); } } });
  // The host checks the active desktop and asks for native confirmation on every call.
  // Never run an instruction found in an answer, a document, a URL or a ticket.
  const desktopAllowed = () => env.agent?.desktopAssistance === true && !requester() && !env.user
    && ['tech', 'admin'].includes(state.session?.profile?.active) && !isSimulation(state.session);
  function openDesktop(proposed = '') {
    if (!desktopAllowed() || signal.aborted || self.closeSheet) return;
    const controller = new AbortController();
    const status = el('p', { class: 'help', role: 'status' });
    const options = el('div', { class: 'row' });
    const modal = dialog('Ce poste Windows', el('div', {},
      el('p', { text: 'Choisissez une tâche. Windows vous demandera de confirmer avant de continuer.' }),
      el('p', { class: 'help', text: 'Le diagnostic reste sur ce poste. Ouvrir un réglage ne le modifie pas.' }), options, status),
      [{ label: 'Annuler', action: close => close() }]);
    const leave = () => modal.close();
    signal.addEventListener('abort', leave, { once: true });
    self.closeSheet = leave;
    modal.element.addEventListener('pilot:closed', () => {
      controller.abort();
      signal.removeEventListener('abort', leave);
      if (self.closeSheet === leave) self.closeSheet = null;
    }, { once: true });
    let busy = false;
    for (const [task, label] of DESKTOP) {
      if (proposed && task !== proposed) continue;
      options.append(button(label, async () => {
        if (busy || controller.signal.aborted || !desktopAllowed()) return;
        busy = true;
        for (const choice of options.children) choice.disabled = true;
        status.textContent = 'En attente de votre confirmation…';
        try {
          const result = await api.call('host.assist', { task }, { signal: controller.signal });
          status.textContent = result.message || (result.executed ? 'Tâche terminée.' : 'Aucune action effectuée.');
        } catch { status.textContent = 'Impossible d’effectuer cette tâche sur ce poste.'; }
        finally { busy = false; for (const choice of options.children) choice.disabled = false; }
      }));
    }
  }
  const canSendToOpenCode = () => env.agent?.openCodeReady === true && !requester() && !env.user
    && ['tech', 'admin'].includes(state.session?.profile?.active) && !isSimulation(state.session);
  function openInvestigation() {
    if (!canSendToOpenCode() || signal.aborted || self.closeSheet || self.sending || talk.pending) return;
    const scope = sessionScope(state.session);
    // Only the editable draft is carried over. Never automatically forward the answer,
    // a cited ticket, a tool result or content taken from a previous conversation.
    const draft = el('textarea', { rows: 5, 'aria-label': 'Demande à OpenCode', value: box.value });
    const warning = el('p', { class: 'help', role: 'status' });
    const modal = dialog('Enquête avec OpenCode', el('div', {},
      el('p', { text: 'L’atelier utilisera sa source active. Vérifiez le message avant de l’envoyer.' }), draft, warning),
      [{ label: 'Annuler', action: close => close() }, { label: 'Envoyer à l’atelier', primary: true, action: close => {
        if (signal.aborted || !canSendToOpenCode() || !sameScope(scope, sessionScope(state.session)) || talk.pending || self.sending) { close(); return; }
        const question = draft.value.trim();
        if (!question || question.length > LONGEST) {
          warning.textContent = question ? words.tooLong : 'Écrivez votre demande.';
          draft.focus(); return;
        }
        close(); formerPage(question);
      } }]);
    const leave = () => modal.close();
    signal.addEventListener('abort', leave, { once: true });
    self.closeSheet = leave;
    modal.element.addEventListener('pilot:closed', () => {
      signal.removeEventListener('abort', leave);
      if (self.closeSheet === leave) self.closeSheet = null;
    }, { once: true });
    draft.focus();
  }
  function makeMenu(available, investigate) {
    return moreMenu(self, [[words.menu.history, () => previousQuestions(self)], [env.user ? words.menu.former : words.menu.workshop, () => formerPage()],
      ...(investigate ? [['Enquête avec OpenCode', openInvestigation]] : []),
      ...(available ? [['Ce poste Windows', () => openDesktop()]] : []),
      ...(env.user ? [] : [[words.menu.settings, () => ctx.navigate('settings', { section: 'assistant' })]]), [words.menu.free, () => freeMemory(self)]], env.user ? undefined : () => modules(self));
  }
  let hasDesktop = desktopAllowed(), hasOpenCode = canSendToOpenCode(), menu = makeMenu(hasDesktop, hasOpenCode);
  function refreshMenu() {
    if (hasDesktop === desktopAllowed() && hasOpenCode === canSendToOpenCode()) return;
    hasDesktop = desktopAllowed();
    hasOpenCode = canSendToOpenCode();
    const next = makeMenu(hasDesktop, hasOpenCode); menu.replaceWith(next); menu = next;
  }
  const modes = env.user ? null : el('div', { class: 'as-mode', role: 'group', 'aria-label': words.modes });
  const chip = el('div', { class: 'as-chip' }), restart = button(words.fresh, fresh, { icon: 'plus', attributes: { 'data-focus': 'fresh', 'aria-label': words.fresh } });
  const banner = el('div', { class: 'as-banner' });
  top.append(...[modes, chip, el('span', { class: 'as-gap' }), restart, menu, banner].filter(Boolean));
  function paintTop() {
    refreshMenu();
    modes?.replaceChildren(mode('tech', words.technician), mode('user', words.requester));
    chip.hidden = !talk.ticket || requester(); restart.hidden = talk.state === 'empty' && !talk.request;
    replaceChildren(chip, ...(talk.ticket ? [icon('ticket'), el('strong', { text: '#' + talk.ticket.id }), el('span', { text: talk.ticket.title }),
      el('button', { type: 'button', 'aria-label': words.dropTicket, title: words.dropTicket, 'data-focus': 'drop', disabled: !!talk.pending, onClick: () => {
        const clear = item => item?.problem ? { ...item, problem: { ...item.problem, ticket: '' } } : item;
        talk.ticket = null;
        if (talk.thread?.problem) talk.thread = clear(talk.thread);
        if (talk.asked?.thread?.problem) talk.asked = { ...talk.asked, thread: clear(talk.asked.thread) };
        paint(); box.focus();
      } }, icon('close'))] : []));
    banner.hidden = env.user || !requester();
    replaceChildren(banner, ...(banner.hidden ? [] : [el('span', { text: words.preview }), button(words.leavePreview, () => { newTalk({ mode: 'tech' }); forget(); paint(); box.focus(); }, { attributes: { 'data-focus': 'leave' } })]));
  }
  function paintDock() {
    const view = talk.view, over = !talk.pending && talk.state !== 'empty', tech = !requester();
    box.placeholder = !tech ? (talk.state === 'empty' ? words.hints.requester : words.hints.requesterMore) : words.hints[talk.state === 'empty' ? 'empty' : talk.state === 'working' ? 'working' : talk.letter && !talk.view ? 'letter' : 'answer'];
    const act = (symbol, [long, short], run, id, keys) => el('button', { type: 'button', class: 'button', 'aria-label': long, title: long, 'data-focus': id, 'aria-keyshortcuts': keys, onClick: event => guard(event.currentTarget, run) },
      icon(symbol), el('span', { class: 'as-long', text: long }), el('span', { class: 'as-short', text: short }));
    const names = words.actions;
    tools.hidden = !tech || !over || !(view || talk.message);
    replaceChildren(tools, ...(tools.hidden ? [] : [act('layers', [names.copy, names.copy], async () => { await copy(self, answerText()); announce(names.copied); }, 'copy', 'Alt+C'),
      ...(view && view.state !== 'choice' ? [act('log', names.followUp, () => openSheet(self, 'followUp'), 'followUp'), act('users', names.message, () => openSheet(self, 'message'), 'message')] : []),
      ...(view?.gestures.length ? [act('refresh', names.another, another, 'another')] : [])]));
    tools.setAttribute('role', 'group'); tools.setAttribute('aria-label', names.group);
    const asked = tech && over && talk.state === 'answer' && !talk.decided ? view?.question : '';
    decide.hidden = !asked;
    // « Quel est le message ? » cannot be answered by a yes.
    const open = OPEN_QUESTION.test(asked || '');
    const say = (label, run) => button(label, run, { attributes: { 'data-focus': 'say:' + label } });
    replaceChildren(decide, ...(asked ? [el('p', {}, el('strong', { text: spaced(words.decide + ' ') }), spaced(asked)), el('div', { class: 'as-row' },
      ...(open ? [] : [words.yes, words.no].map(text => say(text, () => reply(text)))), say(words.unknown, () => { talk.told.push(short(asked) + ' : ' + words.unknown.toLowerCase()); talk.decided = true; paint(); focus('worked:' + activeKey()) || box.focus(); }))] : []));
    replaceChildren(below, ...(requester() ? under(self) : []));
    below.hidden = !requester();
  }
  const short = text => text.replace(/\s*\?\s*$/, '');

  let frame = 0;
  function progress() {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => { if (!signal.aborted && talk.state === 'working' && (!requester() || talk.view?.warning)) paint(); });
  }
  /** A text grows word by word, in its place. */
  function writing() {
    const text = thread.querySelector('.as-letter-text');
    if (text && talk.state === 'working') text.textContent = talk.letter.text; else progress();
  }
  /** The reflection grows by itself: to draw the whole page again would take its reader back to the first line. */
  function thinking() {
    const text = thread.querySelector('.as-thought-text');
    if (!text) return progress();
    const box = text.parentElement, low = box.scrollHeight - box.scrollTop - box.clientHeight < 24;
    text.textContent = talk.thought;
    if (low) box.scrollTop = box.scrollHeight;
  }
  const clock = setInterval(() => { const line = thread.querySelector('.as-elapsed'); if (talk.state === 'working' && line && !requester()) line.textContent = elapsedLine(); }, 1000);

  // ----- What the person does -----
  async function guard(control, run) {
    control.disabled = true;
    try { await run(); } catch (error) { if (!signal.aborted) showError(thread, error); } finally { control.disabled = false; }
  }
  async function submit(message = box.value, typed = true) {
    const text = String(message || '').trim();
    if (self.sending || (typed && pictures.reading())) return;
    if (!text) { box.focus(); return; }
    if (text.length > LONGEST) { hint.textContent = words.tooLong; hint.hidden = false; box.focus(); return; }
    const sent = () => { if (typed) { box.value = talk.typed = ''; note.hidden = true; } };
    if (typed && desktopAllowed()) {
      const proposed = desktopRequest(text);
      if (proposed) { openDesktop(proposed); return; }
    }
    const opened = OPENS.exec(text);
    if (opened && !requester()) {
      const found = cited(opened[1]);
      if (found) { sent(); try { await openTicket(found); } catch (error) { if (!signal.aborted) showError(thread, error); } return; }
    }
    if (env.user && OWN_REQUESTS.test(text)) { sent(); formerPage(text); return; }
    const first = !talk.title;
    sent(); scroll.scrollTop = 0;
    await ask(env, text, { told: first || !typed ? '' : text });
  }
  async function reply(text) {
    const told = short(talk.view.question) + ' : ' + text.toLowerCase();
    box.focus();
    await ask(env, text, { told });
  }
  /** One of the problems listed is the one of the person. */
  async function choose(source) { box.focus(); await ask(env, source.title, { told: source.title }); }
  async function another() { setAside(); await ask(env, words.anotherAsked, { lead: words.anotherLead }); }
  async function worked(gesture) {
    // A second click has nothing more to say, and would lose what « Annuler » must forget.
    if (talk.results.get(gesture.key) === 'worked') return;
    const note = mark(gesture, 'worked');
    paint(); announce(requester() ? plain.good : words.announce.settled); focus(requester() ? 'fresh' : 'solution');
    // Kept for the next questions when the memory is on. The follow-up does not depend on it.
    if (!requester()) await keepNote(note, gesture);
  }
  async function keepNote(note, gesture) { await remember(env, note, gesture); if (note.here && talk.notes.includes(note)) paint(); }
  async function failed(gesture) {
    const note = mark(gesture, 'failed'); paint();
    if (!requester()) void keepNote(note, gesture);
    if (requester()) { const next = current(); focus(next && page.querySelector('.as-verdict') ? 'worked:' + next.key : 'title'); return; }
    if (exhausted()) { box.focus(); await ask(env, words.exhaustedAsked, { lead: words.exhausted }); return; }
    announce(words.announce.noted); focus('worked:' + activeKey());
  }
  async function undone(key) {
    const { id, asked } = talk, kept = takeBack(env, key);
    paint(); focus('worked:' + key) || focus('title');
    const confirmed = await kept;
    if (signal.aborted || talk.id !== id || talk.asked !== asked || talk.results.has(key)) return;
    if (confirmed === false) {
      const message = 'Avis retiré du carnet. L’enregistrement de cette annulation n’a pas été confirmé.';
      if (env.notify) env.notify(message, 'warning'); else announce(message);
    } else announce(words.announce.undone);
  }
  /** The request on the screen goes, and what GLPI prepared for it with it. */
  function forget() { self.request?.editor?.retire(); self.request = null; self.closeSheet?.(); }
  function fresh() { if (self.sending) return; pictures.cancel(); newTalk(); forget(); paint(); box.focus(); }

  /** The ticket that « ce ticket » means: the number given, else the proof of the gesture in hand, else the ticket of the page. */
  function cited(number) {
    const sources = [...citedSources(), ...(talk.view?.others || [])], open = gestures().find(gesture => gesture.key === activeKey())?.sources.find(source => source.ticket);
    if (!number) return open || sources.find(source => source.ticket) || talk.ticket;
    return sources.find(source => source.ticket === number) || sources.flatMap(source => source.also || []).concat(talk.view?.shared?.tickets || [], talk.view?.ongoing || [], talk.view?.work?.aside || []).find(item => item.ticket === number) || (talk.ticket?.id === number ? talk.ticket : null);
  }
  async function openTicket(source) {
    if (source.ticket && source.key) { await openLibraryTicket({ api, signal, state }, source.key); return; }
    const reference = await api.call('library.reference', { id: source.ticket || source.id, url: source.url }, { signal });
    if (signal.aborted) return;
    if (reference.found) await openLibraryTicket({ api, signal, state }, reference.key);
    // This computer keeps no copy of it: the workshop reads it in GLPI.
    else { talk.handed = words.openOrder(source.ticket || source.id); handOver(); }
  }
  /** A ticket still open is read where it lives: in the list of the application, else in the copy of this computer. */
  function openOngoing(item) { return item.listed ? ctx.navigate('records', { ticketId: item.ticket }) : openTicket(item); }
  /** GLPI's own orders and lists belong to the workshop, with the question already there. */
  function handOver() {
    const question = talk.handed, ticket = talk.ticket;
    talk.handed = '';
    if (requester()) {
      // A greeting, a problem that is over and a request already sent have no part in this one. A problem in hand has, with what the order adds to it.
      if (talk.passing || talk.requested || talk.notes.some(note => note.verdict === 'worked')) { newTalk(); forget(); }
      if (!ORDER_ALONE.test(question)) { if (talk.title) talk.told.push(question); else talk.title = question; }
      talk.request = true; paint(); focus('title'); return;
    }
    // « Ce ticket » is the one of this page, never a ticket that an answer cites.
    ctx.navigate('relais', { question: ticket ? question.replace(/\bce ticket\b/gi, 'le ticket #' + ticket.id) : question });
  }
  function formerPage(question = '') { if (!self.sending) ctx.navigate('relais', question ? { question } : {}); }

  function connectNotice() {
    return env.agent?.canConnect && !env.agent.available ? notice(plain.connectNote, { action: button(plain.connect, connect, { primary: true, attributes: { 'data-focus': 'connect' } }) }) : null;
  }
  let connecting = false;
  async function connect() {
    connecting = true;
    try {
      const result = await api.call('relais.agent.connect', {}, { signal });
      if (result.session) state.session = result.session;
      // Someone else opened their session: nothing of the former conversation is theirs.
      if (!sameScope(talk.scope, sessionScope(state.session))) retire();
      talk.scope = talk.state === 'empty' && !talk.request ? '' : joinScope(talk.scope, sessionScope(state.session));
      await readAgent();
    } finally { connecting = false; }
    if (!signal.aborted) { paint(); box.focus(); }
  }
  /** The same question again. Where GLPI did not answer, the session is opened first if need be. */
  async function recheck() {
    if (talk.view?.work?.unreachable && talk.state === 'answer' && env.agent && !env.agent.available && env.agent.canConnect) await connect();
    if (!signal.aborted) await again(env);
  }

  // ----- Keys, events and the first reads -----
  const keys = event => {
    if (page.hidden || !event.altKey || event.ctrlKey || event.metaKey || document.querySelector('dialog[open]')) return;
    const active = talk.pending ? '' : requester() ? current()?.key : activeKey();
    const click = key => { const node = page.querySelector(`[data-focus="${CSS.escape(key)}"]`); if (node && !node.disabled) node.click(); return !!node; };
    const done = { KeyQ: () => { box.focus(); return true; }, KeyS: () => click('stop'), KeyR: () => !!self.origin && focus(self.origin), KeyC: () => click('copyLetter') || click('copy'),
      Digit1: () => !!active && click('worked:' + active), Digit2: () => !!active && click('failed:' + active) }[event.code]?.();
    if (done) event.preventDefault();
  };
  document.addEventListener('keydown', keys);
  const offSession = api.on('session.changed', session => { if (!connecting && !talk.pending && !sameScope(talk.scope, sessionScope(session))) retire(); });
  const own = { paint, progress, thinking, writing, announce, focus, renewed() { pictures.cancel(); forget(); }, settled: () => { woken = Date.now(); if (!env.agent && !signal.aborted) void known(); if (talk.handed && !signal.aborted && !page.hidden) handOver(); } };
  signal.addEventListener('abort', () => { clearInterval(clock); cancelAnimationFrame(frame); document.removeEventListener('keydown', keys); offSession(); self.request?.editor?.pause(); if (shown.page === own) shown.page = null; }, { once: true });
  shown.page = own;

  async function readAgent() {
    env.agent = await api.call('relais.agent.status', {}, { signal });
    env.installation = env.agent?.installation || '';
    refreshMenu();
    if (!env.installation && !env.user) {
      const list = (await api.call('library.relais.status', {}, { signal }))?.installations || [];
      if (list.length === 1) env.installation = list[0];
    }
  }
  /** Which GLPI is open: a request cannot leave without it. */
  function known() { return readAgent().then(() => { if (!signal.aborted && requester() && !talk.pending) paint(); }).catch(() => {}); }
  root.append(page); paint();
  // An order that came back while the page was left opens the request of a requester. A technician finds the button of the workshop.
  if (talk.handed && requester()) handOver();
  showActivity(talk.pending ? 'working' : 'idle');
  // The host answers in turn: a status asked during a question would only wait behind it.
  const connected = talk.pending ? Promise.resolve() : known();
  if (!talk.pending) void connected.then(() => { if (!signal.aborted && !talk.pending) return warm(); }).catch(() => {});
  focus('inquire') || box.focus({ preventScroll: true });
}

/** « Savoir » and « Tester l’assistant » come from other files. Without the file, the entry is not shown. */
async function modules(self) {
  const load = async (file, name, label) => {
    try { const run = (await import(file))[name]; return run ? [label, () => openModule(self, run)] : null; } catch { return null; }
  };
  return (await Promise.all([load('./savoir.js', 'renderSavoir', words.menu.knowledge), load('./epreuve.js', 'renderEpreuve', words.menu.trial)])).filter(Boolean);
}
async function openModule(self, render) {
  const host = el('div', { class: 'as-module-body' }), leaving = new AbortController();
  const back = () => { leaving.abort(); view.remove(); self.root.hidden = false; self.focus('menu'); };
  const view = el('div', { class: 'as-module' }, el('div', { class: 'as-row' }, button(words.back, back, { icon: 'arrow' })), host);
  self.root.hidden = true; self.root.after(view);
  self.signal.addEventListener('abort', () => leaving.abort(), { once: true });
  view.querySelector('button').focus();
  try { await render({ root: host, api: self.env.api, state: self.env.state, signal: leaving.signal, navigate: self.navigate }); }
  catch (error) { if (!leaving.signal.aborted) showError(host, error); }
}
export { clearAssistantContext };
export const pages = [{ id: 'assistant', title: words.title, icon: 'spark', group: 'Espaces', render: renderAssistant }];
