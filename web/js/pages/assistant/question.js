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
  error: '', facts: [], thought: '', stage: '', components: null, took: 0, results: new Map(), notes: [], tried: new Set(), open: new Set(), chosen: '', handed: '', messages: [], sheets: new Map(), request: false, decided: false, lead: '', passing: false, dropped: false, written: null, requested: false, letter: null
});
// The words typed and the mode belong to the person, not to the question.
export const talk = { ...fresh(), mode: 'tech', scope: '', ticket: null, installation: '', typed: '' };

/** A new question starts without a ticket: a follow-up must never reach the ticket of the former one. */
export function newTalk({ mode = talk.mode, ticket = null } = {}) {
  talk.pending?.controller.abort();
  Object.assign(talk, fresh(), { mode, ticket });
  showActivity();
}
export function clearAssistantContext() { newTalk(); talk.scope = ''; shown.page?.renewed(); shown.page?.paint(); }

/** What an answer was given for: another person, another profile or another GLPI must never see it.
 * A new collection of the table is none of these, so its revision does not count. */
export function sessionScope(session) {
  const profile = session?.profile;
  return JSON.stringify([session?.installation || '', session?.account || '', profile?.active, profile?.assigned, !!profile?.canConfigure,
    [...(profile?.choices || [])].sort(), !!session?.testMode]);
}
/** Whether what was read for one may be shown to the other. A GLPI or an account that nobody knew yet is not another one. */
export function sameScope(one, other) {
  if (!one || !other || one === other) return true;
  const known = JSON.parse(other);
  return JSON.parse(one).every((value, index) => index < 2 && (!value || !known[index]) || JSON.stringify(value) === JSON.stringify(known[index]));
}
/** Whose conversation it is, once more is known: a connection that is lost takes no name away. */
export function joinScope(one, other) {
  const known = one ? JSON.parse(one) : [];
  return JSON.stringify(JSON.parse(other).map((value, index) => index < 2 ? value || known[index] || '' : value));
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
const cut = (text, most) => String(text || '').slice(0, most);
/** The exchange that the next question continues, in the lengths that the host accepts. What was tried leaves what was offered, and what was asked
 * without an answer, stopped or broken, is told: the host never answered it, and so knows nothing of it. */
function carried({ again = false } = {}) {
  const open = !again && ['working', 'stopped', 'failed'].includes(talk.state) ? talk.asked : null, silent = open?.said || '', known = open?.thread || talk.thread;
  if (!known && !silent && !talk.tried.size) return null;
  const subject = talk.title, thread = known || { subject: cut(subject, 140), question: cut(subject, 200), answer: '', cited: [], said: [], root: cut(subject, 200), shown: [] };
  const problem = thread.problem || { told: known ? cut(subject, 900) : '', asked: '', offered: [], tried: [], ticket: ticketHere() };
  const added = cut(silent, 450), told = added ? [cut(problem.told, 899 - added.length), added].filter(Boolean).join('\n') : problem.told;
  return { ...thread, problem: { ...problem, told, offered: (problem.offered || []).filter(key => !talk.tried.has(key)), tried: [...new Set([...(problem.tried || []), ...talk.tried])].slice(-24) } };
}
export const host = url => { try { return new URL(url).host; } catch { return ''; } };
/** The number of the ticket in hand. Empty when it belongs to another GLPI than the open one, where the same number is another ticket. */
export function ticketHere(installation = talk.installation) {
  const { id = '', url = '' } = talk.ticket || {};
  return host(url) && host(installation) && host(url) !== host(installation) ? '' : id;
}
/** What the host adds to an answer, without what the page draws in its own words. */
function added(result) {
  const said = String(result.notice || ''), warning = result.view?.warning || '';
  return [(warning ? said.replace(warning, '') : said).replace(talk.mode === 'tech' && result.view?.work?.unreachable ? /GLPI n’a pas pu être lu : seuls les tickets copiés sur ce poste ont été cherchés\./ : '', '').trim(),
    result.historyNotice ? words.notices.forgotten : ''].filter(Boolean).join('\n');
}

/** The request that was sent belongs to the former problem. One that was only written stays, with what is told since. */
function another() { Object.assign(talk, { written: null, requested: false }); shown.page?.renewed(); }

/** Sends one message. <code>told</code> is what the page adds under the title; without a title, the message is the title. */
export async function ask(env, message, { told = '', lead = '', again = false, search = false, explain = false, plain = false } = {}) {
  let text = String(message || '').trim();
  if (!text) return;
  talk.installation = env.installation;
  const interrupted = talk.pending;
  let thread;
  if (interrupted) {
    interrupted.replaced = true; interrupted.controller.abort();
    // A precision given while the assistant works joins the question in progress, which starts again with it.
    const both = interrupted.message + '\n' + text;
    if (both.length <= LONGEST) { text = both; thread = interrupted.thread; }
  }
  if (thread === undefined) thread = carried({ again });
  const root = talk.thread?.root || '';
  // A request that GLPI already has, and that nobody searched for, is over: what follows is another one.
  if (talk.requested && !talk.thread) { talk.passing = true; another(); }
  // An order that GLPI must carry out answers nothing here: what was on the screen comes back.
  const before = interrupted?.before || Object.fromEntries(['state', 'title', 'told', 'view', 'message', 'memory', 'notice', 'asked', 'facts', 'thought', 'stage', 'components', 'took', 'messages', 'error', 'chosen', 'passing', 'dropped', 'decided', 'letter'].map(name => [name, name === 'told' ? [...talk.told] : talk[name]]));
  // « Ça marche » closed the problem of a requester: what comes next is answered on the screen, and not under « Bonne journée ».
  if (talk.mode === 'user' && talk.notes.some(note => note.verdict === 'worked')) {
    Object.assign(before, { notes: talk.notes, results: talk.results });
    talk.notes = talk.notes.filter(note => note.verdict !== 'worked'); talk.results = new Map([...talk.results].filter(([, verdict]) => verdict !== 'worked'));
  }
  // A greeting, or a conversation that is only read again, is not the title of what follows.
  if (talk.passing) Object.assign(talk, { title: '', told: [], passing: false });
  if (!talk.title) talk.title = text; else if (told) talk.told.push(told);
  const controller = new AbortController(), pending = { controller, message: text, thread, requestId: crypto.randomUUID(), started: performance.now(), before };
  const { api } = env, scope = joinScope(before.title ? talk.scope : '', sessionScope(env.state.session));
  Object.assign(talk, { state: 'working', pending, scope, asked: { message: text, thread, lead, search, explain, plain, said: lead ? '' : interrupted ? text : told || text }, view: null, message: '', memory: null, notice: '', error: '', facts: [], thought: '', stage: '', components: null, chosen: '', handed: '', messages: [], request: false, decided: false, dropped: false, lead, letter: null });
  const current = () => talk.pending === pending && !controller.signal.aborted;
  /** A text to copy is no answer to the problem in hand: what was on the screen stays under it. One that changes the former text keeps its title. */
  function letter(written) {
    const alone = { state: 'said', view: null, message: '', notice: '', passing: true, ...(!written.fresh && before.letter ? { title: before.title, told: before.told } : {}) };
    Object.assign(talk, before.view ? before : alone, { letter: written });
  }
  const watch = watching(api, pending, scope, current);
  shown.page?.paint(); shown.page?.announce(words.announce.search); showActivity('working');
  const requester = talk.mode === 'user', preview = requester && !env.user;
  const recall = !preview && readPreference('memory') === 'on', history = !preview && readPreference('history') === 'on';
  // A conversation that goes on already says which ticket it speaks of. One that the host could not read then is not named again: it would start another.
  const number = !requester && (!thread?.problem || thread.problem.ticket === ticketHere()) ? ticketHere() : '';
  try {
    const result = await api.call('assistant.ask', {
      question: text, requestId: pending.requestId, conversationId: talk.id, historyConversationId: talk.id, thread, memory: recall, rerank: true, history, learn: history && readPreference('learning') === 'on',
      sheets: readPreference('sheets') === 'on', documents: !requester && readPreference('documents') === 'on', ...readGenerationPreference(), ...(env.user ? {} : { reasoning: readPreference('reasoning') }),
      ...(preview ? { mode: 'requester' } : {}), ...(number ? { ticket: number } : {}),
      // « Plus court » changes the text on the screen. « Chercher dans les tickets résolus » wants no text at all.
      // « Expliquer quand même » wants the general meaning of a name that nothing here explains.
      ...(plain ? { plain: true } : {}), ...(search ? { search: true } : explain ? { explain: true } : before.letter && !before.letter.named && !requester ? { draft: cut(before.letter.text, LONGEST) } : {})
    }, { signal: controller.signal });
    if (!current()) return;
    talk.took = performance.now() - pending.started;
    if (result?.route === 'glpi') { Object.assign(talk, before, { handed: text }); return; }
    if (result?.talk === 'text') {
      // What is written here of a name is shown under one sentence, each source on its line. Copied, it goes whole.
      const { named = '', others: sources = [], about = null, state = '' } = result.view || {};
      letter({ text: named ? result.message.split('\n')[0] : result.message, whole: result.message, note: [result.mark, result.notice].filter(Boolean).join(' '), asked: text, fresh: !!result.searchable, named, sources, about, open: state === 'told' });
      // What follows a ticket told in a few lines speaks of it, unless an answer is in hand.
      if (about && !before.view) Object.assign(talk, { ticket: { id: about.ticket, title: about.title, url: about.url }, thread: null });
      return;
    }
    // « Merci » is answered in a word: the answer stays, and the word enters neither the title nor what is written in GLPI.
    if (result.mode === 'chat' && before.view) { Object.assign(talk, before, { notice: result.message || '', decided: true }); return; }
    // A word to the memory has its own card and its own question. It changes neither the problem nor the answer to retry.
    if (result.mode === 'memory') {
      const aside = !!before.title && (!before.passing || !!before.letter);
      if (aside) Object.assign(talk, before);
      else Object.assign(talk, { state: 'said', message: result.message || '', notice: added(result), passing: true, components: result.components || talk.components });
      talk.memory = { result, text, aside };
      return;
    }
    if (root && result.thread?.root && result.thread.root !== root) {
      // Another problem: neither the results nor the ticket of the former one are its own.
      Object.assign(talk, { title: text, told: [], notes: [], results: new Map(), tried: new Set(), sheets: new Map(), ticket: null });
      if (talk.requested) another();
    }
    if (result.view?.about) talk.ticket = { id: result.view.about.ticket, title: result.view.about.title, url: result.view.about.url };
    if (result.thread) talk.thread = result.thread;
    if (result.view) measured(talk.took);
    Object.assign(talk, { state: result.view ? 'answer' : 'said', view: withKeys(result.view, result.points), message: result.message || '',
      notice: added(result), passing: result.mode === 'chat', components: result.components || talk.components });
  } catch (error) {
    if (talk.pending !== pending || pending.replaced) return;
    // The host may drop a question by itself, on a lock or a new model: it is stopped, not broken.
    const stopped = controller.signal.aborted || error?.name === 'AbortError' || error?.code === 'CANCELLED', begun = talk.letter?.draft ? talk.letter.text : '';
    // What was already written may be enough, but not in the place of a whole text that was only being changed.
    if (begun && stopped && !before.letter) { letter({ text: begun, note: words.letter.cut, asked: text, fresh: true }); return; }
    talk.letter = before.letter;
    // Nothing new came: the answer in hand stays on the screen, with its alert. A requester whose question broke reads that, and the way out.
    if (!talk.view && !before.notes && (stopped || talk.mode === 'tech')) talk.view = before.view;
    Object.assign(talk, { state: stopped ? 'stopped' : 'failed', dropped: stopped && !pending.stopped, error: stopped ? '' : error?.message || '', took: performance.now() - pending.started });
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
      // Nothing is searched for a text: none of the four steps is taken.
      if (event.stage === 'text') talk.letter = { text: '', draft: true };
      talk.stage = Math.max(talk.stage || 0, stages[event.stage] ?? 0);
      if (event.label && talk.facts.at(-1)?.label !== event.label) talk.facts.push({ label: event.label, stage: event.stage, ticket: event.ticket || '', at: performance.now() - pending.started });
      shown.page?.progress();
    })),
    api.on('assistant.view', mine(event => {
      const before = talk.view; talk.view = withKeys(event.view);
      shown.page?.progress();
      if (!before?.warning && talk.view?.warning) shown.page?.announce(talk.view.warning);
      else if (!before?.gestures.length && talk.view?.gestures.length) shown.page?.announce(words.announce.found(talk.view.gestures.length));
    })),
    api.on('assistant.text', mine(event => { talk.letter = { text: event.text || '', draft: true }; shown.page?.writing(); })),
    api.on('assistant.thought', mine(event => { talk.thought = event.text || ''; shown.page?.thinking(); })),
    api.on('relais.components', mine(event => { talk.components = event.components; })),
    api.on('relais.scope.changed', mine(() => retire())),
    api.on('session.changed', session => { if (current() && !sameScope(scope, sessionScope(session))) retire(); })
  ];
  const onClose = () => pending.controller.abort();
  window.addEventListener('pagehide', onClose);
  return () => { for (const stop of off) stop(); window.removeEventListener('pagehide', onClose); };
}
/** The rights or the source changed: nothing read before may stay on the screen. */
export function retire() {
  const had = talk.state !== 'empty' || talk.request;
  clearAssistantContext();
  if (had) { talk.notice = words.notices.changed; shown.page?.paint(); }
}
export function stop() { if (talk.pending) { talk.pending.stopped = true; talk.pending.controller.abort(); } }
/** The same question again: after a stop, a failure, or while GLPI did not answer. */
export function again(env) {
  if (!talk.asked) return;
  const { message, thread, lead, search, explain, plain } = talk.asked;
  talk.thread = thread;
  return ask(env, message, { lead, again: true, search, explain, plain });
}

export const gestures = () => talk.view?.gestures || [];
/** The gesture in hand: the one chosen, else the first that nobody has failed with. */
export function activeKey() {
  const list = gestures();
  return (list.find(gesture => gesture.key === talk.chosen) || list.find(gesture => talk.results.get(gesture.key) !== 'failed'))?.key || '';
}
/** One line for a gesture: what the model wrote, the first sentence of a ticket, or the title of a sheet, whose text is a list of steps. */
export const nameOf = gesture => gesture.written || !gesture.sources[0] ? gesture.steps[0]
  : gesture.sources[0].ticket ? gesture.steps[0].split(/(?<=[.!?])\s|\n/)[0] : gesture.sources[0].title || gesture.steps[0];

/** A sheet of the application, given in its own words: its title names it, and all its steps follow. */
export const isSheet = gesture => !gesture.written && gesture.sources[0]?.kind === 'sheet';

/** « Sans effet » or « A réglé »: the notebook keeps it, and the next question starts after it. */
export function mark(gesture, verdict) {
  undo(gesture.key);
  talk.results.set(gesture.key, verdict); talk.chosen = verdict === 'worked' ? gesture.key : '';
  const note = { key: gesture.key, keys: keysOf(gesture), verdict, text: isSheet(gesture) ? words.sheetNamed(nameOf(gesture)) : nameOf(gesture), memory: '' };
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
  for (const thread of [talk.thread, talk.asked?.thread]) if (thread?.problem) thread.problem.tried = (thread.problem.tried || []).filter(old => !note.keys.includes(old));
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
