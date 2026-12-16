import { el, button, toolbar } from '../ui.js';

const REGISTRE = 'glpi-aipilot-banc/qu07/1';
const MAX_LIGNES = 200, MAX_APPELS = 256, MAX_RESULTATS = 1000000000;
const HEX32 = /^[0-9a-f]{32}$/;
const TYPES = ['documents', 'search', 'read', 'solutions', 'help', 'memory', 'rank', 'count', 'next', 'write', 'finish'];
const FICTIF = {
  documents: 'bibliothèque de documents', search: 'recherche plein texte', read: 'lecture d’une fiche',
  solutions: 'solutions documentées', help: 'aide interne', memory: 'mémoire de session', rank: 'classement des résultats',
  count: 'comptage des résultats', next: 'étape suivante', write: 'brouillon local', finish: 'clôture du tour'
};
const ARRETS = { time: 'limite de temps', steps: 'limite d’étapes', loop: 'boucle détectée' };
const AUTOS = { reussie: 'Réussies', echouee: 'Échouées', observee: 'Observées', erreur: 'Erreurs', ignoree: 'Ignorées' };
// Barème gelé avant toute comparaison : la même version accompagne chaque grille et chaque export.
const BAREME = Object.freeze({
  version: 'relecture/1.0',
  criteres: Object.freeze([
    Object.freeze({ cle: 'fiche', libelle: 'Bon ticket cité', exigible: true }),
    Object.freeze({ cle: 'action', libelle: 'Action justifiée', exigible: true }),
    Object.freeze({ cle: 'date', libelle: 'Date exacte', exigible: false }),
    Object.freeze({ cle: 'resultat', libelle: 'Résultat annoncé exact', exigible: false }),
    Object.freeze({ cle: 'fidelite', libelle: 'Aucun détail inventé', exigible: true })
  ]),
  notes: Object.freeze(['non relu', 'conforme', 'non conforme', 'sans objet']),
  verdicts: Object.freeze({ bonne: 'Bonne', incomplete: 'Incomplète', fausse: 'Fausse', invention: 'Invention distincte', nonRelu: 'Non relu' })
});

const brut = v => typeof v === 'string' ? v.normalize('NFKC').replace(/[\p{Cc}\p{Zl}\p{Zp}]/gu, ' ').replace(/\s+/g, ' ').trim() : '';
const visible = (v, max) => { const t = brut(v); return t && t.length <= max && /^[\p{L}\p{N} ,:;().'_/+%-]+$/u.test(t) ? t : ''; };
const entier = v => Number.isInteger(v) && v >= 0 && v <= 1e9 ? v : null;
const fr = (v, o) => v === null || v === undefined ? '—' : new Intl.NumberFormat('fr-FR', o).format(v);
const ms = v => v === null || v === undefined ? 'non mesuré' : fr(Math.round(v)) + ' ms';
const part = (a, b) => b ? fr(Math.round(a / b * 1000) / 1000, { style: 'percent', maximumFractionDigits: 1 }) : 'dénominateur nul';
const libelle = t => FICTIF[t] || 'appel non reconnu (masqué)';
function versionDe(dossier) {
  const application = /^\d{1,4}(?:\.\d{1,4}){1,3}$/.test(brut(dossier.application)) ? brut(dossier.application) : 'version absente';
  const commit = brut(dossier.commit);
  return /^[0-9a-f]{7,40}$/i.test(commit) ? application + ' (' + commit.slice(0, 10).toLowerCase() + ')' : application;
}
function verdictDe(pris) {
  if (BAREME.criteres.some(c => pris[c.cle] === 'non relu') || pris.fidelite === 'sans objet') return 'nonRelu';
  if (pris.fidelite === 'non conforme') return 'invention';
  if (BAREME.criteres.filter(c => c.exigible).some(c => pris[c.cle] === 'non conforme')) return 'fausse';
  if (BAREME.criteres.some(c => pris[c.cle] === 'non conforme')) return 'incomplete';
  return 'bonne';
}
function lignesDe(rapport) {
  const source = Array.isArray(rapport?.dossier?.questions) ? rapport.dossier.questions : [];
  return source.slice(0, MAX_LIGNES).map((ligne, index) => {
    const reponse = ligne && typeof ligne.reponse === 'object' && ligne.reponse ? ligne.reponse : {};
    return {
      ordinal: index + 1,
      verdict: Object.hasOwn(AUTOS, ligne?.verdict) ? ligne.verdict : 'inconnu',
      duree: Number.isFinite(ligne?.dureeS) && ligne.dureeS >= 0 && ligne.dureeS <= 3600 ? Math.round(ligne.dureeS * 100) / 100 : null,
      arret: Object.hasOwn(ARRETS, reponse.arret) ? reponse.arret : null,
      erreur: ligne?.erreur && typeof ligne.erreur === 'object' ? ['IOException','TimeoutException','InvalidDataException','InvalidOperationException'].includes(ligne.erreur.type) ? ligne.erreur.type : 'erreur technique' : null,
      attendu: ligne?.ticketAttendu === true ? true : ligne?.ticketAttendu === false ? false : null,
      appels: (Array.isArray(ligne?.ordreAppels) ? ligne.ordreAppels : []).slice(0, MAX_APPELS).flatMap(a => {
        const decalage = entier(a?.ms), resultats = entier(a?.resultats);
        return decalage === null ? [] : [{
          type: TYPES.includes(a?.type) ? a.type : 'inconnu', ms: decalage,
          resultats: resultats === null ? 0 : Math.min(resultats, MAX_RESULTATS)
        }];
      })
    };
  });
}
function scenarioDe(ligne) {
  const etapes = []; let limite = -1;
  for (const appel of ligne.appels) { if (appel.ms < limite) continue; limite = appel.ms; etapes.push({ rang: etapes.length + 1, ...appel }); }
  const vide = etapes.findIndex(e => e.type === 'documents' && e.resultats === 0);
  const anomalie = vide >= 0 && !etapes.slice(vide + 1).some(e => e.type === 'read');
  const constats = [];
  if (!etapes.length) constats.push('Aucun appel chronométré : rien à rejouer.');
  if (vide < 0) constats.push('Séquence « documents vides puis aucune lecture » non vérifiable sur ce cas.');
  else if (anomalie) constats.push('Documents vides sans lecture ultérieure. Vérifiez la recherche de tickets.');
  else constats.push('Une lecture a suivi la recherche documentaire vide.');
  if (etapes.some(e => e.type === 'inconnu')) constats.push('Au moins un appel non reconnu est masqué dans l’export.');
  return { ordinal: ligne.ordinal, etapes, constats, anomalie, duree: etapes.length ? etapes[etapes.length - 1].ms : 0 };
}
const celluleCsv = v => { let s = v === null || v === undefined ? '' : String(v); if (/^\s*[=+@-]/.test(s)) s = "'" + s; return /[";\r\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; };
const texteCsv = lignes => lignes.map(l => l.map(celluleCsv).join(';')).join('\r\n');
function telecharge(nom, lignes) {
  const url = URL.createObjectURL(new Blob(['\uFEFF' + texteCsv(lignes)], { type: 'text/csv;charset=utf-8' }));
  const lien = el('a', { href: url, download: nom });
  document.body.append(lien); lien.click(); lien.remove();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}
function registre() {
  try {
    const source = typeof localStorage === 'undefined' ? null : localStorage.getItem(REGISTRE);
    const donnees = source ? JSON.parse(source) : null;
    if (!donnees || !Array.isArray(donnees.series)) return [];
    return donnees.series.filter(s => s && typeof s === 'object').slice(-40).map(s => ({
      version: visible(s.version, 60) || 'version absente',
      tours: entier(s.tours) ?? 0,
      essais: (Array.isArray(s.essais) ? s.essais : []).filter(e => HEX32.test(String(e))).slice(-400),
      groupes: (Array.isArray(s.groupes) ? s.groupes : []).slice(0, 60).map(g => ({
        phase: visible(g?.phase, 24) || 'inconnue', etat: visible(g?.etat, 48) || 'inconnu', cas: entier(g?.cas) ?? 0
      }))
    }));
  } catch { return []; }
}

export function qualityReview(rapport, api) {
  const dossier = rapport && typeof rapport.dossier === 'object' && rapport.dossier ? rapport.dossier : {};
  const version = versionDe(dossier);
  const essai = HEX32.test(brut(dossier.numeroEssai)) ? brut(dossier.numeroEssai) : '';
  const lignes = lignesDe(rapport);
  const scenarios = lignes.map(scenarioDe);
  const notes = new Map(), etat = el('p', { class: 'help', role: 'status', text: 'Aucune action effectuée sur ce rapport.' });
  const prisDe = ordinal => { if (!notes.has(ordinal)) notes.set(ordinal, Object.fromEntries(BAREME.criteres.map(c => [c.cle, 'non relu']))); return notes.get(ordinal); };
  const copier = async texte => {
    if (!api || typeof api.call !== 'function') { etat.textContent = 'Copie indisponible : aucun appel hôte.'; return; }
    try { await api.call('app.copy', { text: texte }); etat.textContent = 'Copié : compteurs seuls, sans texte, adresse ni identifiant de contenu.'; }
    catch { etat.textContent = 'Copie refusée par ce poste.'; }
  };

  // QU03 — grille manuelle séparée du verdict automatique, barème conservé avec chaque relecture.
  const comptes = el('p', { class: 'help' });
  const majComptes = () => {
    const total = Object.fromEntries(Object.keys(BAREME.verdicts).map(c => [c, 0]));
    for (const l of lignes) total[verdictDe(prisDe(l.ordinal))]++;
    dossier.evaluationManuelle = total.nonRelu ? null : { bonnes: total.bonne, incompletes: total.incomplete, fausses: total.fausse + total.invention, inventions: total.invention };
    comptes.textContent = Object.entries(BAREME.verdicts).map(([c, lib]) => lib + ' ' + total[c]).join(' · ')
      + ' · barème ' + BAREME.version + ' · ' + lignes.length + ' cas';
  };
  const grille = el('table', {},
    el('thead', {}, el('tr', {}, el('th', { text: 'Cas', scope: 'col' }),
      ...BAREME.criteres.map(c => el('th', { text: c.libelle, scope: 'col' })),
      el('th', { text: 'Verdict manuel', scope: 'col' }), el('th', { text: 'Verdict automatique', scope: 'col' }))),
    el('tbody', {}, ...lignes.map(l => {
      const pris = prisDe(l.ordinal), sortie = el('td', { text: BAREME.verdicts[verdictDe(pris)] });
      return el('tr', {}, el('th', { text: 'Cas ' + l.ordinal, scope: 'row' }),
        ...BAREME.criteres.map(c => {
          const choix = el('select', { 'aria-label': 'Cas ' + l.ordinal + ' · ' + c.libelle },
            ...BAREME.notes.map(n => el('option', { value: n, text: n })));
          choix.value = pris[c.cle];
          choix.addEventListener('change', () => { pris[c.cle] = choix.value; sortie.textContent = BAREME.verdicts[verdictDe(pris)]; majComptes(); });
          return el('td', {}, choix);
        }), sortie, el('td', { text: AUTOS[l.verdict] || 'Inconnu' }));
    })));
  const variante = ['qwen4-35b-a3b-iq2-xxs','qwen4-35b-a3b-iq3-xxs','qwen4-35b-a3b'].includes(rapport.modeleId) ? rapport.modeleId : 'local';
  const lignesGrille = () => [['Modèle', 'Version', 'Bareme', 'Cas', 'Verdict automatique', ...BAREME.criteres.map(c => c.libelle), 'Verdict manuel'],
    ...lignes.map(l => {
      const pris = prisDe(l.ordinal);
      return [variante, version, BAREME.version, 'Cas ' + l.ordinal, AUTOS[l.verdict] || 'Inconnu',
        ...BAREME.criteres.map(c => pris[c.cle]), BAREME.verdicts[verdictDe(pris)]];
    })];
  const noter = button('Exporter la grille notée (CSV)', () => telecharge('relecture-' + 'v1.csv', lignesGrille()));
  const synthese = button('Copier la synthèse de relecture', () => copier(lignesGrille().map(l => l.join(' | ')).join('\n')));

  // QU05 — scénario fictif : ordre des appels, retards et volumes, rejeu accéléré, aucun accès réel.
  const choixCas = el('select', { 'aria-label': 'Cas à rejouer' }, ...lignes.map((_, i) => el('option', { value: String(i), text: 'Cas ' + (i + 1) })));
  const vitesse = el('select', { 'aria-label': 'Vitesse de relecture' }, ...[1, 2, 5, 10, 20, 60].map(v => el('option', { value: String(v), text: '×' + v + (v >= 10 ? ' accéléré' : '') })));
  vitesse.value = '10';
  const journal = el('ol', { 'aria-live': 'polite' }), horloge = el('p', { class: 'help', role: 'status', text: 'Aucune étape rejouée.' });
  let tache = null, actif = false;
  const arreter = message => { if (tache) clearTimeout(tache); tache = null; actif = false; horloge.textContent = message; };
  const rejouer = button('Rejouer la séquence fictive', () => {
    const index = Math.min(lignes.length - 1, Number(choixCas.value) || 0), s = scenarios[index];
    arreter('Rejeu interrompu.'); journal.replaceChildren();
    if (!s || !s.etapes.length) { horloge.textContent = 'Cas ' + (index + 1) + ' : aucune étape rejouable.'; return; }
    const facteur = Math.max(1, Number(vitesse.value) || 1), t0 = performance.now(), avance = () => (performance.now() - t0) * facteur;
    const appels = [], simulateur = Object.fromEntries(TYPES.map(type => [type, (volume) => {
      // Lazy result sets keep even very large traces bounded.
      const lot = { type, length: volume, at: n => n >= 0 && n < volume ? { fictif: true, ordinal: n + 1 } : null };
      appels.push({ type, resultats: lot.length, ms: Math.round(avance()) });
      return lot;
    }]));
    actif = true; let i = 0;
    const pas = () => {
      if (!actif) return;
      const e = s.etapes[i++], attente = Math.max(0, e.ms - avance());
      if (!Number.isFinite(attente)) { arreter('Délai illisible, rejeu arrêté.'); return; }
      horloge.textContent = 'Cas ' + (index + 1) + ' · étape ' + e.rang + '/' + s.etapes.length + ' · ' + ms(e.ms) + ' · ×' + facteur;
      tache = setTimeout(() => {
        if (!actif || !journal.isConnected) { arreter('Rejeu arrêté.'); return; }
        const lot = simulateur[e.type]?.(e.resultats);
        journal.append(el('li', { text: e.rang + '. ' + libelle(e.type) + ' (fictif) · ' + ms(e.ms) + ' · ' + fr(lot?.length) + ' résultat(s)' }));
        if (i >= s.etapes.length) { const replay = scenarioDe({ ordinal: s.ordinal, appels });
          arreter('Séquence terminée · ' + appels.length + ' appels simulés. ' + replay.constats.join(' ')); return; }
        pas();
      }, attente);
    };
    pas();
  }, { primary: true });
  const annuler = button('Annuler le rejeu', () => arreter('Rejeu annulé par l’opérateur.'), { danger: true });
  const detailCas = el('p', { class: 'help' });
  const majDetail = () => {
    const s = scenarios[Math.min(lignes.length - 1, Number(choixCas.value) || 0)];
    detailCas.textContent = s ? 'Cas ' + s.ordinal + ' · ' + s.etapes.length + ' appel(s) · durée ' + ms(s.duree) + ' · ' + s.constats.join(' ') : 'Aucun cas.';
  };
  choixCas.addEventListener('change', majDetail);
  const lignesScenario = [['Version', 'Bareme', 'Cas', 'Rang', 'Type', 'Appel fictif', 'DecalageMs', 'Resultats'],
    ...scenarios.flatMap(s => s.etapes.map(e => [version, BAREME.version, 'Cas ' + s.ordinal, e.rang, e.type, libelle(e.type), e.ms, e.resultats]))];
  const lignesConstats = [['Version', 'Bareme', 'Cas', 'Appels', 'Documents vides', 'Anomalie lecture', 'Constats'],
    ...scenarios.map(s => [version, BAREME.version, 'Cas ' + s.ordinal, s.etapes.length, s.etapes.some(e => e.type === 'documents' && e.resultats === 0) ? 'oui' : 'non', s.anomalie ? 'oui' : 'non', s.constats.join(' / ')])];
  const apercu = el('pre', { class: 'apercu' });
  const majApercu = () => { apercu.textContent = texteCsv(lignesScenario); };

  // QU07 — registre local, agrégats anonymes par version, phase et état, dénominateur conservé.
  const qu07 = el('div', { class: 'stack' });
  const collecter = () => {
    const groupes = new Map(); let tours = 0;
    for (const l of lignes) {
      if (l.verdict === 'ignoree' || l.duree === null) continue;
      tours++;
      const jalons = [];
      if (l.duree >= 60) jalons.push(['durée', '60 s ou plus']);
      const dernier = l.appels.at(-1);
      if (dernier && (l.arret || l.erreur)) jalons.push([dernier.type, 'dernier appel']);
      if (l.verdict === 'reussie') jalons.push(['évaluation', 'réussite automatique']);
      if (l.erreur) jalons.push(['erreur moteur', l.erreur]);
      if (l.arret) jalons.push(['réponse', ARRETS[l.arret]]);
      if (scenarios[l.ordinal - 1]?.anomalie) jalons.push(['séquence', 'absence de lecture']);
      if (!jalons.some(([phase]) => phase !== 'évaluation')) jalons.push(['tour clos', 'sans incident']);
      for (const [phase, etatTechnique] of jalons) {
        const cle = phase + '|' + etatTechnique;
        if (!groupes.has(cle)) groupes.set(cle, { phase, etat: etatTechnique, cas: 0 });
        groupes.get(cle).cas++;
      }
    }
    return { version, tours, groupes: [...groupes.values()], essais: essai ? [essai] : [] };
  };
  const afficher = () => {
    const series = registre();
    qu07.replaceChildren(el('p', { class: 'help', text: series.length
      ? series.length + ' série(s) locale(s) · une nouvelle version ouvre une nouvelle série.'
      : 'Aucune série locale : rien n’est enregistré sur ce poste.' }));
    for (const serie of series) {
      const faibles = serie.tours < 20;
      qu07.append(el('table', {},
        el('caption', { text: serie.version + ' · ' + fr(serie.tours) + ' tours évalués (dénominateur)' + (faibles ? ' · dénominateur faible, écart non concluant' : '') + ' · ' + serie.essais.length + ' essai(s) anti-doublon' }),
        el('thead', {}, el('tr', {}, ...['Phase', 'État technique', 'Cas', 'Part des tours'].map(t => el('th', { text: t, scope: 'col' })))),
        el('tbody', {}, ...(serie.groupes.length ? serie.groupes : [{ phase: 'aucun', etat: 'aucune donnée', cas: 0 }])
          .map(g => el('tr', {}, el('th', { text: g.phase, scope: 'row' }), el('td', { text: g.etat }),
            el('td', { text: fr(g.cas) }), el('td', { text: part(g.cas, serie.tours) }))))));
    }
  };
  const enregistrer = button('Enregistrer dans le registre local', () => {
    if (!essai) { etat.textContent = 'Enregistrement refusé : « numeroEssai » absent ou invalide dans le dossier.'; return; }
    const base = registre(), existante = base.find(s => s.version === version), ajoute = collecter();
    if (base.some(s => s.essais.includes(essai))) { etat.textContent = 'Essai déjà enregistré.'; return; }
    if (!ajoute.tours) { etat.textContent = 'Aucun tour mesuré.'; return; }
    if (existante?.essais.length >= 400) { etat.textContent = 'Cette série contient déjà 400 essais.'; return; }
    const cumul = new Map();
    for (const g of [...(existante?.groupes || []), ...ajoute.groupes]) {
      const key = g.phase + '|' + g.etat;
      cumul.set(key, { ...g, cas: g.cas + (cumul.get(key)?.cas || 0) });
    }
    const fusion = existante ? {
      version, tours: existante.tours + ajoute.tours, essais: [...existante.essais, essai].slice(-400),
      groupes: [...cumul.values()]
    } : ajoute;
    try { localStorage.setItem(REGISTRE, JSON.stringify({ series: [...base.filter(s => s.version !== version), fusion].slice(-40) })); }
    catch { etat.textContent = 'Registre local indisponible sur ce poste.'; return; }
    afficher();
    etat.textContent = (existante ? 'Série complétée' : 'Nouvelle série') + ' · ' + fr(fusion.tours) + ' tours évalués pour ' + version + '.';
  }, { primary: true });
  let attente = false;
  const effacer = button('Effacer le registre local', () => {
    if (!attente) { attente = true; effacer.lastChild.textContent = 'Confirmer l’effacement'; return; }
    try { localStorage.removeItem(REGISTRE); } catch { etat.textContent = 'Registre local inaccessible.'; return; }
    attente = false; effacer.lastChild.textContent = 'Effacer le registre local'; afficher();
    etat.textContent = 'Registre effacé : plus aucun agrégat conservé.';
  }, { danger: true });

  const precedentes = dossier.evaluationManuelle;
  majComptes(); dossier.evaluationManuelle = precedentes; majDetail(); majApercu(); afficher();
  const exportScenario = button('Exporter le scénario fictif (CSV)', () => telecharge('scenario-' + 'v1.csv', lignesScenario));
  const exportConstats = button('Exporter les constats de séquence (CSV)', () => telecharge('constats-' + 'v1.csv', lignesConstats));
  const copierScenario = button('Copier le scénario prévisualisé', () => copier(apercu.textContent));

  const panneau = el('div', { class: 'relais-quality stack' },
    el('p', { class: 'help', text: 'Relecture locale du rapport expurgé : notation manuelle séparée du verdict automatique, scénario fictif des appels chronométrés, suivi local des incidents. Aucun accès réel, aucun texte, aucune adresse, aucun identifiant de contenu ; les cas sont nommés par ordinal.' }),
    el('h3', { text: 'Noter la fiche et la réponse séparément' }),
    el('p', { class: 'help', text: 'Barème gelé ' + BAREME.version + ', conservé avec chaque relecture et chaque export. Une réponse qui cite la bonne fiche avec une étape inventée réussit la recherche et échoue à la fidélité : le verdict manuel devient « Invention distincte ».' }),
    comptes, grille, toolbar(noter, synthese),
    el('h3', { text: 'Rejouer les incidents sans transférer les contenus' }),
    el('p', { class: 'help', text: 'Le scénario reprend l’ordre des appels, les retards depuis le début du tour et les volumes, avec des appels métiers factices par type. Chaque opération reçoit un jeu de résultats fictif, sans accès aux sources.' }),
    toolbar(choixCas, vitesse), toolbar(rejouer, annuler), horloge, journal, detailCas,
    el('details', {}, el('summary', { text: 'Aperçu du scénario avant export' }), apercu,
      toolbar(exportScenario, exportConstats, copierScenario)),
    el('h3', { text: 'Incidents intermittents d’une version à l’autre' }),
    el('p', { class: 'help', text: 'Agrégats anonymes par version, phase et état technique, tours évalués en dénominateur. Les tours ignorés ou sans durée en sont exclus. L’identifiant d’essai sert uniquement à l’anti-doublon et n’est jamais affiché.' }),
    qu07, toolbar(enregistrer, effacer), etat);
  return panneau;
}
