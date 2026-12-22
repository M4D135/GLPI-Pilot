import { readPreference, readGenerationPreference } from '../../assistant-preferences.js';
import { showActivity } from '../../assistant-activity.js';
import { words } from './mots.js';

// The problem in hand, and the talk with the host. It outlives the page: a question goes on while the person works elsewhere,
// and only a change of session, or a new question, retires it.
export const LONGEST = 4000;
const USUAL = 'glpi-pilot:assistant:durees';

/** The page shown now, or null. It draws; nothing here touches the document. */
export const shown = { page: null };
const fresh = () => ({
  state: 'empty', id: crypto.randomUUID(), title: '', told: [], thread: null, asked: null, pending: null, view: null, message: '', memory: null, notice: '',
  error: '', facts: [], thought: '', stage: '', components: null, took: 0, results: new Map(), notes: [], tried: new Set(), open: new Set(), chosen: '', handed: '', messages: [], sheets: new Map(), request: false, decided: false, lead: '', written: null, requested: false
});
// The words typed and the mode belong to the person, not to the question.
export const talk = { ...fresh(), mode: 'tech', scope: '', ticket: null, typed: '' };

/** A new question starts without a ticket: a follow-up must never reach the ticket of the former one. */
export function newTalk({ mode = talk.mode, ticket = null } = {}) {
  talk.pending?.controller.abort();
  Object.assign(talk, fresh(), { mode, ticket });
  showActivity();
}
export function clearAssistantContext() { newTalk(); talk.scope = ''; shown.page?.paint(); }

/** What an answer was given for: another person, another profile or another GLPI must never see it.
 * A new collection of the table is none of these, so its revision does not count. */
export function sessionScope(session) {
  const profile = session?.profile;
  return JSON.stringify([session?.sourceId, session?.accountScope, session?.entityScope, profile?.active, profile?.assigned, !!profile?.canConfigure,
    [...(profile?.choices || [])].sort(), !!session?.testMode]);
}

const durations = () => { try { return JSON.parse(localStorage.getItem(USUAL) || '[]').filter(Number.isFinite); } catch { return []; } };
/** What a question usually takes here, in milliseconds. Unknown until three were measured. */
export function usual() {
  const list = durations().sort((a, b) => a - b);
  return list.length < 3 ? 0 : list[Math.floor(list.length / 2)];
}
function measured(ms) { try { localStorage.setItem(USUAL, JSON.stringify([...durations(), Math.round(ms)].slice(-9))); } catch { /* The estimate is only a comfort. */ } }

export const keysOf = gesture => [gesture.key, ...gesture.sources.map(source => source.key), ...(gesture.also || [])];
/** Every ticket that tells a gesture: the answer lists their keys apart from what is drawn. */
function withKeys(view, points = []) {
  if (!view) return null;
  return { ...view, gestures: (view.gestures || []).map(gesture => ({ ...gesture,
    also: points.filter(point => gesture.sources.some(source => source.key === point.sourceKey)).flatMap(point => point.also || []) })) };
}
/** What was tried leaves what was offered: the host then looks elsewhere instead of telling it again. */
function carried() {
  if (!talk.thread) return null;
  const problem = talk.thread.problem || { told: talk.title, asked: '', offered: [], tried: [] };
  return { ...talk.thread, problem: { ...problem, offered: (problem.offered || []).filter(key => !talk.tried.has(key)), tried: [...new Set([...(problem.tried || []), ...talk.tried])].slice(-24) } };
}

/** Sends one message. <code>told</code> is what the page adds under the title; without a title, the message is the title. */
export async function ask(env, message, { told = '', lead = '' } = {}) {
  let text = String(message || '').trim();
  if (!text) return;
  const interrupted = talk.pending;
  if (interrupted) {
    // A precision given while the assistant works joins the question in progress, which starts again with it.
    interrupted.replaced = true; interrupted.controller.abort();
    text = interrupted.message + '\n' + text;
  }
  const thread = interrupted ? interrupted.thread : carried(), root = talk.thread?.root || '';
  // An order that GLPI must carry out answers nothing here: what was on the screen comes back.
  const before = interrupted?.before || Object.fromEntries(['state', 'title', 'told', 'view', 'message', 'memory', 'asked', 'facts', 'thought', 'stage', 'components', 'took', 'messages', 'error', 'chosen'].map(name => [name, name === 'told' ? [...talk.told] : talk[name]]));
  if (!talk.title) talk.title = text; else if (told) talk.told.push(told);
  const controller = new AbortController(), pending = { controller, message: text, thread, requestId: crypto.randomUUID(), started: performance.now(), before };
  const { api } = env, scope = sessionScope(env.state.session);
  Object.assign(talk, { state: 'working', pending, scope, asked: { message: text, thread }, view: null, message: '', memory: null, notice: '', error: '', facts: [], thought: '', stage: '', components: null, chosen: '', handed: '', messages: [], request: false, decided: false, lead });
  const current = () => talk.pending === pending && !controller.signal.aborted;
  const watch = watching(api, pending, scope, current);
  shown.page?.paint(); shown.page?.announce(words.announce.search); showActivity('working');
  const requester = talk.mode === 'user', preview = requester && !env.user;
  const recall = !preview && readPreference('memory') === 'on', history = !preview && readPreference('history') === 'on';
  try {
    const result = await api.call('assistant.ask', {
      question: text, requestId: pending.requestId, conversationId: talk.id, historyConversationId: talk.id, thread, memory: recall, rerank: true, history, learn: history && readPreference('learning') === 'on',
      sheets: readPreference('sheets') === 'on', documents: !requester && readPreference('documents') === 'on', ...readGenerationPreference(), ...(env.user ? {} : { reasoning: readPreference('reasoning') }),
      ...(preview ? { mode: 'requester' } : {}), ...(talk.ticket && !requester ? { ticket: talk.ticket.id } : {})
    }, { signal: controller.signal });
    if (!current()) return;
    talk.took = performance.now() - pending.started;
    if (result?.route === 'glpi') { Object.assign(talk, before, { handed: text }); return; }
    if (root && result.thread?.root && result.thread.root !== root) Object.assign(talk, { title: text, told: [], notes: [], results: new Map(), tried: new Set(), sheets: new Map() });
    if (result.thread) talk.thread = result.thread;
    if (result.view) measured(talk.took);
    Object.assign(talk, { state: result.view ? 'answer' : 'said', view: withKeys(result.view, result.points), message: result.message || '', memory: result.mode === 'memory' ? result : null,
      notice: result.historyNotice || '', components: result.components || talk.components });
  } catch (error) {
    if (talk.pending !== pending || pending.replaced) return;
    // The host may drop a question by itself, on a lock or a new model: it is stopped, not broken.
    const stopped = controller.signal.aborted || error?.name === 'AbortError' || error?.code === 'CANCELLED';
    Object.assign(talk, { state: stopped ? 'stopped' : 'failed', error: stopped ? '' : error?.message || '', took: performance.now() - pending.started });
  } finally {
    watch();
    if (talk.pending === pending) {
      talk.pending = null;
      showActivity(shown.page ? 'idle' : talk.state === 'failed' || talk.handed ? 'review' : 'ready');
      shown.page?.paint();
      shown.page?.announce(talk.handed ? '' : talk.state === 'stopped' ? words.announce.stopped : talk.state === 'failed' ? words.announce.failed : words.announce.ready);
      shown.page?.settled();
    }
  }
}

function watching(api, pending, scope, current) {
  const mine = fn => event => { if (current() && event?.requestId === pending.requestId) fn(event); };
  const stages = { search: 0, read: 1, live: 1, compare: 2, write: 3 };
  const off = [
    api.on('assistant.step', mine(event => {
      talk.stage = Math.max(talk.stage || 0, stages[event.stage] ?? 0);
      if (event.label && talk.facts.at(-1)?.label !== event.label) talk.facts.push({ label: event.label, stage: event.stage, ticket: event.ticket || '', at: performance.now() - pending.started });
      shown.page?.progress();
    })),
    api.on('assistant.view', mine(event => {
      const first = !talk.view; talk.view = withKeys(event.view);
      shown.page?.progress();
      if (first && talk.view?.gestures.length) shown.page?.announce(words.announce.found(talk.view.gestures.length));
    })),
    api.on('assistant.thought', mine(event => { talk.thought = event.text || ''; shown.page?.thinking(); })),
    api.on('relais.components', mine(event => { talk.components = event.components; })),
    api.on('relais.scope.changed', mine(() => retire())),
    api.on('session.changed', session => { if (current() && sessionScope(session) !== scope) retire(); })
  ];
  const onClose = () => pending.controller.abort();
  window.addEventListener('pagehide', onClose);
  return () => { for (const stop of off) stop(); window.removeEventListener('pagehide', onClose); };
}
/** The rights or the source changed: nothing read before may stay on the screen. */
export function retire() {
  const had = talk.state !== 'empty';
  clearAssistantContext();
  if (had) { talk.notice = words.notices.changed; shown.page?.paint(); }
}
export function stop() { talk.pending?.controller.abort(); }
/** The same question again: after a stop, a failure, or while GLPI did not answer. */
export function again(env) {
  if (!talk.asked) return;
  const { message, thread } = talk.asked;
  if (thread) talk.thread = thread;
  return ask(env, message);
}

export const gestures = () => talk.view?.gestures || [];
/** The gesture in hand: the one chosen, else the first that nobody has failed with. */
export function activeKey() {
  const list = gestures();
  return (list.find(gesture => gesture.key === talk.chosen) || list.find(gesture => talk.results.get(gesture.key) !== 'failed'))?.key || '';
}
export const nameOf = gesture => gesture.written || !gesture.sources[0]?.ticket ? gesture.steps[0] : gesture.steps[0].split(/(?<=[.!?])\s|\n/)[0];

/** « Sans effet » or « A réglé »: the notebook keeps it, and the next question starts after it. */
export function mark(gesture, verdict) {
  undo(gesture.key);
  talk.results.set(gesture.key, verdict); talk.chosen = verdict === 'worked' ? gesture.key : '';
  const note = { key: gesture.key, keys: keysOf(gesture), verdict, text: nameOf(gesture), memory: '' };
  talk.notes.push(note);
  if (verdict === 'failed') for (const key of note.keys) if (!key.startsWith('advice:')) talk.tried.add(key);
  return note;
}
export function undo(key) {
  const index = talk.notes.findIndex(note => note.key === key);
  if (index < 0) return null;
  const [note] = talk.notes.splice(index, 1);
  talk.results.delete(key); talk.chosen = '';
  for (const old of note.keys) if (!talk.notes.some(other => other.verdict === 'failed' && other.keys.includes(old))) talk.tried.delete(old);
  if (talk.thread?.problem) talk.thread.problem.tried = (talk.thread.problem.tried || []).filter(old => !note.keys.includes(old));
  return note;
}
export const exhausted = () => gestures().length > 0 && gestures().every(gesture => talk.results.get(gesture.key) === 'failed');
/** « Autre piste » leaves aside every gesture on the screen, without telling that it was tried. */
export function setAside() { for (const gesture of gestures()) for (const key of keysOf(gesture)) talk.tried.add(key); }

/** The tickets cited in an answer, each once, with what is known of it. */
export function citedSources(view = talk.view) {
  const list = new Map();
  for (const gesture of view?.gestures || []) for (const source of gesture.sources) if (!list.has(source.key)) list.set(source.key, source);
  return [...list.values()];
}
export const keptTickets = view => new Set(citedSources(view).flatMap(source => [source.ticket, ...(source.also || []).map(item => item.ticket)]).filter(Boolean)).size;
