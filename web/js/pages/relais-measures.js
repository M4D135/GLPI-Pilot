import { el, button } from '../ui.js';
import { qualityReview } from './relais-quality.js';

const count = n => Number.isSafeInteger(n) && n >= 0 ? n : null;
const memory = n => count(n) == null ? 'non mesurée' : (n / 1048576).toLocaleString('fr-FR', {maximumFractionDigits:1}) + ' Mio';
const duration = n => count(n) == null ? '—' : n + ' ms';
const median = values => {
  const valid = values.filter(v => count(v) != null).sort((a,b) => a-b);
  return valid.length ? valid[Math.ceil(valid.length / 2) - 1] : null;
};
const paragraph = text => el('p', {class:'help',text});
const types = { simple:'Recherche simple', codes:'Codes', synonymes:'Synonymes', suivi:'Suivis', profondeur:'Solution éloignée',
  'multi-source':'Plusieurs sources', ambiguite:'Ambiguïtés', description:'Descriptions' };
const category = q => Object.hasOwn(types, q.familleRecherche) ? types[q.familleRecherche] : 'Autres';
function values(q, i) {
  const rank = count(q.recherche?.rang), metrics = q.consultation;
  const tool = (Array.isArray(q.criteres) ? q.criteres : []).find(c => c?.nom === 'outil');
  const first = count(q.recherche?.premierFaitMs) ?? count(metrics?.firstReadMs);
  const started = (Array.isArray(q.generations) ? q.generations : []).find(g => typeof g?.chargementPaye === 'boolean');
  return [i+1, category(q), rank === 0 ? 'absente' : rank, ...[1,3,10].map(k => rank == null ? null : Number(rank > 0 && rank <= k)),
    count(metrics?.readCalls ?? metrics?.read), first, count(metrics?.elapsedMs) ?? Math.round(q.dureeS*1000), Number(q.verdict === 'reussie'),
    Number(q.bilanGlpi === 'manquante'), tool ? Number(tool.ok === true) : null,
    started ? (started.chargementPaye ? 'froid' : 'chaud') : 'inconnu', count(q.chaine?.picRam), count(q.chaine?.picVideo), count(q.chaine?.echecsChargement)];
}
const headers = ['Cas','Famille','Rang','R@1','R@3','R@10','Lectures GLPI','Premier fait (ms)','Durée (ms)','Réussite auto.',
  'Recherche manquée','Outil conforme','Chargement','RAM (octets)','Vidéo (octets)','Échecs de chargement'];
function fraction(list, pos) {
  const set = list.filter(row => row[pos] != null);
  return set.length ? set.filter(row => row[pos] === 1).length + '/' + set.length : '—';
}
export function measures(report, api, download) {
  const data = report.dossier, items = data.questions.map(values), disk = data.poidsDisque;
  const groups = [...new Set(items.map(r => r[1]))].map(type => {
    const set = items.filter(r => r[1] === type);
    return paragraph(type + ' · rappel aux rangs 1, 3 et 10  ' + [3,4,5].map(k => fraction(set,k)).join(' · ')
      + ' · premier fait médian ' + duration(median(set.map(r => r[7]))) + ' · réussite automatique ' + fraction(set,9)
      + ' · recherches manquées ' + fraction(set,10) + ' · outil conforme ' + fraction(set,11));
  });
  const samples = ['froid','chaud','inconnu'].flatMap(label => {
    const set = items.filter(r => r[12] === label);
    if (!set.length) return [];
    function maximum(k) { const numbers = set.map(r => r[k]).filter(n => n != null); return numbers.length ? Math.max(...numbers) : null; }
    return paragraph((label === 'inconnu' ? 'Chargement non caractérisé' : 'À ' + label) + ' · ' + set.length
      + ' tours · pic RAM ' + memory(maximum(13)) + ' · pic vidéo dédiée ' + memory(maximum(14))
      + ' · échecs de chargement ' + (maximum(15) == null ? 'non mesurés' : set.reduce((n,r) => n + (r[15] || 0), 0)));
  });
  const after = data.apresArret?.apres;
  const review = el('details', {}, el('summary',{text:'Noter les réponses à la main, rejouer les appels et suivre les incidents'}));
  review.addEventListener('toggle', () => {
    if (review.open && review.childElementCount === 1) review.append(qualityReview(report, api));
  });
  const detail = el('details', {}, el('summary', {text:'Mesures par question'}));
  detail.addEventListener('toggle', () => {
    if (!detail.open || detail.childElementCount > 1) return;
    detail.append(el('div', {class:'bench-tables'}, el('table', {},
      el('thead',{},el('tr',{}, ...headers.map(text => el('th',{text,scope:'col'})))),
      el('tbody',{}, ...items.map(row => el('tr',{}, ...row.map(n => el('td',{text:n ?? '—'}))))))));
  });
  return el('div', {class:'stack'}, ...groups,
    paragraph('Le rappel indique la présence de la fiche attendue parmi les candidats. Un tiret indique une valeur non mesurée.'),
    disk ? paragraph('Poids sur disque · modèle ' + memory(disk.modele) + ' · BGE ' + memory(disk.bge) + ' · reclasseur ' + memory(disk.reclasseur)) : null,
    ...samples,
    after ? paragraph('Après déchargement · RAM ' + memory(after.Ram) + ' · vidéo dédiée ' + memory(after.Video)) : null,
    paragraph('RAM de l’application et de ses processus enfants, relevée toutes les 500 ms. Les pages partagées peuvent être comptées plusieurs fois. Les pics très courts peuvent échapper au relevé.'),
    detail, button('Exporter les mesures par question', () => download('mesures-' + report.modeleId + '.csv',[headers,...items])), review);
}

// A paired experiment varies one input. Effective defaults are consequences, also shown for older reports.
export function differences(a,b) {
  const clean = v => typeof v === 'string' && /^(?:off|auto|low|high|xhigh|standard|wide|adaptive|balanced|fast|deep|none|doubt|all)$/.test(v)
    ? v : Number.isFinite(v) || typeof v === 'boolean' ? String(v) : v == null ? 'par défaut' : 'autre valeur';
  const lines = [];
  for (const [k, names] of [['generation',['Thinking','Temperature']],['profilEffectif',['Thinking','Temperature','TopP','TopK','MinP','RepeatPenalty','PresencePenalty','ThoughtTokens','Seed']]]) {
    for (const name of names) {
      const x = a.dossier[k]?.[name], y = b.dossier[k]?.[name];
      if (x !== y) lines.push((k === 'generation' ? 'demande' : 'valeur effective') + ' · ' + name + ' ' + clean(x) + ' → ' + clean(y));
    }
  }
  for (const k of ['lectureTickets','raisonnement','varianteRecherche','departFroid']) if (a.dossier[k] !== b.dossier[k])
    lines.push(k + ' ' + clean(a.dossier[k]) + ' → ' + clean(b.dossier[k]));
  return lines.length ? paragraph(lines.join(' · ')) : null;
}
