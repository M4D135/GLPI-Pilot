import { el, button, icon } from '../../ui.js';
import { words, shortDate, stateLine, hourLine, timesLine, workLine, spaced, stepped } from './mots.js';
import { talk, activeKey, citedSources, keptTickets, exhausted, nameOf, isSheet } from './question.js';
import { workDetail } from './enquete.js';

const EXCERPT = 150;
const fold = (id, open) => ({ 'aria-expanded': String(open), 'aria-controls': id });
const labelOf = source => source.ticket ? '#' + source.ticket : source.title;
const proofId = (key, place = '') => 'as-proof-' + place + key.replace(/[^\w-]/g, '_');
function toggle(ctx, key) { talk.open.has(key) ? talk.open.delete(key) : talk.open.add(key); ctx.paint(); }

/** A citation. Where the tickets are already open beside the answer, it shows the right one instead of pushing the text down. */
function reference(ctx, source) {
  const open = talk.open.has(source.key);
  return el('button', { type: 'button', class: 'as-ref', title: words.proof.page, 'data-focus': 'ref:' + source.key, ...fold(proofId(source.key), open), onClick: event => {
    const beside = document.getElementById(proofId(source.key, 'side'));
    if (beside?.offsetParent) { ctx.origin = event.currentTarget.dataset.focus; ctx.showProof(beside, labelOf(source)); return; }
    ctx.origin = event.currentTarget.dataset.focus; toggle(ctx, source.key);
  } }, el('span', { text: labelOf(source) }));
}

/** The exact text that was read, and where. */
export function passage(ctx, source, place = '') {
  const also = source.also || [];
  return el('dl', { class: 'as-passage', id: proofId(source.key, place), tabIndex: place ? -1 : undefined },
    place ? el('div', { class: 'as-passage-head' }, el('strong', { text: labelOf(source) }), el('small', { text: [shortDate(source.date), words.kinds[source.kind]].filter(Boolean).join(', ') })) : null,
    source.ticket && source.title ? el('div', { class: 'as-passage-title', text: source.title }) : null,
    source.problem ? [el('dt', { text: words.proof.problem }), el('dd', { class: 'as-exact', text: source.problem })] : null,
    el('dt', { text: source.ticket ? words.proof.done : words.proof.text }), el('dd', { class: 'as-exact', text: source.text }),
    also.length ? [el('dt', { text: words.proof.also }), el('dd', { text: also.map(item => '#' + item.ticket + ' ' + item.title).join(' ; ') })] : null,
    source.ticket && !ctx.env.user ? el('div', {}, button(words.proof.open, () => ctx.openTicket(source), { icon: 'ticket', attributes: { 'data-focus': 'open' + place + ':' + source.key } })) : null);
}

function excerpt(text) {
  const flat = String(text || '').replace(/\s+/g, ' ').trim();
  return flat.length <= EXCERPT ? flat : flat.slice(0, flat.lastIndexOf(' ', EXCERPT)) + '…';
}

/** The numbered gestures. The one in hand is open, the others fold to a line; a gesture whose proof is being read stays open too. */
export function gestureList(ctx, { drafts = false } = {}) {
  const active = activeKey();
  return el('ol', { class: 'as-gestures' }, ...talk.view.gestures.map((gesture, index) => {
    const verdict = talk.results.get(gesture.key), number = el('span', { class: 'as-number', text: String(index + 1) }), first = gesture.sources[0];
    if (verdict === 'failed') return el('li', { class: 'as-gesture is-over' }, el('h4', {}, icon('close'), el('span', { text: nameOf(gesture) }), button(words.undo, () => ctx.undo(gesture.key), { attributes: { class: 'button as-link', 'data-focus': 'undo:' + gesture.key } })),
      el('p', { class: 'as-times', text: words.failedNote }));
    const open = gesture.key === active || gesture.sources.some(source => talk.open.has(source.key));
    if (!open) return el('li', { class: 'as-gesture is-folded' }, el('h4', {}, el('button', { type: 'button', 'aria-expanded': 'false', 'data-focus': 'gesture:' + gesture.key, onClick: () => { talk.chosen = gesture.key; ctx.paint(); ctx.focus('worked:' + gesture.key); } },
      number, el('span', { text: spaced(nameOf(gesture)) }), el('small', { text: words.past[gesture.past] || timesLine(gesture) }))));
    const told = !gesture.written && first?.ticket, sheet = isSheet(gesture), steps = sheet ? gesture.steps : gesture.steps.slice(1);
    return el('li', { class: 'as-gesture is-open', dataset: { gesture: gesture.key } },
      el('h4', { class: gesture.written || sheet ? '' : 'is-quoted' }, number, el('span', { text: spaced(sheet ? nameOf(gesture) : gesture.written ? gesture.steps[0] : told ? '« ' + stepped(gesture.steps[0]) + ' »' : stepped(gesture.steps[0])) })),
      // A sheet is there whole: nothing is left to open.
      el('p', { class: 'as-times' }, el('span', { text: timesLine(gesture) }), ...(sheet ? [] : gesture.sources.map(source => reference(ctx, source)))),
      sheet && steps.length === 1 ? el('p', { class: 'as-said', text: spaced(steps[0]) })
        : steps.length ? el('ol', { class: 'as-steps' + (sheet ? ' is-whole' : ''), start: sheet ? 1 : 2 }, ...steps.map(step => el('li', { text: spaced(step) }))) : null,
      gesture.written && first && !gesture.sources.some(source => talk.open.has(source.key)) ? el('p', { class: 'as-proof' }, el('q', { text: excerpt(first.text) }), ' ' + [shortDate(first.date), words.kinds[first.kind]].filter(Boolean).join(', ')) : null,
      ...gesture.sources.filter(source => talk.open.has(source.key)).map(source => passage(ctx, source)),
      drafts ? null : el('div', { class: 'as-row' },
        button(words.worked, () => ctx.worked(gesture), { icon: 'check', attributes: { class: 'button as-yes', 'aria-pressed': String(verdict === 'worked'), 'data-focus': 'worked:' + gesture.key, 'aria-keyshortcuts': 'Alt+1' } }),
        verdict === 'worked' ? button(words.undo, () => ctx.undo(gesture.key), { attributes: { 'data-focus': 'undo:' + gesture.key } })
          : button(words.failed, () => ctx.failed(gesture), { icon: 'close', attributes: { class: 'button as-no', 'data-focus': 'failed:' + gesture.key, 'aria-keyshortcuts': 'Alt+2' } })));
  }));
}

export function notice(text, { tone = '', symbol = 'help', action = null, role } = {}) {
  return el('div', { class: 'as-notice ' + tone, role }, icon(symbol), el('span', { text: spaced(text) }), action);
}

export const stoppedText = found => words.notices[(talk.dropped ? 'dropped' : 'stopped') + (found ? '' : 'Alone')];
/** What went wrong or is missing. The answer keeps the same shape under it. */
function notices(ctx) {
  const view = talk.view, work = view?.work || {}, found = !!view?.gestures.length, list = [];
  const act = (label, run) => button(label, run, { attributes: { 'data-focus': 'notice' } });
  if (view?.warning) list.push(notice(view.warning, { tone: 'is-danger', symbol: 'shield', role: 'alert' }));
  if (talk.state === 'stopped') list.push(notice(stoppedText(found), { tone: 'is-warning', action: act(words.resume, ctx.again) }));
  if (talk.state === 'failed') list.push(notice([found ? words.notices.failed : words.notices.failedAlone, found ? '' : talk.error].filter(Boolean).join(' '), { tone: 'is-warning', action: act(words.retry, ctx.again) }));
  if (talk.state === 'answer' && work.model === 'failed') list.push(notice(words.notices.failed, { tone: 'is-warning', action: act(words.retry, ctx.again) }));
  if (talk.state === 'answer' && work.model === 'absent' && found) list.push(notice(words.notices.absent, { tone: 'is-warning', action: act(words.configure, () => ctx.navigate('settings', { section: 'assistant' })) }));
  if (work.unreachable) list.push(notice(words.notices.copy, { tone: 'is-warning', action: act(words.recheck, ctx.again) }));
  if (view?.cautions?.length) list.push(notice(words.caution + ' ' + view.cautions.join(' '), { tone: 'is-warning', symbol: 'shield' }));
  if (exhausted()) list.push(notice(words.exhausted, { symbol: 'search' }));
  if (talk.notice) list.push(notice(talk.notice));
  return list;
}

const onlyNotes = view => citedSources(view).every(source => source.kind === 'note');
/** Help that no ticket gave comes from no copy of GLPI either. */
const onlyHelp = view => view.gestures.length > 0 && !citedSources(view).some(source => source.ticket);
const heading = view => onlyHelp(view) ? onlyNotes(view) ? words.source.notes : words.source.help : view.work?.unreachable ? words.source.copy : words.source.glpi;

/** The answer, at the place of the search: gestures with their proof, then what no ticket proves, each under its own label. */
export function answer(ctx) {
  const view = talk.view, list = notices(ctx);
  if (!view) return list;
  const choice = view.state === 'choice', sheets = new Set(view.gestures.filter(isSheet).map(gesture => gesture.sources[0].key)), sources = citedSources().filter(source => !sheets.has(source.key)), kept = choice ? null : keptTickets(view), open = talk.open.has('work'), found = view.gestures.length > 0, over = talk.state === 'answer';
  // Under an alert, what to do is said: that no ticket tells it, or that one more detail would help, is not what this person has to read.
  const silent = view.warning ? '' : choice ? words.choice : view.state === 'tried' ? words.tried : view.state === 'nothing' && !found ? view.others?.length ? words.apart : words.nothing : onlyHelp(view) && !onlyNotes(view) && view.work?.read ? words.apart : '';
  const solved = talk.notes.some(note => note.verdict === 'worked' && view.gestures.some(gesture => gesture.key === note.key));
  return [...list, shared(ctx), el('div', { class: 'as-columns has-proofs' }, el('div', { class: 'as-zones' },
    view.state === 'alert' ? null : el('section', { class: 'as-zone is-glpi', 'aria-labelledby': 'as-source' },
      el('header', {}, el('h3', { id: 'as-source' }, icon('ticket'), el('span', { text: heading(view) })), view.state === 'close' && found ? el('p', { class: 'as-mention', text: words.close }) : null,
        over ? el('button', { type: 'button', class: 'as-work-line', 'data-focus': 'work', ...fold('as-work', open), onClick: () => toggle(ctx, 'work') }, el('span', { text: workLine(view.work, kept) })) : null),
      open && over ? workDetail() : null,
      silent ? el('p', { class: 'as-said', text: silent }) : null,
      silent && !choice && !found && !view.advice.length ? el('p', { class: 'as-muted', text: words.nothingNext }) : null,
      found ? gestureList(ctx) : null),
    ongoing(ctx),
    view.advice.length && !solved ? el('section', { class: 'as-zone is-advice', 'aria-labelledby': 'as-advice' }, el('header', {}, el('h3', { id: 'as-advice' }, icon('help'), el('span', { text: words.advice })), el('p', { text: words.adviceNote })),
      view.advice.length > 1 ? el('ol', { class: 'as-advice' }, ...view.advice.map(line => el('li', { text: spaced(line) }))) : el('p', { class: 'as-said', text: spaced(view.advice[0]) })) : null,
    view.others?.length ? others(ctx, view.others, !view.gestures.some(gesture => gesture.sources.some(source => source.ticket))) : null,
    solved ? notice(ctx.ticket() ? words.settled : words.settledAlone, { tone: 'is-good', symbol: 'check', action: button(ctx.ticket() ? words.readSolution : words.readFollowUp, () => ctx.sheet(ctx.ticket() ? 'solution' : 'followUp'), { attributes: { 'data-focus': 'solution' } }) }) : null),
  sources.length ? el('aside', { class: 'as-proofs', 'aria-label': words.proofs }, el('h3', { text: words.proofs }), ...sources.map(source => passage(ctx, source, 'side'))) : null)];
}

const plain = text => String(text || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
// « srv prd 17 » is SRV-PRD-17, and « A10 » is not A-1.
const called = name => new RegExp('(?<![\\p{L}\\p{N}])' + plain(name).split(/[\s._/-]+/).filter(Boolean).map(part => part.replace(/[*+?^${}()|[\]\\]/g, '\\$&')).join('[\\s._/-]?') + '(?![\\p{L}\\p{N}])', 'u');
/** What speaks of a name: each source with the sentence that says it. */
export function naming(ctx, sources, name) {
  const said = source => [source.problem, source.text].filter(Boolean).join('\n').split(/(?<=[.!?])\s+|\n+/).find(part => called(name).test(plain(part))) || source.text;
  return el('div', { class: 'as-others' }, el('ul', {}, ...sources.map(source => el('li', {}, el('div', { class: 'as-row' }, reference(ctx, source),
    source.ticket ? el('strong', { text: source.title }) : null, el('small', { class: 'as-muted', text: [shortDate(source.date), words.kinds[source.kind]].filter(Boolean).join(', ') })),
    talk.open.has(source.key) ? passage(ctx, source) : el('p', { class: 'as-exact', text: excerpt(said(source)) })))));
}

/** The cases that the answer does not use. Alone, they are all that the tickets say of this problem: they show at once. To a message of one word,
 * they are the problems to choose from. */
function others(ctx, list, alone) {
  const open = alone !== talk.open.has('others'), choice = talk.view.state === 'choice';
  return el('section', { class: 'as-others' }, el('button', { type: 'button', class: 'as-fold', 'data-focus': 'others', ...fold('as-others', open), onClick: () => toggle(ctx, 'others') }, el('span', { text: choice ? words.choices : alone ? words.closest(list.length) : words.others(list.length) })),
    open ? el('ul', { id: 'as-others' }, ...list.map(source => el('li', {}, el('div', { class: 'as-row' }, reference(ctx, source),
      choice ? el('button', { type: 'button', class: 'as-pick', title: words.choose(source.title), 'data-focus': 'choose:' + source.key, onClick: () => ctx.choose(source), text: source.title }) : el('strong', { text: source.title }), el('small', { class: 'as-muted', text: shortDate(source.date) })),
      talk.open.has(source.key) ? passage(ctx, source) : el('p', { class: 'as-exact', text: excerpt(source.text) })))) : null);
}

const openRow = (ctx, item, said) => el('li', {}, el('button', { type: 'button', class: 'as-ref', title: words.proof.open, 'data-focus': 'ongoing:' + item.key, onClick: () => ctx.openOngoing(item) }, el('span', { text: '#' + item.ticket })),
  el('strong', { text: item.title }), el('small', { text: said }));

/** Many people have had this problem since yesterday. It comes before the gestures: it may change which one to do first. */
export function shared(ctx) {
  const found = ctx.env.user ? null : talk.view?.shared;
  if (!found) return null;
  return el('section', { class: 'as-ongoing is-shared', 'aria-labelledby': 'as-shared' }, el('h3', { id: 'as-shared' }, icon('users'), el('span', { text: words.shared(found.count, hourLine(found.since)) })),
    el('p', { class: 'as-said', text: words.sharedNote }),
    el('ul', {}, ...found.tickets.map(item => openRow(ctx, item, [hourLine(item.opened), item.status].filter(Boolean).join(', ')))),
    found.count > found.tickets.length ? el('p', { text: words.sharedMore(found.count - found.tickets.length) }) : null);
}

/** The tickets not settled yet that tell the same problem. They settle nothing: they say who else has it now. */
export function ongoing(ctx) {
  const list = ctx.env.user ? [] : talk.view?.ongoing || [];
  if (!list.length) return null;
  return el('section', { class: 'as-ongoing', 'aria-labelledby': 'as-ongoing' }, el('h3', { id: 'as-ongoing' }, icon('clock'), el('span', { text: words.ongoing(list.length) })),
    el('ul', {}, ...list.map(item => openRow(ctx, item, stateLine(item)))),
    el('p', { text: words.ongoingNote(list.length) }));
}

/** The visible answer as a text. Its labels and its warnings leave with it: an advice pasted elsewhere is still an advice. */
export function answerText() {
  const view = talk.view;
  if (!view) return [talk.title, talk.message].filter(Boolean).join('\n\n');
  const marks = { worked: ' (a réglé)', failed: ' (sans effet)' }, refs = gesture => gesture.sources.length ? ' (' + gesture.sources.map(labelOf).join(', ') + ')' : '';
  const warned = [view.warning, talk.state === 'stopped' ? stoppedText(view.gestures.length > 0) : talk.state === 'failed' || view.work?.model === 'failed' ? words.notices.failed : '', view.work?.unreachable ? words.notices.copy : '',
    view.cautions?.length ? words.caution + ' ' + view.cautions.join(' ') : ''].filter(Boolean);
  const label = heading(view) + (view.state === 'close' ? ' : ' + words.close : '');
  return [[talk.title, ...(talk.told.length ? [words.told + ' ' + talk.told.join(' ')] : [])].join('\n'), warned.join('\n'),
    view.gestures.length ? [label, ...view.gestures.map((gesture, index) => [`${index + 1}. ${isSheet(gesture) ? `${nameOf(gesture)} (${words.kinds.sheet})` : gesture.steps[0] + refs(gesture)}${marks[talk.results.get(gesture.key)] || ''}`,
      ...gesture.steps.slice(isSheet(gesture) ? 0 : 1).map(step => '   - ' + step)].join('\n'))].join('\n')
      : view.state === 'choice' ? [words.choice, ...(view.others || []).map(source => `- ${source.title} (#${source.ticket})`)].join('\n') : view.state === 'tried' ? words.tried : view.state === 'nothing' ? words.nothing : '',
    view.advice.length ? [`${words.advice} (${words.adviceNote})`, ...view.advice.map(line => '- ' + line)].join('\n') : '', view.question].filter(Boolean).join('\n\n');
}
