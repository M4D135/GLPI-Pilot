import { el, formatDate } from '../ui.js';

// Keep the original fragment beside its classification. The normalised form is used only
// to decide which heading is appropriate, never as the quotation.
const plain = text => String(text || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
const sentences = text => String(text || '').split(/\n+|(?<=[.!?;])\s+|\s+·\s+/).map(line => line.trim()).filter(Boolean);
const tokens = text => [...new Set(plain(text).split(' ').filter(x => x.length >= 3 &&
  !/^(?:les|des|pour|une|avec|dans|qui|que|est|comment|probleme|incident|bonjour|pas|sur|tickets?|depuis|plus|panne|solution|merci|quel|quelle|chercher|faire|cherche|mes|mon|cela|cette|sous|sans|avez|cela|voir)$/.test(x)))];
const symptom = /\b(?:erreur|echec|bloqu\w*|impossible|panne|plant\w*|crash\w*|deconnex\w*|instabl\w*|perte|refus\w*|ralenti\w*|lent\w*|fig\w*|inaccessible|indisponible|coupe|decroch\w*|ne \w+(?: \w+)? (?:pas|plus)|ecran noir|bourrage|0x[0-9a-f]{4,})\b/;
const proposal = /\b(?:recommand\w*|conseill\w*|propos\w*|preconis\w*|devrait|doit|pourrait|si|hypothese|probable|peut etre|semble|para[iî]t|probablement|eventuellement|suppos\w*|possible|suspect\w*|on pense|je pense|a confirmer|a tester|a faire|a verifier|a prevoir|a effectuer|a envisager|necessaire|faudrait|prevu\w*|envisag\w*|planifi\w*|eventuel\w*|souhait\w*|non effectue\w*|pas ete|pas encore|pas realise\w*|reste a|il faut|demande de)\b/;
const action = /\b(?:(?:re)?demarre|(?:re)?installe|remplace|repare|configure|corrige|rectifie|reinitialise|modifie|supprime|purge|vide|reactive|active|desactive|relance|mis a jour|mise a jour effectuee|debranche|rebranche|reconnecte|recree|retabli|change|applique|nettoye|deploye|ajoute|teste|verifie|realise|effectue|execute|ouvert|ferme|branche|essaye|tente)(?:e|s|es)?\b/;
// Do not label an instruction (« Active le service »), a state (« carte active »)
// or a future action as an intervention already made.
const executed = line => {
  const cleaned = plain(line);
  if (!explicit(line) || !action.test(cleaned) || /\b(?:ne pas|sans avoir|non|aucun|pas encore|ne \w+ pas|ne \w+ plus|sera|seront|serait|demain|avant de|pourrait)\b/.test(cleaned)) return false;
  return (line.match(/[\p{L}]+/gu) || []).some(word => /é(?:e|s|es)?$/iu.test(word) && action.test(plain(word))) ||
    /\b(?:mis à jour|ouvert(?:e|s|es)?|rétabli(?:e|s|es)?)(?=$|[^\p{L}])/iu.test(line) ||
    /\b(?:ai|avons|a ete|ont ete|a bien|technicien a|intervenant a|effectuee?|executee?|realisee?|terminee?|fait)\b/.test(cleaned);
};
const attempted = /\b(?:tentative|essai|teste\w*|sans succes|sans effet|echec|aucune amelioration|n a rien change|persiste)\b/;
const outcome = /\b(?:incident resolu|probleme resolu|ne fonctionne (?:toujours )?pas|test(?:s)? (?:ok|concluant\w*|valide\w*|reussi\w*)|aucune amelioration|retabli\w*|(?:fonctionne|marche|operationnel\w*) (?:a nouveau|de nouveau|maintenant|correctement)|echec confirme|toujours en panne|persiste|sans succes|sans effet|retour a la normale|acces restaure|confirme que|service operationnel|probleme (?:non resolu|corrige)|connexion reussie|incident clos apres test)\b/;
const sensitive = /\b(?:mot de passe|password|jeton|token|secret|cle privee|note privee|note personnelle|suivi prive|confidentiel)\b/;
const datePattern = /\b(?:\d{4}[-/]\d\d[-/]\d\d|\d{1,2}[-/.]\d{1,2}[-/.]\d{4}|\d{1,2}(?:er)? (?:janvier|f[ée]vrier|mars|avril|mai|juin|juillet|ao[uû]t|septembre|octobre|novembre|d[ée]cembre) \d{4})\b/i;
const explicit = line => !proposal.test(plain(line)) && !line.includes('?');

// Use the host's decision for both live and cached excerpts. A ticket's status,
// the name of the section and any words in the excerpt cannot establish a fix.
export function isRemedy(source) {
  return source?.verifiedSolution === true && !source.administrativeClosure && !source.context?.reserve &&
    !['Clôture administrative', 'Liste'].includes(source.context?.event || source.section);
}

export function writtenSource(text) {
  const value = plain(text);
  const documents = /\b(?:(?:documents?|docs?|guides?|manuels?|pdf|archives?) (?:seuls?|uniquement|seulement|exclusivement)|(?:uniquement|seulement|exclusivement|limite toi|restreins toi|ne cherche que|ne consulte que|en te limitant) (?:dans |selon |sur |a |aux? |d apres )?(?:les? |la |mes |mon |ce |ces |nos |notre |des )?(?:documents?|docs?|guides?|manuels?|pdf|archives?)|(?:sans (?:interroger |consulter |utiliser |chercher dans )?|ne (?:cherche|consulte|interroge|utilise|lis|regarde) pas (?:dans )?|ignore |evite )(?:les |des |le )?(?:glpi|tickets?)(?! (?:cree|ouvert|existant)))\b/.test(value);
  const tickets = /\b(?:(?:tickets?|glpi) (?:seuls?|uniquement|seulement|exclusivement)|(?:uniquement|seulement|exclusivement|limite toi) (?:dans |sur |aux? )?(?:les |ces |mes )?(?:glpi|tickets?)|sans (?:les )?(?:documents?|guides?|pdf))\b/.test(value);
  return documents && tickets ? 'conflict' : documents ? 'documents' : tickets ? 'tickets' : '';
}

export function whyNearby(question, text) {
  const wanted = tokens(question), actual = tokens(text), shared = wanted.filter(w => actual.includes(w));
  const reported = plain(question).match(new RegExp(symptom.source, 'g')) || [];
  const commonSymptoms = reported.filter(value => (' ' + plain(text) + ' ').includes(' ' + value + ' '));
  const codes = wanted.filter(w => /\d/.test(w) && !actual.includes(w));
  const missing = wanted.filter(w => !actual.includes(w) && !codes.includes(w));
  const reason = shared.length ? 'En commun · ' + shared.slice(0, 5).join(', ') : 'Rapprochement proposé par le classement, sans terme distinctif commun';
  const need = codes.length ? 'code ou référence ' + codes.slice(0, 3).join(', ')
    : !commonSymptoms.length ? 'même symptôme' + (missing.length ? ' (' + missing.slice(0, 3).join(', ') + ')' : '')
      : missing.length ? 'contexte ' + missing.slice(0, 3).join(', ') : 'version et environnement';
  return reason + '. Piste à vérifier · ' + need + ', puis résultat de l’intervention.';
}

function shortSolvedDate(value) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleDateString('fr-FR');
}

function describe(source, number, card) {
  const c = source.context || {}, doc = source.document, listed = c.event === 'Liste';
  const closure = source.administrativeClosure || (c.event || source.section) === 'Clôture administrative';
  const text = doc?.excerpt || source.text || source.excerpt || '';
  const lines = sentences(text), facts = lines.filter(explicit);
  const pick = (pattern, values = facts) => values.find(line => pattern.test(plain(line))) || '';
  const title = source.label || doc?.name || source.title;
  const provenance = [doc?.provenance, title, text].filter(Boolean).join(' · ');
  const site = c.location || /(?:^|\b)(?:site|lieu|localisation)\s*[:=·-]\s*([^·,.;\n]{1,60})/i.exec(provenance)?.[1]?.trim() || '';
  const equipment = c.equipment || /(?:matériel|équipement|modèle|poste)\s*[:=·-]\s*([^·,.;\n]{1,60})/i.exec(provenance)?.[1]?.trim() || '';
  const date = c.date || (source.solvedAt && shortSolvedDate(source.solvedAt)) || datePattern.exec(provenance)?.[0] || '';
  const version = /(?:\b(?:version|édition|v)\s*[:=·-]?\s*[\w-]+(?:\.[\w-]+)*|\b(?:windows|macos|debian|ubuntu|glpi)\s+\d+(?:\.\d+)*)/i.exec(provenance)?.[0] || '';
  const environment = c.environment || /(?:environnement|système|plateforme|plate-forme)\s*[:=·-]\s*([^·,;\n]{1,60})/i.exec(provenance)?.[1] ||
    /\b(?:production|préproduction|recette|windows|linux|macOS|Android|iOS|VDI|Citrix)\b/i.exec(provenance)?.[0] || '';
  const recommendation = pick(proposal, lines) || lines.find(line => /^(?:activer|desactiver|installer|supprimer|redemarrer|verifier|relancer|desinstaller|autoriser|interdire|executer|ouvrir|fermer)\b/.test(plain(line))) || '';
  const observation = sentences(c.problem).find(explicit) || pick(symptom) || (listed ? text : '');
  const done = listed || closure || doc ? '' : facts.find(executed) || '';
  const result = c.reserve || closure || listed || doc || source.archived ? '' : pick(outcome);
  // Keep the separate corroborating event on screen. Do not copy its body into the handoff.
  const confirmation = isRemedy(source) && c.confirmation?.text;
  const actor = facts.find(line => /(?:technicien|intervenant|réalisé par|attribué à|effectué par)\s*[:·–-]?\s+\S/i.test(line)) || '';
  const attempts = [...new Set([...(c.attempts || []).flatMap(sentences), ...facts.filter(line => attempted.test(plain(line)))])]
    .filter(line => executed(line) || explicit(line) && /\b(?:tentative|essai|sans succes|sans effet)\b/.test(plain(line)));
  return { source, number, card, text, title, doc, c, site, equipment, date, version, environment, recommendation, observation,
    done, result, confirmation, actor, attempts, listed, closure, facts };
}

function requests(question) {
  const fields = [
    ['Qui', /\b(?:qui|quel technicien|quel intervenant|par quelle personne)\b/, r => r.actor || (r.c.author ? 'Auteur du passage · ' + r.c.author : '')],
    ['Quand', /\b(?:quand|quelle date|quel jour|quelle heure)\b/, r => r.date],
    ['Comment', /\b(?:comment|quelle action|quelle manipulation|quelle solution)\b/, r => r.done || (r.doc && r.recommendation ? 'Procédure proposée · ' + r.recommendation : '')],
    ['Résultat', /\b(?:quel resultat|quelle issue|est ce resolu|succes|a t il fonctionne|a marche)\b/, r => r.confirmation || r.result],
    ['Pourquoi', /\b(?:pourquoi|quelle cause|quelle origine)\b/, r => r.facts.find(line => /\b(?:cause identifiee|cause confirmee|du a|provoque par|cause de|origine confirmee)\b/.test(plain(line)))],
    ['Où', /\b(?:quel site|quel lieu|quelle localisation)\b/, r => r.site],
    ['Version', /\bquelle version\b/, r => r.version],
    ['Matériel', /\bquel (?:materiel|equipement|poste)\b/, r => r.equipment],
    ['Constat', /\b(?:quel probleme|quel symptome|quel incident|quel constat)\b/, r => r.observation],
    ['Tentatives', /\b(?:deja tente|deja essaye|quelles tentatives)\b/, r => r.attempts[0]]
  ];
  const asked = fields.filter(([name, pattern]) => pattern.test(plain(question)) || name === 'Où' && /(?:^|[\s,])où(?=\s|[?,]|$)/i.test(question));
  const clauses = question.split(/[?;\n]+/).map(x => x.trim()).filter(Boolean);
  if (clauses.length > 1) for (const clause of clauses) {
    if (asked.some(([, pattern]) => pattern?.test(plain(clause)))) continue;
    const terms = tokens(clause);
    asked.push([clause, null, r => terms.length >= 2 && r.facts.find(line => terms.every(word => tokens(line).includes(word)))]);
  }
  return asked;
}

function opposed(rows) {
  const pairs = [[/^(?:activ|allum)/, /^(?:desactiv|eteind)/], [/^(?:install|deploy)/, /^(?:desinstall|retir)/],
    [/^(?:autoris|permett)/, /^(?:bloqu|interdi|refus)/], [/^(?:conserv|gard)/, /^(?:supprim|effac)/],
    [/^(?:ajout|cre)/, /^(?:supprim|retir)/], [/^(?:utilis|employ)/, /^(?:evit|abandonn)/],
    [/^(?:branch|connect)/, /^(?:debranch|deconnect)/], [/^ouvr/, /^ferm/], [/^(?:lanc|demarr)/, /^(?:stopp|arret)/]];
  const options = [];
  for (const row of rows.filter(r => (r.doc || isRemedy(r.source)) && !r.c.reserve)) {
    for (const line of sentences(row.text)) {
      const words = plain(line).split(' ');
      for (const [i, word] of words.entries()) for (const [key, pair] of pairs.entries()) {
        const sign = pair.findIndex(pattern => pattern.test(word));
        if (sign < 0) continue;
        const direction = words.slice(Math.max(0, i - 3), i).some(x => ['pas','sans','jamais'].includes(x)) || words[i + 1] === 'pas' ? 1 - sign : sign;
        const object = tokens(line).filter(w => w !== word);
        const previous = options.find(p => p.row !== row && p.key === key && p.direction !== direction &&
          (!p.object.length || !object.length || object.some(w => p.object.includes(w))));
        if (previous) return [previous, { row, line }];
        options.push({ row, key, direction, object, line });
      }
    }
  }
  return [];
}

export function compareEvidence(answer, question, { cards, refChip, control, refine }) {
  const references = (answer.points || []).map(p => p.sourceKey);
  const rows = (answer.sources || []).map((s, i) => {
    const position = references.length ? references.indexOf(s.key) : i;
    return describe(s, position + 1, cards[position]);
  }).filter(r => (r.source.ticketId || r.doc) && r.text && !r.source.conversation && r.card);
  if (!rows.length) return null;
  const cite = r => refChip(r.number, r.card);
  const context = r => [r.closure ? 'Clôture administrative' : r.c.event || r.source.section, r.date, r.version, r.environment, r.site, r.equipment].filter(Boolean).join(' · ');
  const fact = (name, value, row) => el('p', {}, el('strong', { text: name + ' · ' }),
    value ? el('span', { text: value }) : 'Non établi dans les extraits', value && row ? ' ' : null, value && row ? cite(row) : null);
  const multi = requests(question), conflict = opposed(rows);
  const detail = el('details', { class: 'assistant-evidence', open: conflict.length > 0 || /procédures potentiellement incompatibles/.test(answer.answer || '') },
    el('summary', { text: rows.length > 1 ? 'Comparer et filtrer les extraits' : 'Vérifier les faits de cet extrait' }));
  if (conflict.length) {
    detail.append(el('p', { class: 'assistant-note', text: 'Procédures opposées. Quelle version et quel environnement utilisez-vous ? Vérifiez chaque option séparément.' }));
    for (const { row, line } of conflict) detail.append(el('section', { class: 'assistant-evidence-row' }, fact(row.title, line, row),
      el('small', { text: context(row) })));
  }
  if (multi.length) {
    const questions = el('section', { class: 'assistant-evidence-row', 'aria-label': 'Réponse par demande' });
    for (const [name, , find] of multi) {
      const matches = rows.map(r => [r, find(r)]).filter(([, value]) => !!value);
      if (matches.length) for (const [r, value] of matches) questions.append(fact(name, value, r));
      else questions.append(fact(name, ''));
    }
    detail.append(questions);
  }
  const filter = el('input', { type: 'search', placeholder: 'Mot, suivi, date, matériel…', 'aria-label': 'Filtrer les extraits affichés' });
  const result = el('div', { class: 'assistant-evidence-grid' }), options = el('div', { class: 'assistant-row' }), native = el('div', { class: 'assistant-row' });
  const choices = [], existing = new Set();
  for (const [label, dimension, get] of [['Site', 'location', r => r.site], ['Période', 'date', r => datePattern.exec(r.date)?.[0]], ['Matériel', 'equipment', r => r.equipment]]) {
    for (const row of rows) {
      const value = get(row);
      if (!value || existing.has(dimension + value) || rows.every(entry => get(entry) === value) || choices.filter(c => c.dimension === dimension).length >= 3) continue;
      existing.add(dimension + value);
      const button = el('button', { type: 'button', class: 'button', 'aria-pressed': 'false', text: label + ' · ' + value });
      const choice = { row, dimension, value, button, get };
      choices.push(choice);
      button.addEventListener('click', () => { filter.value = ''; active = active === choice ? null : choice; draw(); });
      options.append(button);
    }
  }
  let active = null;
  function draw() {
    const term = plain(filter.value);
    const shown = rows.filter(r => (!active || active.get(r) === active.value) &&
      plain([r.title, r.text, r.confirmation || '', r.c.problem, context(r)].join(' ')).includes(term));
    result.replaceChildren();
    if (rows.length > 1) result.append(el('small', { role: 'status', text: shown.length + (shown.length === 1 ? ' extrait affiché sur ' : ' extraits affichés sur ') + rows.length }));
    for (const choice of choices) choice.button.setAttribute('aria-pressed', String(active === choice));
    native.replaceChildren();
    if (active && active.row.c.canRefine && refine && active.row.c[active.dimension]) {
      const selected = active;
      native.append(control('Ouvrir cette liste filtrée dans GLPI', () => refine(selected.row.source, selected.dimension)));
    }
    for (const r of shown) {
      const row = el('section', { class: 'assistant-evidence-row' }, el('strong', { text: r.title }), ' ', cite(r), context(r) ? el('small', { text: context(r) }) : null);
      if (r.source.archived) row.append(el('small', { text: 'Fiche conservée sur ce poste · vérifier les suites dans GLPI avant de conclure.' }));
      if (r.c.reserve) row.append(el('p', { class: 'assistant-note', text: r.c.reserve + '. Résolution à vérifier.' }));
      if (r.doc) row.append(fact('Procédure du guide', r.recommendation || r.text, r));
      else if (r.listed) row.append(fact('Titre repéré', r.text, r));
      else if (r.closure) row.append(fact('Clôture sans résolution technique', r.text, r));
      else {
        row.append(fact('Constat', r.observation, r), fact('Action effectuée', r.done, r),
          fact(r.confirmation ? 'Confirmation dans l’historique' : 'Résultat explicite', r.confirmation || r.result, r));
        if (r.recommendation) row.append(fact('Proposition à vérifier', r.recommendation, r));
      }
      if (!r.doc && !r.closure && !isRemedy(r.source)) row.append(el('small', { text: whyNearby(question, [r.title, r.c.problem, r.text].join(' ')) }));
      result.append(row);
    }
  }
  filter.addEventListener('input', () => { active = null; draw(); });
  if (rows.length > 1) {
    if (choices.length) detail.append(el('p', { text: 'Précisez le contexte des extraits. Un second clic retire le filtre.' }), options);
    detail.append(el('div', { class: 'assistant-row' }, filter, control('Effacer le filtre', () => { active = null; filter.value = ''; draw(); })), native);
  }
  detail.append(result); draw();
  const brief = [];
  for (const r of rows.filter(r => r.source.ticketId && /^\d+$/.test(r.source.ticketId) && !r.c.private && !r.listed && !r.closure && !r.doc && !r.source.archived && r.source.context)) {
    const fields = [['Constat', r.observation], ['Action documentée', r.done], ...r.attempts.filter(t => t !== r.done).map(t => ['Tentative', t]), ['Résultat', r.result]];
    const lines = fields.filter(([, text]) => text && explicit(text) && !sensitive.test(plain(text))).map(([label, text]) => label + ' · ' + text);
    if (!lines.length && !r.c.reserve) continue;
    brief.push(['Ticket #' + r.source.ticketId + ' [' + r.source.key + ']' + (r.c.date ? ' · ' + r.c.date : ''), ...lines,
      !r.attempts.length && 'Tentatives antérieures à documenter', r.c.reserve ||
        (!r.result && (r.confirmation ? 'Confirmation à relire dans l’historique' : 'Résultat non confirmé'))].filter(Boolean).join('\n'));
  }
  if (brief.length) {
    brief.unshift('Passation à relire · GLPI' + (answer.observedAt ? ' · ' + formatDate(answer.observedAt) : ''));
    brief.push('Prochain contrôle · ' + (conflict.length ? 'départager les versions avant intervention.' :
      rows.some(r => r.c.reserve) ? 'relire le dernier suivi et demander confirmation du rétablissement.' : 'reproduire le symptôme dans le même environnement et vérifier le résultat avec la personne concernée.'));
  }
  return { node: detail, brief: brief.join('\n\n'), conflict: !!conflict.length };
}
