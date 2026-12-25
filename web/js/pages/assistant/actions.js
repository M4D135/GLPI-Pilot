import { el, button, dialog, confirm, showError } from '../../ui.js';
import { relaisConversations } from '../relais-conversations.js';
import { words } from './mots.js';
import { talk, newTalk, stop, shown } from './question.js';
import { followUpText, solutionText, messageText } from './carnet.js';

// What GLPI reads in one order, under the 2 000 characters of the host.
const LONGEST_ORDER = 1900;
const written = { followUp: followUpText, solution: solutionText, message: messageText };
const orders = { followUp: 'Ajoute un suivi', solution: 'Ajoute une solution' };

/** A text to read again. What the person changed stays when the window closes; nothing leaves without the preview and its confirmation. */
export function openSheet(ctx, kind) {
  const { api, state } = ctx.env, base = written[kind](), kept = talk.sheets.get(kind);
  const text = el('textarea', { rows: Math.min(16, base.split('\n').length + 4), 'aria-label': words.sheet.label, spellcheck: true, value: kept && kept.text !== kept.base ? kept.text : base });
  const keep = () => talk.sheets.set(kind, { base: kept?.base === base ? kept.base : base, text: text.value, sent: talk.sheets.get(kind)?.sent });
  const ticket = kind === 'message' ? null : ctx.ticket(), away = !!talk.view?.work?.unreachable, talkId = talk.id;
  const sentKey = value => `${ticket.id}\0${value}`;
  const already = value => !!ticket && !!talk.sheets.get(kind)?.sent?.has(sentKey(value));
  const status = el('p', { role: 'status', class: 'as-muted' }), preview = el('div', { class: 'as-preview' });
  const request = new AbortController();
  text.addEventListener('input', () => { keep(); preview.replaceChildren(); });
  async function prepare(inspectOpen = false, expectedTicketId = '') {
    const value = text.value.trim();
    status.textContent = '';
    if (!value) { text.focus(); return; }
    if (value.includes(words.sheet.blank)) { status.textContent = words.sheet.fill; text.focus(); text.setSelectionRange(text.value.indexOf(words.sheet.blank), text.value.indexOf(words.sheet.blank) + words.sheet.blank.length); return; }
    if (value.length > LONGEST_ORDER) { status.textContent = words.sheet.long; return; }
    preview.replaceChildren();
    if (already(value)) { status.textContent = words.sheet.alreadySent(ticket.id); return; }
    const action = await api.call('library.relais.action.prepare', { question: `${orders[kind]} au ticket #${ticket.id} : ${value}`, installation: ctx.env.installation, conversationId: talk.id, memory: false,
      ...(inspectOpen ? { inspectOpen, expectedTicketId } : {}) }, { signal: request.signal });
    if (request.signal.aborted || text.value.trim() !== value) return;
    // The host names the ticket it found: an order never reaches another one.
    if (String(action.ticketId || ticket.id) !== String(ticket.id)) { status.textContent = words.sheet.expired; return; }
    if (action.state === 'preview') preview.replaceChildren(el('p', { text: words.sheet.previewed }), el('pre', { text: action.preview.text }), commit(action, value));
    else if (action.state === 'form') preview.replaceChildren(el('p', { text: action.message }), el('div', { class: 'as-row' },
      button(words.sheet.form, () => api.call('workplace.ticket.browser', { ticketKey: action.ticketKey }, { signal: request.signal })), button(words.sheet.readForm, () => prepare(true, action.ticketId))));
    else status.textContent = action.message || words.sheet.refused;
  }
  /** The window is gone. What became of the text is told in its conversation, and over the page when that conversation went on or is not in sight. */
  function outcome(message, tone) {
    const here = talk.id === talkId && !talk.pending;
    if (here) { talk.notice = message; shown.page?.paint(); }
    if (!here || !shown.page) ctx.env.notify?.(words.sheet.outcome(ticket.id, message), tone);
  }
  const commit = (action, value) => {
    let sent = false;
    const control = button(words.sheet.confirm, async () => {
      if (sent) return;
      if (!(Date.parse(action.preview.expiresAt) > Date.now())) { preview.replaceChildren(); status.textContent = words.sheet.expired; return; }
      // A second click could write twice: the preview serves once, whatever comes of it.
      sent = true; control.hidden = true;
      let result;
      try { result = await api.call('workplace.actions.confirm', { ticketKey: action.ticketKey, token: action.preview.token, confirmed: true }); }
      catch (error) {
        if (!request.signal.aborted) throw error;
        if (error?.name !== 'AbortError' && error?.code !== 'CANCELLED') outcome(error?.message || String(error), 'danger');
        return;
      }
      if (talk.id === talkId && result?.state === 'verified') {
        const entry = talk.sheets.get(kind) || { base: kept?.base === base ? kept.base : base, text: base };
        talk.sheets.set(kind, { ...entry, sent: new Set(entry.sent).add(sentKey(value)) });
      }
      const message = result?.message || '';
      if (request.signal.aborted) { outcome(message, result?.state === 'verified' ? 'success' : 'warning'); return; }
      status.textContent = message;
      status.focus();
    }, { primary: true });
    status.tabIndex = -1;
    return control;
  };
  const session = state.session;
  const writable = ticket && !away && !session?.cachedSource && !session?.fileSource && !session?.historical && !session?.testMode;
  const modal = dialog(words.sheet[kind], el('div', { class: 'as-sheet' }, text,
    el('p', { class: 'as-muted', text: away ? words.sheet.later : writable ? words.sheet.note : words.sheet.alone }), preview, status), [
    { label: words.actions.copy, icon: 'log', primary: !writable, action: async () => { await copy(ctx, text.value); status.textContent = words.actions.copied; } },
    writable ? { label: kind === 'solution' ? words.sheet.prepareSolution(ticket.id) : words.sheet.prepareFollowUp(ticket.id), primary: true, action: () => prepare() } : null,
    { label: words.sheet.cancel, action: close => close() }].filter(Boolean));
  const leave = () => modal.close();
  ctx.closeSheet?.(); ctx.closeSheet = leave;
  ctx.signal.addEventListener('abort', leave, { once: true });
  modal.element.addEventListener('pilot:closed', () => { if (ctx.closeSheet === leave) ctx.closeSheet = null; request.abort(); ctx.signal.removeEventListener('abort', leave); }, { once: true });
  text.focus(); text.setSelectionRange(0, 0);
}
export async function copy(ctx, text) {
  const result = await ctx.env.api.call('app.copy', { text });
  if (result?.copied === false) throw new Error(words.actions.notCopied);
}

export async function freeMemory(ctx) {
  if (!await confirm(words.freeing, words.freeHelp, words.menu.free) || ctx.signal.aborted) return;
  stop();
  await ctx.env.api.call('relais.agent.unload', {});
  talk.notice = words.freed; shown.page?.paint();
}

/** The saved conversations, in a window. Opening one shows it here, and the next message goes on with it. */
export function previousQuestions(ctx) {
  const list = relaisConversations({ api: ctx.env.api, signal: ctx.signal, getScope: () => ({ source: 'cache', installation: ctx.env.installation }),
    onNew: () => { ctx.fresh(); modal.close(); },
    onOpen: value => {
      newTalk(); shown.page?.renewed();
      Object.assign(talk, { state: 'resumed', title: value.title, messages: value.messages, ...(value.restorable ? { id: value.id } : { passing: true }) });
      modal.close(); shown.page?.paint(); shown.page?.focus('input');
    } });
  const modal = dialog(words.history, el('div', { class: 'as-history' }, list.node));
  void list.refresh();
  const leave = () => modal.close();
  ctx.signal.addEventListener('abort', leave, { once: true });
  modal.element.addEventListener('pilot:closed', () => { list.dispose?.(); ctx.signal.removeEventListener('abort', leave); }, { once: true });
}

/** « … » : the tools that are not the question. A module of another part shows only once it is there. */
export function moreMenu(ctx, entries, others = async () => []) {
  let filled = false;
  const box = el('div', { class: 'as-menu' });
  const items = el('div', { class: 'as-menu-list', role: 'menu', hidden: true });
  const close = focus => { items.hidden = true; trigger.setAttribute('aria-expanded', 'false'); if (focus) trigger.focus(); };
  const trigger = el('button', { type: 'button', class: 'button', 'aria-haspopup': 'menu', 'aria-expanded': 'false', 'aria-label': words.more, title: words.more, 'data-focus': 'menu', onClick: async () => {
    // The other parts are only looked for once the menu is asked for: the page opens without them.
    if (!filled) { filled = true; fill([...await others(), ...entries]); }
    items.hidden = !items.hidden; trigger.setAttribute('aria-expanded', String(!items.hidden));
    if (!items.hidden) items.querySelector('button')?.focus();
  } }, el('span', { 'aria-hidden': 'true', text: '…' }));
  function fill(list) {
    items.replaceChildren(...list.map(([label, run]) => el('button', { type: 'button', role: 'menuitem', text: label, onClick: async () => { close(true); try { await run(); } catch (error) { showError(ctx.root, error); } } })));
  }
  box.addEventListener('keydown', event => {
    if (items.hidden) return;
    const all = [...items.children], at = all.indexOf(document.activeElement);
    if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close(true); }
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') { event.preventDefault(); all[(at + (event.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length].focus(); }
  });
  box.addEventListener('focusout', event => { if (!box.contains(event.relatedTarget)) close(false); });
  box.append(trigger, items);
  return box;
}
