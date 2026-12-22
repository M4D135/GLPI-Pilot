import { el, button, icon } from '../../ui.js';
import { words, seconds, spaced } from './mots.js';
import { talk, stop, usual } from './question.js';
import { gestureList } from './reponse.js';

/** The four steps. One that the application did not take never lights up. */
function stages() {
  return el('ol', { class: 'as-stages', 'aria-label': words.stageList }, ...words.stages.map((label, index) => {
    const at = talk.stage || 0;
    return el('li', { class: index < at ? 'is-done' : '', 'aria-current': index === at ? 'step' : undefined }, index < at ? icon('check') : null, el('span', { text: label }));
  }));
}

export function elapsedLine() {
  const spent = performance.now() - (talk.pending?.started || performance.now()), known = usual();
  if (spent < 1000) return [known ? `En général ${seconds(known)} sur ce poste.` : '', words.wait].filter(Boolean).join(' ');
  return `${seconds(spent)}${known ? `, en général ${seconds(known)} sur ce poste` : ''}. ${words.wait}`;
}

/** The search in progress: facts told by the application, then the first leads, before a word is written. */
export function inquiry(ctx) {
  const list = talk.view?.gestures || [];
  const latest = talk.facts.slice(-6);
  return [stages(),
    el('div', { class: 'as-wait' }, el('span', { class: 'as-elapsed', text: elapsedLine() }), button(words.stop, stop, { icon: 'close', attributes: { 'data-focus': 'stop', 'aria-keyshortcuts': 'Alt+S' } })),
    el('div', { class: 'as-columns' },
      list.length ? el('section', { class: 'as-zone is-glpi', 'aria-label': words.drafts },
        el('header', {}, el('h3', {}, icon('ticket'), el('span', { text: words.drafts })), el('p', { text: talk.stage === 3 ? words.writing : words.draftNote })), gestureList(ctx, { drafts: true })) : null,
      el('ul', { class: 'as-facts', 'aria-label': words.facts }, ...(latest.length ? latest : [{ label: words.starting }]).map((fact, index, all) =>
        el('li', { class: index === all.length - 1 ? 'is-now' : '' }, icon(index === all.length - 1 ? 'clock' : 'check'), el('span', { text: spaced(fact.label) })))))];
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
    !aside.length && !removed.length ? el('p', { class: 'as-muted', text: words.work.none }) : null,
    block(words.work.engines, el('ul', {}, el('li', { text: `${words.work.took} : ${seconds(talk.took)}` }),
      ...engines.map(([name, item]) => el('li', {}, el('strong', { text: words.engines[name] || name }), item.detail ? ' : ' + item.detail : '')))));
}
