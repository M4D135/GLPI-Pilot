import { el, button, icon } from '../../ui.js';
import { ticketDraftEditor } from '../relais-ticket-draft.js';
import { plain, words, spaced, stepped } from './mots.js';
import { talk, activeKey, citedSources, sessionScope } from './question.js';
import { notice, stoppedText } from './reponse.js';
import { withoutTickets } from './carnet.js';

// After two gestures without effect, a third one costs more patience than a technician.
const PATIENCE = 2;
// « Bonjour » and a conversation that is only read again tell nothing of a problem.
const ownWords = () => talk.passing ? [] : [talk.title, ...talk.told].filter(Boolean);

/** The gesture shown alone: a published one, else a general advice under its own name. */
export function current() {
  const key = activeKey(), gesture = talk.view?.gestures.find(item => item.key === key);
  if (gesture) return gesture;
  const text = talk.view?.advice.find(line => !talk.results.has('advice:' + line));
  return text ? { key: 'advice:' + text, steps: [text], sources: [], advice: true } : null;
}
const failures = () => talk.notes.filter(note => note.verdict === 'failed'), worked = () => talk.notes.find(note => note.verdict === 'worked');
/** Nothing is left to try: the request takes the place of the answer. What worked leaves nothing to try either, and nothing to send. */
const nothingLeft = () => ['answer', 'failed'].includes(talk.state) && !talk.view?.warning && !worked() && (failures().length >= PATIENCE || !current());
const wantsRequest = () => talk.request || nothingLeft();
/** The person asks for the form. From then on it belongs to this account, even when no question was asked. */
function write(ctx) { talk.request = true; talk.scope ||= sessionScope(ctx.env.state.session); ctx.paint(); ctx.focus('title'); }

/** The request already filled: the person's own words, then what was tried. */
function requestText() {
  const told = ownWords(), tried = failures().map(note => '- ' + withoutTickets(note.text));
  return [told.length ? plain.blocked + '\n' + told.join('\n') : '', tried.length ? plain.tried + '\n' + tried.join('\n') : ''].filter(Boolean).join('\n\n');
}
/** The form, filled again without losing a word: what the person wrote stays, and only what they told since is added to it. */
function requestForm(ctx) {
  // What the form took the place of is one click away.
  const back = talk.request && talk.state !== 'empty' && !nothingLeft() ? el('div', { class: 'as-row' }, button(plain.back, () => { talk.request = false; ctx.paint(); }, { attributes: { 'data-focus': 'back' } })) : null;
  if (talk.requested && !ctx.request) return [notice(plain.requested, { action: button(plain.status, () => ctx.formerPage(plain.status), { attributes: { 'data-focus': 'status' } }) }), back];
  const base = requestText(), written = talk.written, known = new Set((written?.base || '').split('\n'));
  const key = JSON.stringify([base, ctx.env.installation]);
  if (!talk.requested && ctx.request?.key !== key) {
    const description = written ? [written.text, ...base.split('\n').filter(line => line.trim() && !known.has(line))].join('\n') : base;
    const title = written?.title || (ownWords()[0] || '').split('\n')[0].slice(0, 120) || plain.subject;
    ctx.request?.editor?.retire();
    ctx.request = { key, ...(ctx.env.user ? ticketForm(ctx, title, description) : { node: el('div', { class: 'as-sheet' }, el('textarea', { rows: 8, 'aria-label': words.sheet.label, value: description }), el('p', { class: 'as-muted', text: plain.previewRequest })) }) };
    ctx.request.node.addEventListener('input', () => { talk.written = { base, title: ctx.request.node.querySelector('input')?.value || '', text: ctx.request.node.querySelector('textarea').value }; });
  }
  return [el('p', { text: ownWords().length ? plain.requestNote : plain.blankNote }), ctx.connectNotice(), ctx.request.node, back];
}
function ticketForm(ctx, title, description) {
  const editor = ticketDraftEditor({ api: ctx.env.api, signal: ctx.signal, installation: ctx.env.installation, conversationId: '', draft: { title, description },
    // Once GLPI was asked to create it, the same request is never offered again as if nothing had happened.
    hold: busy => { ctx.sending = busy; if (!busy && !editor.editing) talk.requested = true; } });
  editor.open();
  return { editor, node: editor.element };
}

/** What the host adds: what it could not read, or a word in answer to a thank-you. */
const remark = () => talk.notice ? el('p', { class: 'as-muted', text: spaced(talk.notice) }) : null;
/** One thing at a time, for somebody who does not repair computers. */
export function guide(ctx) {
  const view = talk.view, solved = worked();
  const title = text => el('h2', { class: 'as-question', tabIndex: -1, 'data-focus': 'title', text });
  if (talk.state === 'empty' && !talk.request) return [talk.notice ? notice(talk.notice) : null, title(plain.hello), el('p', { class: 'as-who', text: plain.who }),
    ctx.connectNotice()];
  // Wherever the person asks for the form, they get it.
  if (talk.state === 'resumed' && !talk.request) return [title(talk.title), remark(), ...ctx.pastMessages()];
  const alarm = (more = {}) => [title(talk.title), notice(view.warning, { tone: 'is-danger', symbol: 'shield', ...more }), el('p', { class: 'as-muted', text: plain.alert })];
  // An alert is read as soon as it is known: nobody waits for the end of the search. Until then the line of the screen readers says it, once.
  if (talk.state === 'working' && view?.warning) return alarm();
  if (talk.state === 'working') return [title(talk.title), ctx.toldLine(), el('section', { class: 'as-card' }, el('p', { class: 'as-now' }, icon('search'), el('strong', { text: plain.looking })), el('p', { class: 'as-elapsed', text: plain.keep }),
    button(words.stop, ctx.stop, { icon: 'close', attributes: { 'data-focus': 'stop' } }))];
  if (view?.warning && !talk.request) return [...alarm({ role: 'alert' }),
    el('div', { class: 'as-row' }, button(plain.alertAsk, () => write(ctx), { attributes: { 'data-focus': 'request' } }))];
  if (solved && !talk.request) return [title(plain.good), el('p', { text: plain.goodNote }), remark(), el('div', { class: 'as-row' }, button(plain.another, ctx.fresh, { primary: true, attributes: { 'data-focus': 'fresh' } }),
    button(words.undo, () => ctx.undo(solved.key), { attributes: { 'data-focus': 'undo' } }))];
  if (talk.state === 'said' && !talk.request) return [title(talk.title), ctx.toldLine(), ctx.saidBlock()];
  if (talk.state === 'stopped' && !current() && !talk.request) return [title(talk.title), ctx.toldLine(), remark(), notice(stoppedText(false), { action: button(words.resume, ctx.again, { attributes: { 'data-focus': 'notice' } }) })];
  // An instruction of safety stays in sight while the request is written.
  if (wantsRequest()) return [title(ownWords().length ? plain.request : plain.blank), view?.warning ? notice(view.warning, { tone: 'is-danger', symbol: 'shield' }) : talk.state === 'failed' ? notice(plain.failed, { action: button(words.retry, ctx.again, { attributes: { 'data-focus': 'notice' } }) })
    : view && !citedSources(view).length && !view.advice.length ? el('p', { text: spaced([view.state === 'tried' ? plain.exhausted : plain.nothing, view.question].filter(Boolean).join(' ')) }) : null, remark(), ...requestForm(ctx)];
  return [title(talk.title), ctx.toldLine(), talk.state === 'stopped' ? notice(stoppedText(true), { action: button(words.resume, ctx.again, { attributes: { 'data-focus': 'notice' } }) }) : null, remark(), view?.work?.unreachable ? ctx.connectNotice() : null, step(ctx, current())];
}
function step(ctx, gesture) {
  const source = gesture.sources[0];
  return el('section', { class: 'as-card' + (gesture.advice ? ' is-advice' : ''), dataset: { gesture: gesture.key } },
    el('h3', { text: gesture.advice ? plain.advice : plain.tryThis }),
    gesture.steps.length > 1 ? el('ol', { class: 'as-plain-steps' }, ...gesture.steps.map(line => el('li', {}, el('span', { text: spaced(line) })))) : el('p', { class: 'as-said', text: spaced(stepped(gesture.steps[0])) }),
    source ? el('p', { class: 'as-muted', text: spaced(`${plain.from} « ${source.title} »`) }) : null,
    talk.view.question ? el('p', { class: 'as-muted', text: spaced(talk.view.question) }) : null,
    el('div', { class: 'as-verdict' }, button(plain.works, () => ctx.worked(gesture), { icon: 'check', attributes: { class: 'button as-yes', 'data-focus': 'worked:' + gesture.key, 'aria-keyshortcuts': 'Alt+1' } }),
      button(plain.fails, () => ctx.failed(gesture), { icon: 'close', attributes: { class: 'button as-no', 'data-focus': 'failed:' + gesture.key, 'aria-keyshortcuts': 'Alt+2' } })));
}

/** What stands under the message box: the way out is always in sight. */
export function under(ctx) {
  const asked = talk.state !== 'empty', row = [];
  const link = (label, run, id) => button(label, run, { attributes: { class: 'button as-link', 'data-focus': id } });
  if (!wantsRequest() && talk.state !== 'working' && !talk.view?.warning) row.push(link(plain.ask, () => write(ctx), 'request'));
  if (!asked && ctx.env.user) row.push(link(plain.status, () => ctx.formerPage(plain.status), 'status'));
  return [el('p', { class: 'as-muted', text: asked && current() && !wantsRequest() ? plain.ready : plain.password }), row.length ? el('div', { class: 'as-row' }, ...row) : null];
}
