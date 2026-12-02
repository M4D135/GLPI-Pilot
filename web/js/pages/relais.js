import { el, button, field, select, toolbar, formatDate, showError } from '../ui.js';
import { openLibraryTicket } from '../library-ticket.js';

export async function renderRelais(ctx) {
  const { root, state, api, signal } = ctx;
  const status = await api.call('library.relais.status', {}, { signal });
  if (signal.aborted) return;
  if (!status.installations.length) {
    root.append(el('p', { class: 'notice', text: 'Collectez les tickets d’une installation GLPI pour poser une question à Relais.' }));
    return;
  }
  const installation = select(status.installations.map(url => ({ value: url, label: url })), status.installations[0]);
  const question = el('textarea', { rows: 3, maxLength: 600, required: true,
    placeholder: 'Ex. Comment les tickets précédents ont-ils résolu les coupures VPN ?' });
  const useModel = el('input', { type: 'checkbox', checked: status.installed, disabled: !status.installed });
  const followup = el('input', { type: 'checkbox', disabled: true });
  const progress = el('p', { class: 'help', role: 'status' });
  const history = el('section', { 'aria-label': 'Questions et réponses' });
  let previous = '', generation = 0, pending = null;
  const clear = () => {
    generation++; pending?.abort(); previous = ''; history.replaceChildren();
    followup.checked = false; followup.disabled = true; progress.textContent = '';
  };
  installation.addEventListener('change', clear);
  const changed = api.on('library.changed', clear);
  const dispose = () => { changed(); clear(); };
  signal.addEventListener('abort', dispose, { once: true });
  const ask = async () => {
    if (pending || !question.reportValidity() || !question.value.trim()) return;
    const controller = new AbortController();
    pending = controller;
    const current = ++generation, text = question.value.trim();
    const previousQuestion = followup.checked ? previous : '';
    send.disabled = true; cancel.disabled = false;
    progress.textContent = useModel.checked ? 'Recherche des solutions et lecture par le modèle local…' : 'Recherche dans les solutions confirmées…';
    try {
      const result = await api.call('library.relais.ask', {
        installation: installation.value, question: text, previous: previousQuestion, useModel: useModel.checked
      }, { signal: controller.signal });
      if (current !== generation || signal.aborted) return;
      previous = text; followup.checked = false; followup.disabled = false;
      const article = el('article', { class: 'card' }, el('h3', { text }),
        previousQuestion ? el('p', { class: 'help', text: 'Question précédente prise en compte · ' + previousQuestion }) : null,
        el('p', { class: 'help', text: result.message }));
      if (result.mode === 'model') {
        const source = result.sources.find(s => s.key === result.sourceKey);
        article.append(el('p', { text: result.answer }), el('blockquote', { text: result.quote }),
          el('p', { class: 'help', text: 'Citation vérifiée dans le ticket nº ' + source.ticket.id }));
      }
      for (const source of result.sources) {
        const date = source.readAt ? ' · ' + formatDate(source.readAt) : '';
        article.append(el('details', { open: result.mode !== 'model' },
          el('summary', { text: '#' + source.ticket.id + ' · ' + source.title }),
          el('p', { text: source.excerpt }), el('p', { class: 'help', text: source.section + date }),
          button('Lire la fiche conservée', () => openLibraryTicket({ api, state, signal }, source.key), { icon: 'ticket' })));
      }
      history.prepend(article);
      while (history.children.length > 10) history.lastElementChild.remove();
      question.value = ''; question.focus(); progress.textContent = '';
    } catch (error) {
      if (!controller.signal.aborted && current === generation && !signal.aborted) {
        progress.textContent = ''; showError(form, error);
      }
    } finally {
      if (pending === controller) pending = null;
      send.disabled = false; cancel.disabled = true;
    }
  };
  const send = el('button', { type: 'submit', class: 'button primary', text: 'Poser la question' });
  const cancel = el('button', { type: 'button', class: 'button', text: 'Interrompre', disabled: true,
    onClick: () => { generation++; pending?.abort(); progress.textContent = 'Question interrompue.'; } });
  const form = el('form', { class: 'card', onSubmit: event => { event.preventDefault(); void ask(); } },
    field('Installation GLPI', installation), field('Votre question', question),
    field('Tenir compte de ma question précédente', followup),
    field('Utiliser le modèle local', useModel, status.installed ? status.model + ' · chargé à la demande sur ce poste.'
      : 'Les solutions citées sont disponibles. Pour générer une réponse, extrayez le pack Relais local à côté de GLPI-Pilot.exe puis rouvrez ce panneau.'),
    toolbar(send, cancel, button('Effacer la conversation', clear)), progress);
  root.append(form, history);
  return () => { signal.removeEventListener('abort', dispose); dispose(); };
}
