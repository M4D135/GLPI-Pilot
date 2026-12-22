import { el, icon, field, select } from '../ui.js';
import { memoryFields, memoryLine, forget, longDate, plural } from '../assistant-memory.js';
import { openKbzaMemory } from './assistant-kbza.js';

/** The memory inside the conversation: the cards of « retiens », « oublie », the sentences above an answer, and the buttons under it.
 * <code>env</code> is the page shown now; <code>control</code> is the button of the thread that keeps its errors beside it. */
export function relaisMemory({ env, control }) {
  const settings = () => env.user || !env.navigate ? null : el('button', { type: 'button', class: 'assistant-link', text: 'Voir la mémoire',
    onClick: () => env.navigate('settings', { section: 'assistant', setting: 'assistant-memory' }) });
  const status = () => el('p', { class: 'assistant-action-status', role: 'status' });
  const counted = count => count ? plural(count, 'élément oublié.', 'éléments oubliés.') : 'Rien n’était retenu.';

  // ----- Cards -----
  /** The reply to a message that speaks to the memory. <code>place</code> is where it was said; <code>ask</code> asks it as a question. */
  function reply(result, place, ask) {
    const card = result.memoryCard || {}, message = el('p', { class: 'assistant-answer', text: result.message });
    const shown = card.action === 'keep' ? keepCard(card, place) : card.action === 'clear' ? clearCard()
      : card.action === 'list' || card.action === 'forget' ? listCard(card) : null;
    return [message, shown, card.elsewhere ? el('p', { class: 'assistant-meta' }, el('span', { text: card.elsewhere }), settings()) : null,
      el('div', { class: 'assistant-row' }, control('Poser la question telle quelle', ask, { attributes: { class: 'assistant-link' } }))].filter(Boolean);
  }
  // A sentence that was forgotten is only kept again when its own click asks for it.
  function keeping(save, done, label = 'Retenir') {
    const box = el('div', { class: 'assistant-memory-again' }, control(label, () => run(false), { primary: true }));
    async function run(again) {
      const saved = await save(again ? { again: true } : {});
      if (!saved.forgotten) { done(saved); return; }
      const told = el('span', { role: 'status', tabIndex: -1, text: saved.message });
      box.replaceChildren(told, control('Retenir de nouveau', () => run(true), { primary: true }));
      told.focus();
    }
    return box;
  }
  function keepCard(card, place) {
    const fields = memoryFields(card), note = focusable(status());
    const box = el('section', { class: 'assistant-action', 'aria-label': 'À retenir' }, el('h4', { text: 'À retenir' }), fields.element,
      el('p', { class: 'assistant-meta', text: 'Gardé sur ce poste seulement, chiffré par le compte Windows de la session.' }));
    const row = el('div', { class: 'assistant-row' },
      keeping(again => env.api.call('relais.memory.save', { ...place, token: card.token, ...fields.value(), ...again, confirmed: true }),
        saved => done(saved.known ? 'C’était déjà retenu.' : 'Retenu.')),
      control('Ne pas retenir', async () => { await env.api.call('relais.memory.dismiss', { token: card.token }); done('Non retenu.', false); }));
    function done(text, link = true) {
      fields.element.remove(); row.remove(); note.textContent = text;
      if (link) note.append(' ', settings() || '');
      note.focus();
    }
    box.append(row, note);
    return box;
  }
  function listCard(card) {
    const items = card.items || [];
    if (!items.length) return null;
    const note = status();
    return el('section', { class: 'assistant-action', 'aria-label': card.action === 'forget' ? 'À oublier' : 'Souvenirs' },
      el('ul', { class: 'assistant-memory-list' }, ...items.map(item => {
        const row = el('li', {}, memoryLine(item), el('p', { class: 'assistant-meta', text: 'Retenu le ' + longDate(item.date) + (item.source ? ' · ' + item.source : '') }),
          el('div', { class: 'assistant-row' }, control('Oublier…', async () => {
            const count = await forget(env.api, [item.id]);
            if (count === null) return;
            row.remove(); note.textContent = counted(count); note.focus();
          }, { attributes: { 'aria-label': 'Oublier : ' + item.text } })));
        return row;
      })),
      card.total > items.length ? el('p', { class: 'assistant-meta', text: 'Et ' + plural(card.total - items.length, 'autre souvenir.', 'autres souvenirs.') }) : null,
      card.action === 'list' ? el('div', { class: 'assistant-row' }, settings()) : null, focusable(note));
  }
  function clearCard() {
    const note = focusable(status());
    const row = el('div', { class: 'assistant-row' }, control('Tout effacer…', async () => {
      const count = await forget(env.api);
      if (count === null) return;
      row.remove(); note.textContent = counted(count); note.focus();
    }));
    return el('section', { class: 'assistant-action', 'aria-label': 'Tout effacer' }, row, note);
  }
  // A button that leaves hands the keyboard to what replaces it.
  function focusable(node) { node.tabIndex = -1; return node; }

  // ----- Above an answer -----
  /** What was kept that concerns the question, and that a solution was left out of the search. */
  function notes(kept, exclude) {
    if (!kept?.length) return null;
    const groups = new Map();
    for (const item of kept) {
      const key = item.thread || item.id;
      if (!groups.has(key)) groups.set(key, el('section', { class: 'assistant-recall-group' }));
      const row = groups.get(key);
      const line = el('p', {}, icon('log'), el('span', {}, el('strong', { text: (item.kind === 'kbza' ? 'Souvenir KBZA du ' : item.kind === 'correction' ? 'Correction retenue le ' : item.kind === 'solution' ? 'Retour noté le ' : 'Consigne retenue le ')
        + longDate(item.date) + ' · ' }), el('span', { class: 'assistant-document-text', text: item.text }), ' ', item.kind === 'kbza' ? null : env.user ? control('Oublier…', async () => { if (await forget(env.api, [item.id]) !== null) line.remove(); },
        { attributes: { class: 'assistant-link', 'aria-label': 'Oublier : ' + item.text } }) : settings()));
      if (item.match) line.append(el('small', { text: ' · ' + item.match }));
      if (!env.user && item.kind === 'correction' && item.match && item.id) line.append(' ', control('Oublier…', async () => { if (await forget(env.api, [item.id]) !== null) line.remove(); },
        { attributes: { class: 'assistant-link', 'aria-label': 'Oublier : ' + item.text } }));
      if (exclude && item.id && item.kind !== 'solution') line.append(' ', control('Écarter pour cette question', () => exclude(item.id), { attributes: { class: 'assistant-link' } }));
      row.append(line);
    }
    return el('aside', { class: 'assistant-memory-notes', 'aria-label': 'Mémoire' }, ...groups.values());
  }

  // ----- Under an answer -----
  /** « Ça a marché », « Ça n’a pas marché » and « Retenir », for the sources an answer shows. */
  const Passed = 'Cette réponse ne peut plus être corrigée : elle n’est plus la dernière, ou la conversation a expiré. Posez de nouveau la question.';
  function row({ sources, question, answer, place, revise, current }) {
    const box = el('div', { class: 'assistant-memory' }), panel = el('div', { class: 'assistant-memory-panel' }), note = focusable(status());
    const close = () => { panel.replaceChildren(); };
    const named = source => ({ key: source.key, chunkKey: source.chunkKey || '' });
    const solutions = sources.filter(source => source.solution);
    const picker = list => select(list.map((source, index) => ({ value: String(index), label: source.label })), '0');
    async function feedback(works, source) {
      const saved = await env.api.call('relais.memory.feedback', { ...place, ...named(source), works, question, confirmed: true });
      close();
      note.replaceChildren((saved.known ? 'Déjà noté : ' : 'Noté : ') + source.label + (works ? ' a marché pour cette question. ' : ' n’a pas marché pour cette question. '),
        control('Retirer…', async () => { const count = await forget(env.api, [saved.item.id]); if (count !== null) { note.replaceChildren('Retour retiré.'); note.focus(); } }, { attributes: { class: 'assistant-link' } }));
      note.focus();
    }
    function ask(works) {
      if (solutions.length === 1) return feedback(works, solutions[0]);
      const choice = picker(solutions);
      panel.replaceChildren(field(works ? 'Quelle source a marché ?' : 'Quelle source n’a pas marché ?', choice),
        el('div', { class: 'assistant-row' }, control('Noter', () => feedback(works, solutions[Number(choice.value)]), { primary: true }), control('Annuler', close)));
      choice.focus();
    }
    function keep() {
      const fields = memoryFields(), linked = [{ label: 'Aucune source', key: '' }, ...sources.filter(source => source.linkable)];
      const about = select(linked.map((source, index) => ({ value: String(index), label: source.label })), linked.length > 1 ? '1' : '0');
      panel.replaceChildren(fields.element,
        linked.length > 1 ? field('À propos de', about, env.user ? '' : 'Lié à un ticket, le souvenir n’est rappelé que si ce ticket reste visible. Réglages › Assistant › Mémoire le montre toujours.') : '',
        el('div', { class: 'assistant-row' }, keeping(again => env.api.call('relais.memory.save',
          { ...place, ...fields.value(), ...named(linked[Number(about.value)]), answer, cited: sources.map(item => item.key), ...again, confirmed: true }),
        saved => { close(); note.replaceChildren(saved.known ? 'C’était déjà retenu. ' : 'Retenu. ', settings() || ''); note.focus(); }), control('Annuler', close)));
      fields.focus();
    }
    function correct(text = '') {
      if (!current()) return false;
      const kinds = select([
        { value: '', label: 'Choisir si utile' }, { value: 'source', label: 'Mauvais ticket ou mauvaise source' },
        { value: 'contexte', label: 'Mauvais contexte ou mauvais filtre' }, { value: 'procedure', label: 'Mauvaise procédure' },
        { value: 'essai', label: 'Déjà essayé sans succès' }], '');
      const fields = memoryFields({ kind: 'correction', text }, { fixed: true });
      const context = el('input', { type: 'text', maxLength: 180, placeholder: 'Ex. VPN connecté sans accès aux ressources' });
      const sourcesToLink = [{ key: '', label: 'Aucun lien' }, ...sources.filter(source => source.key && source.linkable)];
      const link = picker(sourcesToLink);
      const detail = focusable(status());
      function validation(forMemory) {
        if (!current()) throw new Error(Passed);
        const value = fields.value().text, scope = context.value.trim();
        if (forMemory && (!value || !scope)) throw new Error('Indiquez la correction et le contexte dans lequel elle doit être réutilisée.');
        return { value, scope };
      }
      const retryWith = (value, scope) => {
        if (!revise(value, scope, kinds.value)) throw new Error('La recherche n’a pas pu être relancée.');
        close();
      };
      panel.replaceChildren(el('section', { class: 'assistant-action', 'aria-label': 'Corriger cette réponse' },
        el('h4', { text: 'Qu’est-ce qui ne va pas ?' }), field('Motif', kinds),
        fields.element, field('Contexte à reconnaître la prochaine fois', context,
          'À remplir pour retenir la correction. Décrivez le symptôme, sans numéro de ticket ni donnée personnelle.'),
        sourcesToLink.length > 1 ? field('Lier la correction à une source', link, 'Facultatif. Le lien ne bloque pas ce ticket dans les autres recherches.') : null,
        el('p', { class: 'assistant-meta', text: 'La correction ne sera enregistrée que si vous cliquez sur Retenir et relancer.' }),
        el('div', { class: 'assistant-row' },
          keeping(async again => {
            const { value, scope } = validation(true);
            return env.api.call('relais.memory.save', {
              ...place, kind: 'correction', text: value, context: scope, answer, cited: sources.map(source => source.key),
              ...(link.value !== '0' ? named(sourcesToLink[Number(link.value)]) : {}),
              ...again, confirmed: true
            });
          }, () => {
            const value = fields.value().text, scope = context.value.trim();
            if (current() && revise(value, scope, kinds.value)) {
              close(); note.textContent = 'Correction retenue et recherche relancée.';
            } else {
              detail.textContent = 'Correction retenue. La recherche n’a pas été relancée.';
            }
          }, 'Retenir et relancer'),
          control('Relancer sans retenir', () => { const { value, scope } = validation(false); retryWith(value, scope); }),
          control('Annuler', close)), detail));
      if (text) context.focus(); else kinds.focus();
      return true;
    }
    const chip = (label, run) => control(label, run, { attributes: { class: 'assistant-chip' } });
    box.append(el('div', { class: 'assistant-memory-row', role: 'group', 'aria-label': 'Mémoire' },
      solutions.length ? chip('Ça a marché', () => ask(true)) : null, solutions.length ? chip('Ça n’a pas marché', () => ask(false)) : null, chip('Retenir…', keep)),
      el('div', { class: 'assistant-row' }, chip('Corriger cette réponse…', () => { if (!correct()) throw new Error(Passed); })), panel, note);
    return { box, correct };
  }
  function learning(report, place = {}) {
    if (!report) return null;
    if (report.state === 'saving' && kept?.turn === report.turn) report = kept.learning;
    const node = el('aside', { class: 'assistant-memory-learning', 'aria-label': 'Apprentissage de cet échange' },
      el('p', { class: 'assistant-meta', text: report.message || (report.state === 'stored' ? 'Échange conservé dans KBZA.' : 'Cet échange n’a pas été conservé.') }),
      report.state === 'stored' ? el('p', { class: 'assistant-meta', text: plural(report.events || 0, 'nouveau message', 'nouveaux messages') + ' · '
        + plural(report.proposals || 0, 'proposition à vérifier', 'propositions à vérifier') + (report.projection === 'pending' ? ' · Préparation BGE en arrière-plan.' : '') }) : null,
      control('Voir la mémoire KBZA', () => openKbzaMemory({ api: env.api, place }), { attributes: { class: 'assistant-link' } }));
    if (report.state === 'saving') saving.set(report.turn, { node, place });
    return node;
  }
  // The exchange is kept after its answer: the receipt may come before or after the footer is drawn.
  let kept = null;
  const saving = new Map();
  function stored(event) {
    kept = event;
    const waiting = saving.get(event?.turn);
    saving.delete(event?.turn);
    waiting?.node.replaceWith(learning(event.learning, waiting.place));
  }
  return { reply, notes, row, learning, stored };
}
