import { el, button, card, toolbar, badge, form, confirm, formatDate, formatNumber, isSimulation } from '../ui.js';
import { page, facts } from './terrain-common.js';
import { sharedUpdatePanels } from './terrain-update-shared.js';

const originWarning = 'Le pack et son empreinte viennent du même dossier : l’empreinte prouve qu’il est complet, pas qui l’a déposé. Toute personne qui peut écrire dans ce dossier peut y mettre un autre programme.';

export async function renderUpdates(ctx) {
  const p = page(ctx, 'Mise à jour et retour arrière', isSimulation(ctx.state.session)?'Essayez la préparation, l’installation et le retour arrière avec des packs fictifs. La version affichée évolue dans la simulation.':'Choisissez le correctif de la nouvelle version, ou un pack d’entreprise, dans un dossier réseau ou sur ce poste. Il est vérifié avant toute installation. Les patchs de sites se diffusent séparément.');
  let state = await p.call('update.state'), prepared = state.prepared;
  const simulation=state.simulation===true||isSimulation(ctx.state.session), label=(normal,simulated)=>simulation?simulated:normal;
  const summary = el('div'), archiveInfo = el('div'), review = el('div');
  const references = form([{ key: 'sha256', label: 'SHA-256 attendu de l’archive', required: true, maxLength: 64, help: 'Empreinte du fichier choisi, lue dans la publication officielle (SHA256SUMS.txt).' },
    { key: 'commit', label: 'Commit attendu (facultatif)', maxLength: 40, help: 'Identifiant complet de 40 caractères. L’empreinte suffit à prouver le fichier.' }], { sha256: '', commit: '' });
  const policy = form([{ key: 'requireSignature', label: 'Exiger une signature Authenticode de l’éditeur approuvé', type: 'checkbox' },
    { key: 'trustedPublisherSha256', label: 'SHA-256 du certificat d’éditeur approuvé', maxLength: 64, help: 'À obtenir par une source de confiance indépendante.' }], state.policy);
  let policyInitial = JSON.stringify(policy.read());
  const install = button(label('Fermer GLPI Pilot et installer cette version','Simuler l’installation de cette version'), p.act(async () => {
    ensurePolicySaved(); if (!prepared) throw new Error('Vérifiez un pack avant de demander son installation.');
    const doubtful = unproven();
    if (doubtful && !await confirm('Origine non prouvée', originWarning + ` Comparez cette empreinte à celle de la publication officielle : ${prepared.archiveSha256}`, 'Je l’ai comparée, continuer')) return;
    if (!await confirm(prepared.isRollback ? 'Installer la version conservée' : 'Installer cette version',
      simulation?`La version ${prepared.version} deviendra la version de simulation. Retour arrière disponible depuis cet écran.`:`GLPI Pilot va se fermer pour installer la version ${prepared.version}. Cela peut durer quelques minutes, sans fenêtre à l’écran. La nouvelle version s’ouvre ensuite toute seule : ne relancez pas GLPI Pilot entre-temps. Une sauvegarde vérifiée de la version actuelle sera conservée ; les plus anciennes seront effacées une fois la nouvelle version ouverte. Si le démarrage de la nouvelle version échoue, l’auxiliaire tentera de restaurer le pack précédent.`, label('Fermer et installer','Appliquer la simulation'))) return;
    const result = await p.call('update.install', { token: prepared.token, version: prepared.version, confirmed: true, unprovenOrigin: doubtful });
    if (result.closing) p.message('Installation lancée ; fermeture de GLPI Pilot…');
    else if(result.simulation){state=result.state||await p.call('update.state');prepared=state.prepared;paintSummary();paintArchive();paintPrepared();p.message(`Installation simulée terminée : version ${result.version||state.version}. Le retour arrière est disponible.`);}
  }), { primary: true, disabled: !prepared || !state.windows });
  const shared = sharedUpdatePanels(p, { simulation, administration: state.administration, sharedFolder: state.sharedFolder, ensurePolicySaved,
    clearPrepared: () => { prepared = null; paintPrepared(); }, setPrepared: showPrepared });
  p.body.append(summary,
    shared.network, shared.sites,
    card(label('Préparer un pack ZIP local','Préparer un pack de démonstration'), toolbar(button(label('Choisir le ZIP…','Utiliser le pack de démonstration'), p.act(async () => {
      const result = await p.call('update.selectArchive'); if (result.cancelled) return;
      state.archive = { name: result.name }; prepared = null;
      references.controls.get('sha256').control.value = result.simulation?result.sha256||'':''; references.controls.get('commit').control.value = result.simulation?result.commit||'':'';
      paintArchive(); paintPrepared();
    }))), simulation ? null : el('p', { text: 'Choisissez le correctif publié, nommé GLPI-Pilot_…-vers-…_Windows-x64.zip, ou un pack d’entreprise. Le pack complet en trois parties ne se choisit pas ici : il s’installe à la main, dans un nouveau dossier.' }), archiveInfo, references.element,
      button('Vérifier le ZIP local', p.act(async () => { ensurePolicySaved(); prepared = null; paintPrepared(); showPrepared(await p.call('update.prepareLocal', references.read())); p.message('Tous les fichiers du pack sont vérifiés. Installation en attente de confirmation.'); }))),
    card('Confiance dans l’éditeur', policy.element,
      el('p', { text: 'La signature est facultative tant qu’aucun certificat de confiance n’est fourni. L’empreinte du fichier vérifie son intégrité ; l’état réel de signature de l’exécutable est affiché séparément dans le bilan.' }),
      button('Enregistrer la politique de confiance', p.act(async () => { state = await p.call('update.policy', { policy: policy.read() }); policyInitial = JSON.stringify(policy.read()); prepared = null; paintPrepared(); p.message('Politique enregistrée. Vérifiez de nouveau le pack avant de l’installer.'); }))),
    card('Pack préparé', review, toolbar(install,
      button('Préparer le retour à la version conservée', p.act(async () => {
        ensurePolicySaved(); if (!await confirm('Préparer un retour arrière', 'La dernière sauvegarde des binaires de cette installation sera vérifiée. Retour arrière soumis à confirmation.', 'Vérifier la sauvegarde')) return;
        prepared = null; paintPrepared(); showPrepared(await p.call('update.prepareRollback', { confirmed: true })); p.message('Retour arrière préparé à partir de la sauvegarde vérifiée.');
      }))),
      el('p', { class: 'terrain-muted', text: label('L’auxiliaire attend la fermeture de l’application, conserve l’ancien pack, remplace les binaires et vérifie le démarrage réel de WebView. Les données et préférences locales restent dans leur emplacement habituel. Une erreur de disque ou des fichiers maintenus ouverts peut nécessiter une récupération manuelle depuis la sauvegarde indiquée.','L’installation simulée actualise la version et conserve un bilan dans cet espace. Le retour arrière permet de retrouver la version simulée précédente.') })));

  function unproven() { return !simulation && !prepared.originProven; }
  function ensurePolicySaved() { if (JSON.stringify(policy.read()) !== policyInitial) throw new Error('Enregistrez la politique de confiance modifiée avant de préparer ou d’installer un pack.'); }
  function paintArchive() { archiveInfo.replaceChildren(el('p', { text: state.archive?.name ? `Archive choisie : ${state.archive.name}` : 'Aucune archive locale choisie.' })); }
  // The progress is above the button that starts a verification, and its review is below.
  function showPrepared(value) { prepared = value; paintPrepared(); review.closest('.card').scrollIntoView({ block: 'start' }); }
  function paintPrepared() {
    install.disabled = !prepared || !state.windows || !!prepared.impact?.insufficient;
    review.replaceChildren(prepared ? el('div', {}, badge(prepared.isRollback ? 'Retour arrière préparé' : label('Fichiers complets','Pack fictif préparé'), 'ok'),
      unproven() ? el('p', { class: 'terrain-warning', text: 'Origine non prouvée. ' + originWarning }) : null,
      facts([['Version', prepared.version], ['Édition', prepared.edition], ['Commit', prepared.commit], ['Fichiers contrôlés', prepared.reused ? `${prepared.files}, dont ${prepared.reused} repris du programme installé` : prepared.files], ['Signature', prepared.signature.description], ['Certificat SHA-256', prepared.signature.certificateSha256], ['Sauvegarde prévue', prepared.backup]]),
      prepared.impact ? updateImpact(prepared) : el('p', { text: simulation ? 'La simulation ne copie aucun fichier sur disque.' : 'Bilan de stockage indisponible.' }),
      el('p', { text: label('La version en cours reste inchangée jusqu’au clic de fermeture et d’installation.','Appliquez l’installation pour mettre à jour la version de simulation.') })) : el('p', { text: 'Choisissez un pack puis lancez sa vérification pour obtenir le bilan complet avant installation.' }));
  }
  references.element.addEventListener('input', () => { prepared = null; paintPrepared(); });
  policy.element.addEventListener('input', () => { prepared = null; paintPrepared(); });
  function paintSummary(){
    summary.replaceChildren(facts([[label('Version installée','Version de simulation'), state.version], ...(simulation&&state.actualVersion?[['Version de l’application',state.actualVersion]]:[]), ['Installation', state.installRoot]]));
    if (!state.windows) summary.append(el('p', { class: 'terrain-warning', text: 'Le contrôle et l’installation Authenticode nécessitent Windows. Cet environnement permet la vérification des moteurs et des fixtures hors ligne.' }));
    if (state.outcome) summary.append(card('Dernière opération', facts([['Date', formatDate(state.outcome.at)], ['État', state.outcome.state], ['Version', state.outcome.version], ['Bilan', state.outcome.detail], ['Sauvegarde', state.outcome.backupPath]])));
  }
  p.on('update.progress', value => { p.root.scrollIntoView({ block: 'start' }); p.message(value.total ? `${value.message} ${formatNumber(value.bytes / 1048576, { maximumFractionDigits: 1 })} / ${formatNumber(value.total / 1048576, { maximumFractionDigits: 1 })} Mio` : value.message); });
  paintSummary(); paintArchive(); paintPrepared(); return () => p.cleanup();
}

function updateImpact({ version, impact, preservedModels }) {
  const size = value => value == null ? 'espace inconnu'
    : formatNumber(value) + ' octets (' + formatNumber(value / 1048576, { maximumFractionDigits: 1 }) + ' Mio)';
  return el('section', {},
    el('h3', { text: 'Conséquences de l’installation' }),
    el('p', { text: impact.executableOnly
      ? 'Seul le programme change, avec son inventaire. Le dossier wad est recopié à contenu fonctionnel identique.'
      : 'Le programme et wad seront remplacés ensemble. Composants modifiés · ' + (impact.changedComponents.join(', ') || 'aucun') + '.' }),
    el('p', { text: [impact.added + ' fichiers ajoutés', impact.changed + ' modifiés', impact.removed + ' retirés', impact.unchanged + ' identiques'].join(' · ') }),
    impact.unknown ? el('p', { class: 'terrain-warning', text: 'Fichiers de wad inconnus de la version installée · ' + formatNumber(impact.unknown) + (impact.unknown > impact.unknownSample.length ? ', dont ' : ' : ') + impact.unknownSample.join(', ') + '. Ce sont des ajouts, ou des restes d’une version plus ancienne. La nouvelle version ne les reprend pas. La sauvegarde les garde jusqu’à la mise à jour suivante : copiez ailleurs ceux qui vous servent.' }) : null,
    facts([['Sauvegarde de la version actuelle', size(impact.backupBytes)], ['Copie de remplacement', size(impact.incomingBytes)],
      ['Auxiliaire temporaire', size(impact.helperBytes)]]),
    el('p', { text: `Une fois la version ${version} ouverte, les sauvegardes plus anciennes de cette installation sont effacées. Le retour arrière ne remonte donc que d’une version.` }),
    el('p', { class: 'terrain-muted', text: 'Le pack extrait est déjà sur le disque. Les volumes indiqués ci-dessous restent à copier, hors allocation du système de fichiers et journaux.' }),
    ...impact.volumes.map(volume => el('p', { class: volume.insufficient || volume.available == null ? 'terrain-warning' : '',
      text: volume.drive + ' · ' + size(volume.required) + ' nécessaires · ' + size(volume.available) + (volume.available == null ? '' : ' libres')
        + (volume.insufficient ? ' · Espace insuffisant, installation bloquée.' : '') })),
    el('p', { text: 'Les données locales, préférences, documents, modèles du dossier models et poids installés dans le dossier utilisateur sont conservés sans réimport.'
      + (preservedModels?.length ? ' Modèles détectés et conservés · ' + preservedModels.join(', ') + '.' : '') }),
    el('p', { text: (impact.replacedWeights ? impact.replacedWeights + ' fichiers de poids fournis par wad seront remplacés ou retirés. Vérifiez les modèles disponibles après installation.'
      : 'Aucun poids existant du pack à reprendre.') + ' Les index locaux restent sur le poste. '
      + (impact.embeddingsChanged ? 'Le modèle d’indexation fourni change. Vérifiez les index BGE et reprenez les passages signalés.' : 'Aucune reconstruction automatique demandée par cette mise à jour.') }),
    el('p', { class: impact.rollbackVersion ? '' : 'terrain-warning', text: (impact.rollbackVersion
      ? 'Retour aux binaires ' + impact.rollbackVersion + ' compatible avec le format actuel. La sauvegarde sera vérifiée avant restauration.'
      : 'La compatibilité de la sauvegarde avec le retour arrière manuel n’a pas pu être établie.')
      + ' Le retour arrière ne restaure ni les données utilisateur ni leurs index. Une ancienne version peut ne plus les lire.' }));
}
