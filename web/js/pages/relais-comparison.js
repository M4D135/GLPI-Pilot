import { el, button, field, toolbar } from '../ui.js';

const FORMAT = 'glpi-aipilot-banc/1';
const MODELES = [
  { id: 'qwen4-35b-a3b-iq2-xxs', nom: 'Qwen4 35B A3B IQ2 XXS' },
  { id: 'qwen4-35b-a3b-iq3-xxs', nom: 'Qwen4 35B A3B IQ3 XXS' },
  { id: 'qwen4-35b-a3b', nom: 'Qwen4 35B A3B' }
];
const VERDICTS = { reussie: 'Réussies', echouee: 'Échouées', observee: 'Observées', erreur: 'Erreurs', ignoree: 'Ignorées' };
const COUPS = ['outil', 'tousLesMots', 'unDesMots', 'motsInterdits', 'ticketsCites', 'citationsExactes', 'sourcesMin',
  'solutionVerifiee', 'abstention', 'reponseModele', 'dureeMaxSecondes', 'execution'];
const NIVEAUX = { reglage: 'Jeu ayant servi au réglage', inedit: 'Cas inédits', terrain: 'Essais terrain', inconnu: 'Niveau de preuve non précisé' };
const PORTEE = {
  reglage: 'Cas qui ont servi au réglage : une réussite ici ne remplit aucune colonne « cas inédits » ni « essais terrain ».',
  inedit: 'Cas jamais vus au réglage, mesurés séparément, rien n’est repris d’un autre tableau.',
  terrain: 'Essais sur GLPI en direct : périmètre, matériel et session propres, jamais mélangés aux deux autres.',
  inconnu: 'Aucun niveau déclaré dans le rapport : ce rapport reste seul et n’est jamais fusionné avec un jeu réglé ou inédit.'
};
const ORDRE = ['reglage', 'inedit', 'terrain', 'inconnu'];
const ALIASES = [['reglage', 'reglage'], ['tuning', 'reglage'], ['tune', 'reglage'], ['inedit', 'inedit'], ['nouveau', 'inedit'], ['terrain', 'terrain'], ['essaie', 'terrain'], ['direct', 'terrain']];
const PARAMETRES = [['source', 'Source'], ['raisonnement', 'Raisonnement'], ['rechercheParLeSens', 'Recherche par le sens'],
  ['fichesIntegrees', 'Fiches intégrées'], ['reclassement', 'Reclassement'], ['moteurDemande', 'Moteur'], ['textesInclus', 'Textes dans le rapport']];
const MAX_FICHIERS = 12, MAX_OCTETS = 8 * 1024 * 1024, MAX_CASES = 200;
const ENTE = ['Variante', 'Cas terminés', ...Object.values(VERDICTS), 'Taux des cas jugés', 'Durée p50', 'Durée p95',
  'Durée totale', '1re sortie médiane', 'Évaluation manuelle', 'Rapports'];

const brut = v => typeof v === 'string' ? v.normalize('NFKC').replace(/[\p{Cc}\p{Zl}\p{Zp}]/gu, ' ').replace(/\s+/g, ' ').trim() : '';
const court = (v, max) => brut(v).slice(0, max);
const visible = (v, max) => { const t = brut(v); return t && t.length <= max && /^[\p{L}\p{N} ,:;().'_/+%-]+$/u.test(t) ? t : ''; };
const entier = v => Number.isInteger(v) && v >= 0 && v <= 1e9 ? v : null;
const nombre = (v, max = 1e12) => typeof v === 'number' && Number.isFinite(v) && v >= 0 && v <= max ? v : null;
const fr = (v, options) => v === null || v === undefined ? '—' : new Intl.NumberFormat('fr-FR', options).format(v);
const secs = v => v === null ? 'non mesuré' : fr(v, { maximumFractionDigits: 1 }) + ' s';
const ms = v => v === null ? 'non mesuré' : fr(Math.round(v)) + ' ms';
const pourcent = v => v === null ? 'non mesuré' : fr(v, { style: 'percent', maximumFractionDigits: 1 });
const rang = (v, part) => v.length ? v[Math.min(v.length - 1, Math.ceil(part * v.length) - 1)] : null;
const valeurDe = v => typeof v === 'boolean' ? (v ? 'oui' : 'non') : visible(v, 40) || 'masqué';

function niveauDe(rapport) {
  const simple = (visible(rapport.dossier.niveau, 40) || visible(rapport.dossier.typeJeu, 40))
    .normalize('NFD').replace(/\p{Diacritic}/gu, '').toLowerCase();
  if (!simple) return 'inconnu';
  for (const [mot, valeur] of ALIASES) if (simple.includes(mot)) return valeur;
  return 'inconnu';
}
function versionDe(rapport) {
  const application = visible(rapport.dossier.application, 20) || 'version absente';
  const commit = brut(rapport.dossier.commit);
  return /^[0-9a-f]{7,40}$/i.test(commit) ? application + ' (' + commit.slice(0, 10) + ')' : application;
}
function manuel(dossier) {
  const note = dossier.evaluationManuelle;
  if (!note || typeof note !== 'object') return 'absente';
  const [good, partial, wrong, invented] = ['bonnes','incompletes','fausses','inventions'].map(k => entier(note[k]));
  if ([good, partial, wrong, invented].includes(null) || good + partial + wrong !== dossier.nombreQuestions || invented > dossier.nombreQuestions) return 'incomplète';
  return good + ' bonnes · ' + partial + ' incomplètes · ' + wrong + ' fausses · ' + invented + ' avec invention';
}
function litRapport(json, nom) {
  if (json.length > MAX_OCTETS) throw new Error(nom + ' : dépasse 8 Mio.');
  let dossier;
  try { dossier = JSON.parse(json); } catch { throw new Error(nom + ' : JSON illisible.'); }
  if (!dossier || typeof dossier !== 'object' || Array.isArray(dossier)) throw new Error(nom + ' : un objet est attendu à la racine.');
  if (court(dossier.format, 64) !== FORMAT) throw new Error(nom + ' : « format » doit valoir « ' + FORMAT + ' ».');
  const empreinte = court(dossier.empreinteJeu, 128);
  if (!/^[a-f0-9]{64}$/.test(empreinte)) throw new Error(nom + ' : « empreinteJeu » absente ou vide, le jeu ne peut pas être vérifié.');
  const modeleId = court(dossier.modeleId, 80);
  if (!/^[a-z0-9][a-z0-9._-]{0,79}$/.test(modeleId)) throw new Error(nom + ' : « modeleId » attendu, minuscules, chiffres, point, tiret ou souligné.');
  if (!Array.isArray(dossier.questions) || dossier.questions.length === 0) throw new Error(nom + ' : aucune question.');
  if (dossier.questions.length > MAX_CASES) throw new Error(nom + ' : plus de ' + MAX_CASES + ' questions.');
  if (dossier.modeleInstalle !== true) throw new Error(nom + ' · modèle absent ou installation non vérifiable.');
  if (dossier.complet !== true || dossier.nombreQuestions !== dossier.questions.length) throw new Error(nom + ' · série incomplète, comparaison impossible.');
  if (dossier.textesInclus !== false) throw new Error(nom + ' · choisissez le rapport sans texte.');
  if (!MODELES.some(m => m.id === modeleId)) throw new Error(nom + ' · modèle hors comparaison Qwen4.');
  const vus = new Set();
  const lignes = dossier.questions.map((question, index) => {
    const position = 'Question ' + (index + 1);
    if (!question || typeof question !== 'object' || Array.isArray(question)) throw new Error(nom + ' : ' + position + ' : objet attendu.');
    const id = court(question.id, 64), verdict = court(question.verdict, 16);
    if (!id) throw new Error(nom + ' : ' + position + ' : « id » absent.');
    if (vus.has(id)) throw new Error(nom + ' : ' + position + ' : « id » en double.');
    vus.add(id);
    if (!Object.hasOwn(VERDICTS, verdict)) throw new Error(nom + ' : ' + position + ' : « verdict » inconnu.');
    const duree = nombre(question.dureeS, 3600);
    if (duree === null) throw new Error(nom + ' : ' + position + ' : « dureeS » doit être un nombre de 0 à 3600.');
    return { id, verdict, duree,
      reponse: question.reponse && typeof question.reponse === 'object' ? question.reponse : {},
      criteres: (Array.isArray(question.criteres) ? question.criteres : []).filter(c => c && typeof c === 'object' && typeof c.nom === 'string')
        .map(c => ({ nom: court(c.nom, 40), ok: c.ok === true })),
      generations: (Array.isArray(question.generations) ? question.generations : []).filter(g => g && typeof g === 'object'),
      ticketAttendu: typeof question.ticketAttendu === 'boolean' ? question.ticketAttendu : null };
  });
  const parametres = ['application', 'commit', 'poste', 'profil', 'installation', 'documents', 'generation', 'reglesChat', 'reglageMoteur', 'varianteRecherche', ...PARAMETRES.map(x => x[0])];
  if (parametres.some(k => !Object.hasOwn(dossier, k))) throw new Error(nom + ' · réglages incomplets.');
  const cle = JSON.stringify(parametres.map(k => dossier[k]));
  return { nom, dossier, empreinte, modeleId, lignes, cle, parametres };
}
function mesure(rapport) {
  const comptes = { reussie: 0, echouee: 0, observee: 0, erreur: 0, ignoree: 0 }, parCoup = {};
  const durees = [], premieres = [];
  let totale = 0, jetons = 0, sansSolution = 0, attendus = 0, trouves = 0, verifies = 0, echecs = 0;
  for (const ligne of rapport.lignes) {
    comptes[ligne.verdict]++;
    totale += ligne.duree;
    if (ligne.verdict !== 'ignoree' && ligne.verdict !== 'erreur') durees.push(ligne.duree);
    if (ligne.reponse.sansSolutionDocumentee === true) sansSolution++;
    if (ligne.ticketAttendu !== null) { attendus++; if (ligne.ticketAttendu) trouves++; }
    for (const c of ligne.criteres) {
      const nom = c.nom.startsWith('filtre ') ? 'filtres' : COUPS.includes(c.nom) ? c.nom : 'autre';
      if (!parCoup[nom]) parCoup[nom] = { verifies: 0, echecs: 0 };
      parCoup[nom].verifies++; verifies++;
      if (!c.ok) { parCoup[nom].echecs++; echecs++; }
    }
    for (const g of ligne.generations) {
      const sortie = nombre(g.premiereSortieMs), produit = nombre(g.tokensGeneres);
      if (sortie !== null && sortie > 0) premieres.push(sortie);
      if (produit !== null) jetons += produit;
    }
  }
  durees.sort((a, b) => a - b); premieres.sort((a, b) => a - b);
  const juges = comptes.reussie + comptes.echouee;
  return { comptes, parCoup, cas: rapport.lignes.length, juges, taux: juges ? comptes.reussie / juges : null,
    p50: rang(durees, .5), p95: rang(durees, .95), totale, jetons, premiere: rang(premieres, .5),
    sansSolution, attendus, trouves, verifies, echecs };
}
const celluleCsv = v => { let s = v === null || v === undefined ? '' : String(v); if (/^\s*[=+@-]/.test(s)) s = "'" + s; return /[";\r\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; };
function telecharge(nom, lignes) {
  const contenu = '\uFEFF' + lignes.map(l => l.map(celluleCsv).join(';')).join('\r\n');
  const url = URL.createObjectURL(new Blob([contenu], { type: 'text/csv;charset=utf-8' }));
  const lien = el('a', { href: url, download: nom });
  document.body.append(lien); lien.click(); lien.remove();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}

export function benchComparison({ api }) {
  let rapports = [], problemes = [];
  const etat = el('p', { class: 'help', role: 'status', text: 'Aucun rapport chargé : les trois lignes restent sans résultat.' });
  const verifications = el('div', { class: 'stack' });
  const tableaux = el('div', { class: 'stack bench-tables' });
  const copie = el('p', { class: 'help', role: 'status' });
  const choix = el('input', { type: 'file', accept: '.json,application/json' });
  let lecture = 0;
  choix.multiple = true;
  const niveau = el('select', {}, el('option', { value: 'tous', text: 'Tous les niveaux, tableaux séparés' }),
    ...ORDRE.map(v => el('option', { value: v, text: NIVEAUX[v] })));
  niveau.value = 'tous';
  const nomDe = id => (MODELES.find(m => m.id === id) || {}).nom || id;
  const vider = button('Effacer', () => { lecture++; rapports = []; problemes = []; choix.value = ''; dessine(); });
  const exporter = button('Compteurs par variante (CSV)', () => telecharge('comparaison-qwen4-compteurs.csv', compteurs()));
  const parCritere = button('Critères par variante (CSV)', () => telecharge('comparaison-qwen4-criteres.csv', lignesCriteres()));
  const copier = button('Copier la synthèse chiffrée', async () => {
    if (!api || typeof api.call !== 'function') { copie.textContent = 'Copie indisponible : aucun appel hôte.'; return; }
    try { await api.call('app.copy', { text: synthese() }); copie.textContent = 'Synthèse chiffrée copiée : compteurs seuls, sans texte ni nom de poste.'; }
    catch { copie.textContent = 'Copie refusée par ce poste.'; }
  });
  niveau.addEventListener('change', () => dessine());
  choix.addEventListener('change', () => charger());

  async function charger() {
    const courant = ++lecture;
    const fichiers = Array.from(choix.files || []);
    problemes = []; rapports = [];
    if (!fichiers.length) { dessine(); return; }
    const lus = [];
    for (const fichier of fichiers.slice(0, MAX_FICHIERS)) {
      const nom = court(fichier.name, 120) || 'rapport';
      try {
        if (fichier.size > MAX_OCTETS) throw new Error(nom + ' : dépasse 8 Mio.');
        const source = await fichier.text(); if (lecture !== courant) return;
        lus.push(litRapport(source, nom));
      } catch (error) { problemes.push(error.message); }
    }
    if (fichiers.length > MAX_FICHIERS) problemes.push('Trop de fichiers : ' + MAX_FICHIERS + ' lus au plus.');
    if (lecture !== courant) return;
    const empreintes = new Set(lus.map(r => r.empreinte));
    if (empreintes.size > 1) problemes.push('Empreintes de jeu différentes (' + empreintes.size + ') : ces rapports ne portent pas le même jeu, aucune comparaison n’est faite.');
    else if (new Set(lus.map(r => JSON.stringify(r.lignes.map(l => l.id)))).size > 1)
      problemes.push('Ordre ou identifiants des questions différents. Comparaison bloquée.');
    else rapports = lus;
    choix.value = ''; dessine();
  }

  function collecte() {
    const retenus = rapports.filter(r => niveau.value === 'tous' || niveauDe(r) === niveau.value);
    const groupes = new Map();
    for (const r of retenus) {
      const cle = niveauDe(r) + '|' + r.modeleId + '|' + r.cle;
      if (!groupes.has(cle)) groupes.set(cle, []);
      groupes.get(cle).push(r);
    }
    return [...groupes].map(([cle, liste]) => {
      const [palier, modeleId] = cle.split('|');
      const rapport = liste[0];
      return { palier, modeleId, liste, rapport, compte: mesure(rapport) };
    }).sort((a, b) => ORDRE.indexOf(a.palier) - ORDRE.indexOf(b.palier) || a.modeleId.localeCompare(b.modeleId));
  }

  function ligneModele(modele, entrees) {
    const siennes = entrees.filter(e => e.modeleId === modele.id);
    if (!siennes.length) return el('tr', {}, el('th', { text: modele.nom, scope: 'row' }),
      ...ENTE.slice(1).map((_, i) => el('td', { text: i === 0 ? 'non mesuré' : '—' })));
    const c = siennes[0].compte;
    const versions = [...new Set(siennes.map(e => versionDe(e.rapport)))].join(' · ');
    const doublons = siennes.reduce((somme, e) => somme + e.liste.length - 1, 0);
    return el('tr', {}, el('th', { text: modele.nom, scope: 'row' }),
      el('td', { text: fr(c.cas) }), el('td', { text: fr(c.comptes.reussie) }), el('td', { text: fr(c.comptes.echouee) }),
      el('td', { text: fr(c.comptes.observee) }), el('td', { text: fr(c.comptes.erreur) }), el('td', { text: fr(c.comptes.ignoree) }),
      el('td', { text: pourcent(c.taux) + ' sur ' + fr(c.juges) + ' jugés' }), el('td', { text: secs(c.p50) }), el('td', { text: secs(c.p95) }),
      el('td', { text: secs(c.totale) }), el('td', { text: ms(c.premiere) }), el('td', { text: manuel(siennes[0].rapport.dossier) }),
      el('td', { text: String(siennes.length + doublons) + (doublons ? ' dont ' + doublons + ' doublon(s) écarté(s)' : '') + ' · ' + versions }));
  }

  function compteurs() {
    const lignes = [['niveau', 'variante', 'modeleId', 'version', 'empreinteJeu', 'cas', 'reussies', 'echouees', 'observees',
      'erreurs', 'ignorees', 'casJuges', 'tauxJuges', 'p50S', 'p95S', 'dureeTotaleS', 'premiereSortieMedianeMs', 'tokensGeneres',
      'criteresVerifies', 'criteresEnEchec', 'sansSolutionDocumentee', 'ticketsAttendus', 'ticketsTrouves', 'evaluationManuelle']];
    for (const e of collecte()) {
      const c = e.compte;
      lignes.push([NIVEAUX[e.palier], nomDe(e.modeleId), e.modeleId, versionDe(e.rapport), e.rapport.empreinte, c.cas,
        c.comptes.reussie, c.comptes.echouee, c.comptes.observee, c.comptes.erreur, c.comptes.ignoree, c.juges,
        c.taux === null ? '' : Math.round(c.taux * 1000) / 1000, c.p50 === null ? '' : Math.round(c.p50 * 100) / 100,
        c.p95 === null ? '' : Math.round(c.p95 * 100) / 100, Math.round(c.totale * 10) / 10, c.premiere === null ? '' : Math.round(c.premiere),
        c.jetons, c.verifies, c.echecs, c.sansSolution, c.attendus, c.trouves, manuel(e.rapport.dossier)]);
    }
    return lignes;
  }
  function lignesCriteres() {
    const lignes = [['niveau', 'variante', 'modeleId', 'critere', 'criteresVerifies', 'criteresEnEchec']];
    for (const e of collecte()) for (const [nom, valeur] of Object.entries(e.compte.parCoup))
      lignes.push([NIVEAUX[e.palier], nomDe(e.modeleId), e.modeleId, nom, valeur.verifies, valeur.echecs]);
    return lignes;
  }
  function synthese() {
    const texte = collecte().map(e => {
      const c = e.compte;
      return NIVEAUX[e.palier] + ' — ' + nomDe(e.modeleId) + ' : ' + c.cas + ' cas, ' + c.comptes.reussie + ' réussies, ' + c.comptes.echouee
        + ' échouées, ' + c.comptes.erreur + ' erreurs, ' + c.comptes.observee + ' observées, ' + c.comptes.ignoree + ' ignorées, p50 '
        + (c.p50 === null ? 'non mesuré' : Math.round(c.p50 * 10) / 10) + ' s, p95 ' + (c.p95 === null ? 'non mesuré' : Math.round(c.p95 * 10) / 10)
        + ' s, évaluation manuelle ' + manuel(e.rapport.dossier);
    });
    return texte.length ? texte.join('\n') : 'Aucun rapport comparable chargé.';
  }

  function controles() {
    if (!rapports.length) return [...problemes.map(text => el('p',{class:'help',text})), el('p', { class: 'help', text: 'Ouvrez les rapports expurgés du banc. Chaque fichier doit déclarer « format », « empreinteJeu », « modeleId » et « questions » ; seul un jeu commun est comparé. Rien n’est relu dans GLPI : aucun texte, aucun nom de poste.' })];
    const postes = new Set(rapports.map(r => r.dossier.poste));
    const versions = [...new Set(rapports.map(r => versionDe(r)))];
    const hors = [...new Set(rapports.map(r => r.modeleId).filter(id => !MODELES.some(m => m.id === id)))];
    const reglages = PARAMETRES.map(([cle, label]) => {
      const valeurs = [...new Set(rapports.map(r => valeurDe(r.dossier[cle])))];
      return label + ' : ' + (valeurs.length === 1 ? 'commun (' + valeurs[0] + ')' : valeurs.length + ' valeurs différentes');
    });
    return [
      el('p', { class: 'help', text: 'Empreinte de jeu commune : ' + rapports[0].empreinte.slice(0, 12) + ' — ' + rapports.length + ' rapports, sans elle aucun jeu commun n’est admis.' }),
      el('p', { class: 'help', text: postes.size === 1 ? 'Poste : même valeur dans tous les rapports, elle n’est jamais affichée.' : 'Poste : ' + postes.size + ' valeurs différentes, la comparaison n’est pas homogène. La valeur n’est jamais affichée.' }),
      el('p', { class: 'help', text: versions.length === 1 ? 'Version : ' + versions[0] + ' pour tous.' : 'Versions différentes : ' + versions.join(' · ') + ' — les durées ne se comparent pas d’une version à l’autre.' }),
      el('p', { class: 'help', text: 'Réglages de recherche : ' + reglages.join(' · ') + '.' }),
      rapports.some(r => r.dossier.textesInclus === true) ? el('p', { class: 'help', text: 'Certains rapports déclarent des textes inclus : cette comparaison n’en reprend que des compteurs.' }) : null,
      hors.length ? el('p', { class: 'help', text: hors.length + ' modèle(s) hors des trois lignes Qwen4 (' + hors.join(' · ') + ') : non comparés.' }) : null,
      el('p', { class: 'help', text: 'Les verdicts affichés sont automatiques. La relecture humaine est présentée séparément.' }),
      ...problemes.slice(0, 12).map(p => el('p', { class: 'help', text: p })),
      problemes.length > 12 ? el('p', { class: 'help', text: (problemes.length - 12) + ' autre(s) fichier refusé.' }) : null];
  }

  // Local timing replay of a single anonymised trace. No tool or GLPI command is replayed.
  function replay(rows) {
    const index = el('select', { 'aria-label':'Scénario à rejouer' }, ...rows.map((_,i) => el('option',{ value: String(i), text:'Cas ' + (i+1) })));
    const timeline = el('ol', { 'aria-live': 'polite' });
    let job = null;
    const stop = button('Arrêter', () => { clearTimeout(job); job = null; });
    const start = button('Rejouer les étapes fictives', () => {
      clearTimeout(job);
      const events = rows[Number(index.value)]?.etapes || [];
      timeline.replaceChildren();
      if (!events.length) { timeline.append(el('li',{text:'Aucune étape chronométrée.'})); return; }
      const t0 = performance.now();
      let pos = 0;
      function next() {
        const event = events[pos++];
        if (!event || !timeline.isConnected) return;
        job = setTimeout(() => {
          if (!timeline.isConnected) return;
          timeline.append(el('li',{text: event.type + ' · ' + ms(event.ms)})); next();
        }, Math.max(0, (event.ms || 0) - (performance.now() - t0)));
      }
      next();
    });
    return el('div', {}, toolbar(index,start,stop),timeline);
  }

  function bilan(rapport) {
    const questions = rapport.dossier.questions;
    const generations = questions.flatMap(q => Array.isArray(q.generations) ? q.generations.filter(g => g && typeof g === 'object') : []);
    const median = list => rang(list.filter(v => Number.isFinite(v) && v > 0).sort((a,b) => a - b), .5);
    const cold = median(generations.filter(g => g.chargementPaye).map(g => g.premiereSortieMs));
    const hot = median(generations.filter(g => !g.chargementPaye).map(g => g.premiereSortieMs));
    const first = median(questions.map(q => q.consultation?.firstReadMs));
    const peak = values => { const max = Math.max(0, ...values.filter(Number.isFinite)); return max ? Math.round(max / 1048576) + ' Mio' : 'non mesuré'; };
    const manual = el('details', {}, el('summary', { text: 'Noter les réponses à la main' }));
    manual.addEventListener('toggle', () => {
      if (!manual.open || manual.childElementCount > 1) return;
      const criteria = ['Fiche','Action justifiée','Date','Résultat','Fidélité sans invention'];
      const marks = questions.map(() => criteria.map(() => el('select', {}, ...['Non lu','Oui','Non','Sans objet'].map(text => el('option',{text,value:text})))));
      const review = el('table', {}, el('thead',{}, el('tr',{}, ...['Cas',...criteria].map(text => el('th',{text})))),
        el('tbody',{}, ...marks.map((line,i) => el('tr',{}, el('th',{text: String(i+1)}), ...line.map(select => el('td',{}, select))))));
      manual.append(el('p',{text:'Relisez les réponses dans le journal privé du poste. Exportez vos notes avant de changer de sélection.'}), review,
        button('Sauvegarder la notation séparément', () => telecharge('relecture-' + rapport.modeleId + '.csv',
          [['Jeu','Modèle','Version','Cas',...criteria], ...marks.map((row,i) => [rapport.empreinte,rapport.modeleId,versionDe(rapport),i+1,...row.map(s => s.value)])])));
    });
    const nombreDe = code => questions.filter(q => q.bilanGlpi === code).length;
    const cas = questions.filter(q => q.ticketAttendu != null);
    const durees = questions.map(q => q.consultation?.elapsedMs).filter(Number.isFinite).sort((a, b) => a - b);
    const incidents = ['time', 'steps', 'loop'].map(k => k + ' ' + questions.filter(q => q.reponse?.arret === k).length).join(' · ');
    const groups = new Map();
    for (const q of questions) {
      const group = q.enchaine ? 'Suivis' : /code/i.test(q.categorie) ? 'Codes' : /synonym/i.test(q.categorie) ? 'Synonymes' : 'Autres';
      if (!groups.has(group)) groups.set(group,{ok:0,n:0, tool:0, total:0});
      const g = groups.get(group); g.n++; if (q.verdict === 'reussie') g.ok++;
      for (const c of Array.isArray(q.criteres) ? q.criteres : []) if (c?.nom === 'outil') { g.total++; if (c.ok === true) g.tool++; }
    }
    const rows = questions.map(q => ({etapes: (Array.isArray(q.etapes) ? q.etapes : []).slice(0,100).map(e => ({
      type: ['search','read','solutions','stage','documents','memory','rank','count','next','finish','write'].includes(e?.outil) ? e.outil : 'autre',
      ms: entier(e?.ms) })), appels: entier(q.consultation?.searches), lectures: entier(q.consultation?.read),
      attenteMs: entier(q.consultation?.firstReadMs), dureeMs: entier(q.consultation?.elapsedMs),
      arret: ['time', 'steps','loop'].includes(q.reponse?.arret) ? q.reponse.arret : null, verdict: court(q.verdict,16)}));
    return el('details', {}, el('summary', { text: nomDe(rapport.modeleId) + ' · ' + versionDe(rapport) + ' · ' + questions.length + ' cas' }),
      el('p', { text: 'Première fiche · ' + ms(first) + ' · première sortie médiane avec chargement ' + ms(cold) + ' · sans chargement ' + ms(hot) }),
      el('p', { text: 'Pics séparés · application ' + peak(questions.map(q => q.memoireApplication?.picProcessus)) + ' · moteur ' +
        peak(generations.map(g => g.picMoteurOctets)) + '. Ces pics peuvent survenir à des instants différents.' }),
      ...[...groups].map(([label,g]) => el('p', {text: label + ' · ' + g.ok + ' réussites sur ' + g.n + ' cas · premier outil conforme ' + g.tool + ' / ' + g.total})),
      manual,
      el('p', { text: 'Recherche directe · ' + nombreDe('manquante') + ' manquées · ' + nombreDe('vide') + ' vides · ' + nombreDe('interdite') + ' hors consigne · ' + nombreDe('echec') + ' en erreur' }),
      el('p', { text: 'Fiche attendue retrouvée · ' + cas.filter(q => q.ticketAttendu === true).length + ' / ' + cas.length + ' évaluées. Fidélité de la réponse à relire séparément.' }),
      el('p', { text: incidents + ' sur ' + questions.length + ' essais · durée médiane ' + ms(rang(durees, .5)) }),
      el('details', {}, el('summary', { text: 'Aperçu des compteurs anonymes' }), el('pre', { text: JSON.stringify(rows, null, 2) }),
        replay(rows),
        button('Copier les compteurs', async () => {
          try { await api.call('app.copy',{text: JSON.stringify(rows)}); copie.textContent = 'Compteurs copiés.'; }
          catch { copie.textContent = 'Copie indisponible.'; }
        })));
  }

  function dessine() {
    const entrees = collecte();
    const groupes = ORDRE.flatMap(palier => {
      const items = entrees.filter(e => e.palier === palier);
      const cles = [...new Set(items.map(e => e.rapport.cle))];
      return cles.map(cle => ({ palier, items: items.filter(e => e.rapport.cle === cle) }));
    });
    if (!groupes.length) groupes.push({palier:'inconnu',items:[]});
    tableaux.replaceChildren(...groupes.map(g => el('div', { class: 'stack' },
      el('p', { class: 'help' }, el('strong', { text: NIVEAUX[g.palier] + ' — ' }), el('span', { text: PORTEE[g.palier] })),
      g.items.length ? el('p', { class: 'help', text: versionDe(g.items[0].rapport) + ' · ' +
        ['source','raisonnement','reclassement','varianteRecherche'].map(k => valeurDe(g.items[0].rapport.dossier[k])).join(' · ') +
        ' · profil matériel ' + (1 + [...new Set(rapports.map(r => r.dossier.poste))].indexOf(g.items[0].rapport.dossier.poste)) }) : null,
      ...g.items.flatMap(e => e.liste.map(bilan)),
      el('table', {}, el('thead', {}, el('tr', {}, ...ENTE.map(titre => el('th', { text: titre, scope: 'col' })))),
        el('tbody', {}, ...MODELES.map(m => ligneModele(m, g.items)))))));
    verifications.replaceChildren(...controles().filter(Boolean));
    if (rapports.length === 2) {
      const [a,b] = rapports;
      const labels = { poste: 'matériel', generation: 'génération', reglesChat: 'règles', varianteRecherche: 'variante de recherche', modeleId: 'modèle' };
      const diff = ['niveau','modeleId',...a.parametres].filter(k => JSON.stringify(a.dossier[k]) !== JSON.stringify(b.dossier[k]));
      verifications.append(el('p', {text: diff.length ? 'Différences · ' + diff.map(k => labels[k] || k).join(', ') : 'Même configuration déclarée.'}));
      if (diff.length === 1 && niveauDe(a) === niveauDe(b)) {
        const gains = b.lignes.filter((q,i) => q.verdict === 'reussie' && a.lignes[i].verdict === 'echouee').length;
        const losses = b.lignes.filter((q,i) => q.verdict === 'echouee' && a.lignes[i].verdict === 'reussie').length;
        verifications.append(el('p', { text: 'Deuxième essai par rapport au premier · ' + gains + ' gains et ' + losses + ' pertes parmi les cas jugés dans les deux rapports.' }));
        if (diff[0] === 'raisonnement' && a.lignes.length >= 3 && a.lignes.every(q => q.verdict === 'reussie') && b.lignes.every(q => q.verdict === 'reussie')) {
          const faster = mesure(a).p50 < mesure(b).p50 ? a : b;
          verifications.append(el('p', { text:'Sur cet échantillon, le réglage le plus rapide à réussite automatique égale est « ' + valeurDe(faster.dossier.raisonnement) + ' ». Aucun réglage modifié.' }));
        }
      }
    }
    if (groupes.length > 1) verifications.append(el('strong', { text: 'Configurations ou niveaux différents. Tableaux séparés, sans classement commun.' }));
    etat.textContent = rapports.length
      ? rapports.length + ' rapports · ' + fr(rapports.reduce((somme, r) => somme + r.lignes.length, 0)) + ' cas · empreinte '
        + rapports[0].empreinte.slice(0, 12) + ' · niveaux ' + [...new Set(rapports.map(r => niveauDe(r)))].map(v => NIVEAUX[v]).join(' · ')
      : 'Aucun rapport comparable chargé.';
    vider.disabled = !rapports.length;
    exporter.disabled = parCritere.disabled = copier.disabled = !entrees.length || groupes.length > 1;
  }

  const panneau = el('div', { class: 'relais-bench' },
    el('p', { class: 'help', text: 'Compare les rapports expurgés des trois variantes Qwen4 sur un même jeu : une ligne par variante, son nombre de cas terminés, ses totaux, ses erreurs et ses durées p50 et p95. Une variante non mesurée reste sans score, et les tableaux de réglage, de cas inédits et d’essais terrain ne se remplissent jamais l’un par l’autre. Aucun texte, aucun nom de poste, aucune note inventée.' }),
    field('Rapports expurgés à comparer', choix, 'Un ou plusieurs fichiers « rapport-a-transmettre.json » du banc, du même jeu. ' + MAX_FICHIERS + ' fichiers au plus, 8 Mio au plus chacun.'),
    field('Niveau de preuve', niveau, 'Chaque niveau garde ses trois lignes. Un niveau sans rapport reste vide.'),
    toolbar(vider, exporter, parCritere, copier), etat, verifications, tableaux, copie);
  dessine();
  return panneau;
}
