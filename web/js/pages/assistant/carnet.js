import { el, button, icon } from '../../ui.js';
import { readPreference } from '../../assistant-preferences.js';
import { words } from './mots.js';
import { talk, undo, citedSources } from './question.js';

/** The notebook: what was tried on this problem, in the order it was tried. Only this page keeps it. */
export function notebook(ctx) {
  return el('section', { class: 'as-notebook', 'aria-label': words.notebook }, el('h3', {}, icon('log'), el('span', { text: words.notebook })),
    talk.notes.length ? el('ol', {}, ...talk.notes.map(note => el('li', { class: note.verdict === 'worked' ? 'is-good' : '' },
      el('div', {}, el('strong', { text: note.verdict === 'worked' ? words.worked : words.failed }), el('span', { text: note.text }), note.here ? el('span', { class: 'as-muted', text: words.onlyHere }) : null),
      button(words.undo, () => ctx.undo(note.key), { attributes: { class: 'button as-link', 'aria-label': words.undo + ' : ' + note.text, 'data-focus': 'note:' + note.key } })))) : null,
    el('p', { class: 'as-muted', text: words.notebookHelp }));
}

/** « A réglé » and « Sans effet » are kept for the other questions, through the operation the former page already uses: what failed once is proposed
 * after the rest. A sheet of the service keeps count of its own failures. */
export function remember(env, note, gesture) {
  const source = gesture.sources[0], works = note.verdict === 'worked';
  if (source?.key.startsWith('savoir:')) {
    const key = source.key, conversationId = talk.id;
    note.saving = works ? null : env.api.call('study.feedback', { key, works, conversationId })
      .then(saved => { if (saved?.receipt) note.study = { key, conversationId, undo: saved.receipt }; });
  }
  else if (source && readPreference('memory') === 'on') note.saving = env.api.call('relais.memory.feedback', { source: 'cache', installation: env.installation, conversationId: talk.id, cited: gesture.sources.map(item => item.key),
    key: source.key, works, question: [talk.title, ...talk.told].join(' ').slice(0, 600), confirmed: true })
    // What was already kept before this click is not this click's to forget.
    .then(saved => { if (!saved?.known) note.memory = saved?.item?.id || ''; });
  // An article or a general sheet has no ticket to remember. Whatever could not be kept is told.
  note.saving = note.saving?.catch(() => { note.here = true; });
  return note.saving;
}
export async function takeBack(env, key) {
  const note = undo(key);
  await note?.saving;
  if (note?.study) {
    // The notebook has already changed. Only the store can confirm that the card changed too.
    try { return (await env.api.call('study.feedback', note.study))?.saved === true; }
    catch { return false; }
  }
  if (!note?.memory) return;
  const preview = await env.api.call('relais.memory.forget.preview', { ids: [note.memory] });
  if (preview?.token) await env.api.call('relais.memory.forget', { token: preview.token, confirmed: true });
}

const clean = text => String(text || '').replace(/\s+/g, ' ').trim();

/** The follow-up: the facts told, then every result. The check is left open: only a person made it. */
export function followUpText() {
  const failed = talk.notes.filter(note => note.verdict === 'failed'), worked = talk.notes.filter(note => note.verdict === 'worked');
  return ['Constat : ' + [talk.title, ...talk.told].map(clean).map(line => /[.!?…]$/.test(line) ? line : line + '.').join(' '), ...failed.map(note => 'Sans effet : ' + clean(note.text)), ...worked.map(note => 'A réglé : ' + clean(note.text)),
    worked.length ? 'Contrôle : [à compléter]' : 'Suite : [à compléter]'].join('\n');
}
/** What worked: the gesture of the answer on the screen first, then the last one that was kept. */
const settled = () => { const list = talk.notes.filter(note => note.verdict === 'worked'); return list.findLast(note => talk.view?.gestures.some(item => item.key === note.key)) || list.at(-1); };
/** The solution says what worked, and nothing else. */
export function solutionText() {
  const note = settled(), gesture = talk.view?.gestures.find(item => item.key === note?.key), steps = gesture?.steps || [note?.text || '[à compléter]'];
  return [...steps.map(clean), 'Contrôle : [à compléter]'].join('\n');
}

/** Nothing of a ticket may leave in a message: neither its number, nor its title, nor its own words. */
export function withoutTickets(text, sources = citedSources()) {
  let result = String(text || '');
  for (const source of sources) for (const item of [source, ...(source.also || [])]) {
    // « Outlook » or « Windows 11 » say nothing of a ticket, even where one has that title or that number.
    if (item.title?.trim().split(/\s+/).length > 3) result = result.replaceAll(item.title, '');
    if (item.ticket) result = result.replace(new RegExp((item.ticket.length > 4 ? '(?:#|n[°º]\\s*|tickets?\\s+)?' : '(?:#|n[°º]\\s*|tickets?\\s+)') + '\\b' + item.ticket + '\\b', 'gi'), '');
  }
  return result.replace(/#\d+/g, '').replace(/\bticket n[°º]?\s*\d+/gi, '').replace(/\(\s*\)/g, '').replace(/[ \t]+([.,])/g, '$1').replace(/[ \t]{2,}/g, ' ').trim();
}
/** A simple text for the requester: the gesture that worked, or the question that decides. A raw ticket is never quoted to them. */
export function messageText() {
  const worked = settled(), gesture = talk.view?.gestures.find(item => item.key === worked?.key), first = gesture?.sources[0];
  const publishable = gesture && (gesture.written || first?.kind === 'article' || first?.kind === 'sheet');
  const body = worked ? ['Votre problème est réglé. Voici ce qui a été fait :', publishable ? withoutTickets(gesture.steps.join('\n')) : '[à compléter]', 'Si cela recommence, répondez à ce message.']
    : ['Nous cherchons d’où vient votre problème.', withoutTickets(talk.view?.question || '') || '[à compléter]', 'Merci de votre réponse.'];
  return ['Bonjour,', ...body, 'Cordialement'].join('\n\n');
}
