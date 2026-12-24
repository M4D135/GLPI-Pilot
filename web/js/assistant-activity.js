import { icon } from './ui.js';

/** What the Assistant button of the top bar says while its page is left. <code>from</code> is the page that has the news: the button leads there. */
export function showActivity(state = 'idle', from = 'assistant') {
  const label = document.querySelector('[data-relais-activity]');
  const trigger = label?.closest('.assistant-trigger');
  if (!trigger || trigger.dataset.activity === state && trigger.dataset.from === from) return;
  // A page at rest does not hide what the other one is doing.
  if (state === 'idle' && trigger.dataset.from && trigger.dataset.from !== from) return;
  const [text, symbol] = {
    idle: ['', 'spark'], working: ['Recherche en cours', 'clock'],
    ready: ['Réponse prête', 'check'], review: ['À vérifier', 'bell']
  }[state];
  trigger.dataset.activity = state;
  trigger.dataset.from = state === 'idle' ? '' : from;
  trigger.dataset.hint = text ? 'Assistant · ' + text : 'Ouvrir l’assistant';
  trigger.querySelector('.assistant-trigger-mark').replaceChildren(icon(symbol));
  label.textContent = text;
}
