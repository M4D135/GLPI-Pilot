import { el, button, icon } from '../../ui.js';
import { words, seconds, spaced } from './mots.js';
import { talk, stop, usual } from './question.js';
import { gestureList, notice, ongoing, shared } from './reponse.js';

/** The four steps. One that the application did not take never lights up. */
function stages() {
  return el('ol', { class: 'as-stages', 'aria-label': words.stageList }, ...words.stages.map((label, index) => {
    const at = talk.stage || 0;
    return el('li', { class: index < at ? 'is-done' : '', 'aria-current': index === at ? 'step' : undefined }, index < at ? icon('check') : null, el('span', { text: label }));
  }));
}

export function elapsedLine() {
  // What a question usually takes says nothing of a text.
  const spent = performance.now() - (talk.pending?.started || performance.now()), known = talk.letter ? 0 : usual();
  if (spent < 1000) return [known ? `En général ${seconds(known)} sur ce poste.` : '', words.wait].filter(Boolean).join(' ');
  return `${seconds(spent)}${known ? `, en général ${seconds(known)} sur ce poste` : ''}. ${words.wait}`;
}

/** The search in progress: what cannot wait, facts told by the application, then the first leads, before a word is written. */
export function inquiry(ctx) {
  const list = talk.view?.gestures || [];
  const latest = talk.facts.slice(-6);
  const wait = el('div', { class: 'as-wait' }, el('span', { class: 'as-elapsed', text: elapsedLine() }), button(words.stop, stop, { icon: 'close', attributes: { 'data-focus': 'stop', 'aria-keyshortcuts': 'Alt+S' } }));
  if (talk.letter) return [wait, el('section', { class: 'as-card as-letter', 'aria-label': words.letter.label }, el('p', { class: 'as-muted', text: spaced((talk.facts.at(-1)?.label || '') + '…') }), el('p', { class: 'as-said as-letter-text', text: talk.letter.text })), reflection()];
  return [talk.view?.warning ? notice(talk.view.warning, { tone: 'is-danger', symbol: 'shield' }) : null, stages(), wait, shared(ctx),
    el('div', { class: 'as-columns' },
      list.length ? el('section', { class: 'as-zone is-glpi', 'aria-label': words.drafts },
        el('header', {}, el('h3', {}, icon('ticket'), el('span', { text: words.drafts })), el('p', { text: talk.stage === 3 ? words.writing : words.draftNote })), gestureList(ctx, { drafts: true }), ongoing(ctx)) : null,
      el('div', { class: 'as-doing' }, el('ul', { class: 'as-facts', 'aria-label': words.facts }, ...(latest.length ? latest : [{ label: words.starting }]).map((fact, index, all) =>
        el('li', { class: index === all.length - 1 ? 'is-now' : '' }, icon(index === all.length - 1 ? 'clock' : 'check'), el('span', { text: spaced(fact.label) })))), reflection()))];
}

/** What the model writes for itself before it answers, when the person asked it to think. No ticket proves it: it is shown apart, and it can be folded. */
function reflection() {
  if (!talk.thought) return null;
  // The click is heard before the browser folds: a drawing between the two would open it again.
  const fold = event => { event.currentTarget.parentElement.open ? talk.open.add('no-thought') : talk.open.delete('no-thought'); };
  return el('details', { class: 'as-thought', open: !talk.open.has('no-thought') }, el('summary', { 'data-focus': 'thought', text: words.thought, onClick: fold }),
    el('p', { class: 'as-muted', text: words.thoughtNote }), el('div', { class: 'as-thought-box', tabIndex: 0, role: 'group', 'aria-label': words.thought }, el('p', { class: 'as-thought-text', text: talk.thought })));
}

/** All the work behind an answer: the only place where the engines are named. */
export function workDetail() {
  const work = talk.view?.work || {}, aside = work.aside || [], removed = work.removed || [];
  const block = (title, ...children) => el('section', {}, el('h4', { text: title }), ...children);
  const engines = Object.entries(talk.components || {}).filter(([, item]) => item && item.state !== 'skipped');
  return el('div', { class: 'as-work', id: 'as-work' },
    talk.facts.length ? block(words.facts, el('ol', { class: 'as-trail' }, ...talk.facts.map(fact => el('li', {}, el('span', { text: spaced(fact.label) }), el('small', { text: seconds(fact.at) }))))) : null,
    aside.length ? block(words.work.aside, el('ul', {}, ...aside.map(item => el('li', {}, el('strong', { text: '#' + item.ticket }), ' ' + item.title + ' : ', el('span', { class: 'as-muted', text: words.asideReason[item.reason] || item.reason }))))) : null,
    removed.length ? block(words.work.removed, el('ul', {}, ...removed.map(item => el('li', {}, spaced('« ' + item.text + ' » '), el('span', { class: 'as-muted', text: '(' + item.reason + ')' }))))) : null,
    work.cut ? el('p', { class: 'as-muted', text: words.work.cut }) : null,
    reflection(),
    !aside.length && !removed.length ? el('p', { class: 'as-muted', text: words.work.none }) : null,
    block(words.work.engines, el('ul', {}, el('li', { text: `${words.work.took} : ${seconds(talk.took)}` }),
      ...engines.map(([name, item]) => el('li', {}, el('strong', { text: words.engines[name] || name }), item.detail ? ' : ' + item.detail : '')))));
}
