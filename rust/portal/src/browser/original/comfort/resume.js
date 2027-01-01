
// Scope of a saved selection, scope of the loaded list, and live GLPI
// identity are independent. Never substitute an old model for a fresh read.
function resumeIdentity(ctx) {
  const {session:s,settings}=ctx.state;
  if (!s?.loaded || s.sourceKind!=='browser' || s.cachedSource || s.fileSource ||
      s.demo || s.testMode || s.historical || !Number.isSafeInteger(s.revision) ||
      !['admin','tech'].includes(s.profile?.active) || ctx.signal?.aborted) return null;
  return JSON.stringify([s.revision,s.source,s.profile.active,settings?.activeSourceId,
    settings?.dashboard?.personalTechnician,s.provenance?.scopeFingerprint]);
}

function resumeListNotice(check, model) {
  const inventory=check.inventory;
  const previous=model?.inventory;
  if (!check.installation || typeof check.known!=='boolean' || typeof check.matches!=='boolean' ||
      (model?.installation && model.installation!==check.installation) ||
      (inventory && inventory.installation!==check.installation) ||
      (previous?.scopeFingerprint && previous.scopeFingerprint!==inventory?.scopeFingerprint) ||
      (model?.state?.scope?.enabled && !inventory)) {
    throw new Error('La sélection ou l’installation ne correspond plus au journal. Actualisez la collecte.');
  }
  if (!inventory) return '';
  const status=inventory.contextMatches===true ? 'Contexte du relevé inchangé.'
    : inventory.contextMatches===false ? 'Le contexte du relevé a changé.'
    : 'Comparaison du relevé indisponible.';
  const names=rows=>rows?.length ? rows.slice(0,20).join(', ')+(rows.length>20?'…':'') : 'non indiquées';
  return ' '+status+' Entités sélectionnées · '+names(inventory.selectedEntities)
    +'. Entités du relevé actuel · '+names(inventory.currentEntities)+'.';
}
