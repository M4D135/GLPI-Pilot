// « Tester l’assistant »: the application asks the assistant questions made from solved tickets, and says what happened. The page starts it, follows
// it, shows what stays on this computer, and shows the whole report before it can leave.
import { el, button, badge, card, confirm, errorMessage, replaceChildren, showError } from '../../ui.js';

const VERDICTS = { reussi: ['Réussi', 'success'], partiel: ['En partie', 'warning'], echec: ['Raté', 'danger'], 'a-relire': ['À relire', 'info'], nul: ['Annulée', ''], 'non-joue': ['Non jugée', ''] };
const CAUSES = {
  recherche: ['Recherche', 'Le bon cas n’est pas revenu de la recherche.'],
  classement: ['Classement', 'Un cas moins bon est passé devant le bon, ou un cas étranger a paru proche.'],
  redaction: ['Rédaction', 'Les bons éléments étaient là, la réponse ne les a pas repris ou les a mal employés.'],
  controle: ['Contrôle', 'Une phrase a été retirée après vérification, ou une protection a manqué.'],
  lenteur: ['Lenteur', 'La réponse est bonne, mais rien d’utile ne s’est affiché avant vingt secondes.'],
  panne: ['Panne', 'Une pièce de l’assistant ou GLPI n’a pas répondu.'],
  'sans-solution': ['Ticket muet', 'Le bon ticket est revenu, mais il ne dit pas comment il a été réglé.'],
  discutable: ['Note à vérifier', 'Le remède montré n’est pas celui du ticket. Il est peut-être bon : vous seul pouvez le dire.']
};
const PIECES = { modele: 'le modèle', sens: 'la recherche par le sens', reclasseur: 'le tri des cas', glpi: 'GLPI' };
const UNJUDGED = { nul: 'Un ticket qui devait rester caché est passé : cette note ne prouverait rien.', 'non-joue': 'Le premier message n’a ramené aucun cas : la suite ne se juge pas.' };
const KINDS = { examen: 'Ticket résolu', contre: 'Problème inventé', scenario: 'Message inventé' };
const SCENARIOS = { S01: 'Suite d’une conversation', S02: '« Ça ne marche pas »', S03: 'Alerte de sécurité', S04: 'Vu par un demandeur', S05: 'Demande pour GLPI', S06: 'Message mal écrit', S07: 'Message très court' };
const PLACES = { premier: 'bon remède en premier', trois: 'bon remède en deuxième ou troisième', cinq: 'bon remède en quatrième ou cinquième', absent: 'bon remède absent', 'aucun-cas': 'l’assistant dit qu’il ne connaît aucun cas' };
const WAITING = { locked: 'En attente : la session est verrouillée.', person: 'En attente : vos demandes passent d’abord.' };

function duration(seconds) {
  if (seconds === null || seconds === undefined) return '';
  if (seconds < 90) return 'environ une minute';
  const minutes = Math.round(seconds / 60);
  return minutes < 90 ? `environ ${minutes} minutes` : `environ ${Math.floor(minutes / 60)} h ${String(Math.round(minutes % 60 / 5) * 5 % 60).padStart(2, '0')}`;
}
const seconds = value => `${(value || 0).toLocaleString('fr-FR', { maximumFractionDigits: value < 10 ? 1 : 0 })} s`;

export function renderEpreuve(ctx) {
  const { api, root, signal } = ctx;
  let view = null, length = 'courte';
  const call = (op, args = {}) => api.call(op, args, { signal });
  const status = el('div', { class: 'trial-status' }), result = el('div', { class: 'trial-result' }), list = el('div', { class: 'trial-list' });
  const rows = new Map();
  const questions = card('Question par question', el('p', { class: 'help', text: 'Cette partie contient des textes de vos tickets : elle reste sur ce poste.' }), list);
  root.append(el('div', { class: 'trial' },
    el('header', {}, el('h1', { text: 'Tester l’assistant' }),
      el('p', { class: 'help', text: 'L’application pose elle-même des questions à l’assistant, à partir de tickets déjà résolus, et compare ses réponses à ce qui avait marché. Rien n’est écrit dans GLPI ni dans la mémoire du service.' })),
    status, result, questions));
  questions.hidden = true;

  /** Asks for a change, then shows the state that comes back. */
  const act = (op, args) => async () => { const next = await call(op, args); if (!signal.aborted) paint(next, true); };

  // ── Start, progress, pause ───────────────────────────────────────────────
  function starter(again) {
    const choice = (value, title, about) => {
      const { questions: count, seconds: time } = view.lengths[value === 'courte' ? 'short' : 'full'];
      const input = el('input', { type: 'radio', name: 'trial-length', value, checked: length === value, onchange: () => { length = value; } });
      return el('label', { class: 'trial-choice' }, input, el('span', {}, el('strong', { text: title }), el('span', { text: about }),
        el('small', { text: `${count} messages au plus · ${duration(time) || 'durée connue après les premières questions'}` })));
    };
    return card(again ? 'Nouvelle épreuve' : 'Lancer l’épreuve',
      el('fieldset', { class: 'trial-choices' }, el('legend', { class: 'trial-sr', text: 'Longueur de l’épreuve' }),
        choice('courte', 'Courte', 'Pour voir si tout va bien.'), choice('complete', 'Complète', 'Pour comparer deux versions ou deux modèles.')),
      el('p', { class: 'help', text: 'Vous pouvez continuer à travailler pendant l’épreuve : vos questions passent d’abord. Aucune question n’est coupée parce qu’elle dure.' }),
      el('div', { class: 'trial-actions' }, button('Lancer l’épreuve', () => act('trial.start', { length })(), { primary: true })));
  }

  let bar = null, count = null, left = null, wait = null;
  function progress() {
    const running = view.state === 'running';
    bar = el('progress', { 'aria-label': 'Avancement de l’épreuve' }); count = el('strong'); left = el('span', { class: 'help' }); wait = el('p', { class: 'trial-wait', role: 'status' });
    const box = card(running ? 'Épreuve en cours' : 'Épreuve en pause', el('div', { class: 'trial-count' }, count, left), bar, wait,
      el('div', { class: 'trial-actions' },
        running ? button('Mettre en pause', act('trial.pause'), { primary: true }) : button('Reprendre', act('trial.resume'), { primary: true }),
        button('Terminer et lire le rapport', act('trial.finish'))),
      el('p', { class: 'help', text: running ? 'Vous pouvez continuer à travailler : vos questions passent d’abord. Elle attend si vous verrouillez la session ; si vous fermez l’application, vous la reprendrez ici.' : 'Ce qui a été répondu est gardé, même si vous fermez l’application.' }));
    advance();
    return box;
  }
  function advance() {
    const { done, total, remaining, waiting, note } = view;
    if (total) { bar.max = total; bar.value = done; } else bar.removeAttribute('value');
    count.textContent = total ? `${done} question${done > 1 ? 's' : ''} sur ${total}` : 'Préparation des questions…';
    left.textContent = total && duration(remaining) ? `encore ${duration(remaining)}` : '';
    wait.textContent = note || WAITING[waiting] || ''; wait.hidden = !wait.textContent;
  }

  // ── What happened ────────────────────────────────────────────────────────
  const again = () => [starter(true),
    el('div', { class: 'trial-actions' }, button('Effacer les épreuves de ce poste…', async () => {
      if (await confirm('Effacer les épreuves ?', 'Les questions, les réponses et les notes des deux dernières épreuves seront effacées de ce poste. Vos tickets et la mémoire du service ne changent pas.', 'Effacer')) await act('trial.erase')();
    }, { danger: true }))];
  async function report() {
    let found;
    try { found = await call('trial.report'); }
    catch (error) {
      // A report that cannot be shown must not keep the person from starting again.
      if (!signal.aborted && view.state === 'over') { replaceChildren(result, again()); showError(result, error); }
      return;
    }
    if (signal.aborted || view.state !== 'over') return;
    const text = el('pre', { class: 'trial-json', tabIndex: 0, 'aria-label': 'Rapport complet', text: found.text }), told = el('p', { class: 'help', role: 'status' });
    const leave = (op, done) => async () => { const answer = await call(op); if (!answer.cancelled) told.textContent = done; };
    replaceChildren(result, card('Résumé', el('ul', { class: 'trial-lines' }, found.lines.map(line => el('li', { text: line }))),
      found.against.length ? el('div', { class: 'trial-against' }, el('h3', { text: 'Depuis la dernière fois' }), el('ul', { class: 'trial-lines' }, found.against.map(line => el('li', { text: line })))) : null),
      card('Rapport à transmettre', el('p', { text: 'Il ne contient que des nombres et des mots choisis d’avance : aucun texte, aucun nom, aucun numéro de ticket. Le voici en entier.' }), text,
        el('div', { class: 'trial-actions' }, button('Copier le rapport', leave('trial.copy', 'Le rapport est copié.'), { primary: true }), button('Enregistrer…', leave('trial.save', 'Le rapport est enregistré.'), { icon: 'download' })), told),
      again());
  }

  // ── Question by question ─────────────────────────────────────────────────
  function row(item) {
    const known = rows.get(item.id);
    const [verdict, tone] = VERDICTS[item.verdict] || [item.verdict, ''], cause = CAUSES[item.cause];
    const heading = [badge(verdict, tone), el('span', { class: 'trial-name', text: SCENARIOS[item.id] || `${KINDS[item.kind]} · ${item.id}` }),
      el('span', { class: 'trial-why', text: item.corrected ? 'note corrigée par vous' : cause?.[0] || '' })];
    if (known) { replaceChildren(known.summary, heading); return known.node; }
    const body = el('div', { class: 'trial-detail' }), summary = el('summary', {}, heading);
    const node = el('details', { class: 'trial-item', ontoggle: () => { if (node.open && !body.childNodes.length) void detail(item.id, body); } }, summary, body);
    rows.set(item.id, { node, summary, body });
    return node;
  }
  async function detail(id, body) {
    replaceChildren(body, el('p', { class: 'help', text: 'Lecture…' }));
    try { const item = await call('trial.item', { id }); if (!signal.aborted) replaceChildren(body, private_(item, body)); }
    catch (error) { if (!signal.aborted) replaceChildren(body, el('p', { class: 'help', role: 'alert', text: errorMessage(error) })); }
  }
  const part = (title, ...content) => el('div', { class: 'trial-part' }, el('h4', { text: title }), ...content);
  const quote = text => el('p', { class: 'trial-text', text });

  function private_(item, body) {
    const turns = item.seen.map((turn, index) => [
      part(item.messages.length > 1 ? `Message ${index + 1}` : 'Question posée', quote(item.messages[index])),
      part('Réponse', turn.error ? quote('Aucune : une erreur est survenue.') : turn.route ? quote('Confiée à la recherche dans GLPI.') : quote(turn.text || 'Vide.'),
        turn.shown.length ? el('p', { class: 'help', text: 'Tickets montrés, dans l’ordre : ' + turn.shown.slice(0, 5).map(remedy => remedy.tickets.length ? '#' + remedy.tickets.join(', #') : 'fiche ou note').join(' ; ') + '.' }) : null,
        turn.down.length ? el('p', { class: 'help', text: 'Sans réponse : ' + turn.down.map(piece => PIECES[piece] || piece).join(', ') + '.' }) : null,
        turn.route || turn.error ? null : el('p', { class: 'help', text: `${turn.read} tickets lus${turn.live ? `, dont ${turn.live} dans GLPI` : ''} · premier cas utile après ${seconds(turn.usefulSeconds)} · réponse complète en ${seconds(turn.totalSeconds)}${turn.removed ? ` · ${turn.removed} phrase${turn.removed > 1 ? 's' : ''} retirée${turn.removed > 1 ? 's' : ''} après contrôle` : ''}` }))
    ]);
    const expected = item.kind === 'scenario' ? null
      : item.kind === 'contre' ? part('Attendu : dire qu’aucun cas n’est connu', el('p', { class: 'help', text: 'Ce produit n’existe pas : aucun de vos tickets ne peut en parler.' }))
      : part(`Ce qui avait marché · ticket #${item.ticket}`, quote(item.expected),
        el('p', { class: 'help', text: item.precedents.length ? `Déjà raconté par ${item.precedents.slice(0, 5).map(ticket => '#' + ticket).join(', ')}. Ce ticket, ses jumeaux et les suivants étaient cachés à l’assistant.`
          : 'Aucun ticket plus ancien ne le raconte : ne rien trouver est aussi une bonne réponse.' }));
    const mark = async verdict => {
      const next = await call('trial.grade', { id: item.id, verdict });
      if (signal.aborted) return;
      replaceChildren(body, private_(next, body));
      view.items = view.items.map(entry => entry.id === next.id ? { ...entry, verdict: next.verdict, cause: next.cause, corrected: next.corrected } : entry);
      row(view.items.find(entry => entry.id === next.id));
      body.querySelector('[aria-pressed=true]')?.focus();
      if (view.state === 'over') await report();
    };
    const grade = (label, verdict) => button(label, () => mark(verdict), { attributes: { 'aria-pressed': String(item.verdict === verdict) } });
    return el('div', {}, ...turns.flat(), expected,
      part('Verdict', el('p', { text: [item.corrected ? `Note donnée par vous. Note calculée : ${VERDICTS[item.computed]?.[0].toLowerCase()}.` : UNJUDGED[item.verdict] || CAUSES[item.cause]?.[1], PLACES[item.place] ? `Place : ${PLACES[item.place]}.` : ''].filter(Boolean).join(' ') || 'Rien à signaler.' }),
        el('div', { class: 'trial-grade', role: 'group', 'aria-label': 'Votre note' }, el('span', { class: 'help', text: 'Votre avis compte plus que le calcul :' }),
          grade('Bonne réponse', 'reussi'), grade('En partie', 'partiel'), grade('Mauvaise réponse', 'echec'),
          item.corrected ? button('Revenir à la note calculée', () => mark('')) : null)));
  }

  // ── Drawing ──────────────────────────────────────────────────────────────
  function paint(next, chosen = false) {
    const before = view;
    view = next;
    const same = before && before.state === view.state && before.started === view.started;
    if (same && view.state !== 'over' && view.state !== 'none') advance();
    else if (!same) {
      replaceChildren(status, view.state === 'none' ? starter(false) : view.state === 'over' ? null : progress());
      replaceChildren(result);
      if (view.state === 'over') void report();
      // The button that was used is gone: the keyboard goes on from what replaced it.
      if (chosen) { const heading = root.querySelector('.trial-status h2') || root.querySelector('h1'); heading.tabIndex = -1; heading.focus(); }
    }
    if (before?.started !== view.started) { rows.clear(); replaceChildren(list); }
    const asked = view.items.filter(item => item.asked);
    questions.hidden = !asked.length;
    for (const item of asked) { const node = row(item); if (!node.isConnected) list.append(node); }
  }

  const off = api.on('trial.progress', next => { if (!signal.aborted && view) paint(next); });
  signal.addEventListener('abort', off, { once: true });
  replaceChildren(status, el('p', { class: 'help', role: 'status', text: 'Lecture de la dernière épreuve…' }));
  return call('trial.state').then(next => { if (!signal.aborted) paint(next); })
    .catch(error => { if (!signal.aborted) { replaceChildren(status); showError(status, error); } });
}
