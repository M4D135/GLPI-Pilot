import {fileSourceUnavailable} from '../ui.js';
import { el, button, card, toolbar, input, select, field, dialog, confirm, badge, empty } from '../ui.js';
import { call, run, message, revision, note, pre, date, heading, dataTable, pager, tabs, checkbox, personalEditor, textArea, ticketButton } from './workplace-common.js';

export function renderHandover(ctx, body, revision) {
  const hours = input('12', { type: 'number', min: 1, max: 72, required: true });
  const rows = el('div'), output = textArea('', 100000, 8), all = checkbox(false, 'Inclure les autres dossiers actifs');
  output.readOnly = true;
  const labels = { team: 'Équipe', requester: 'Demandeur', supplier: 'Fournisseur', unknown: 'À qualifier' };
  const selected = new Set(), confirmed = new Set();
  let version = 0;
  const refresh = run(ctx, async () => {
    if (!hours.reportValidity()) return;
    const request = ++version;
    const data = await call(ctx, 'workplace.day.handover', { revision, hours: Number(hours.value) });
    if (request !== version) return;
    const items = data.items.filter(i => all.control.checked || i.noNext || i.waiting || i.due || i.waitingFor || i.inferred !== 'unknown');
    let page = 0;
    function reason(i) {
      const owner = i.waitingFor || i.inferred;
      return [i.noNext && 'Prochaine action à préciser', (i.waiting || owner !== 'unknown') && 'Réponse attendue · ' + labels[owner],
        i.due && (Date.parse(i.due) >= Date.parse(data.now) ? 'Échéance GLPI · ' : i.waiting ? 'Échéance passée, en attente · ' : 'En retard · ') + date(i.due)].filter(Boolean).join(' — ') || 'Point de situation';
    }
    // The exported text is built exclusively from numeric references, dates and fixed labels.
    function compose() {
      const chosen = items.filter(i => selected.has(i.ticketKey));
      output.value = chosen.length ? ['Relève jusqu’au ' + date(data.end) + ' · relevé du ' + date(data.extractedAt),
        ...[true, false].flatMap(flag => {
          const lines = chosen.filter(i => confirmed.has(i.ticketKey) === flag).map(i => '• nº ' + i.id + ' — ' + reason(i));
          return lines.length ? ['', flag ? 'Engagements confirmés par le technicien' : 'Suggestions à examiner', ...lines] : [];
        })].join('\n') : '';
    }
    function drawRows() {
      rows.replaceChildren(note('Dossiers actifs attribués ou conservés · échéances jusqu’au ' + date(data.end) + '. Les attentes sont déduites des derniers suivis datés disponibles ou corrigées localement.'),
        ...items.slice(page * 25, page * 25 + 25).map(i => {
          const key = i.ticketKey, include = checkbox(selected.has(key), 'Transmettre'), commit = checkbox(confirmed.has(key), 'Engagement confirmé');
          const owner = select([{ value: '', label: 'Automatique · ' + labels[i.inferred] }, ...Object.entries(labels).map(([value, label]) => ({ value, label }))], i.waitingFor);
          const summary = note(reason(i));
          include.control.onchange = () => { if (include.control.checked) selected.add(key); else { selected.delete(key); confirmed.delete(key); commit.control.checked = false; } compose(); };
          commit.control.onchange = () => { if (commit.control.checked) { confirmed.add(key); selected.add(key); include.control.checked = true; } else confirmed.delete(key); compose(); };
          owner.onchange = run(ctx, async () => {
            owner.disabled = true;
            try {
              await call(ctx, 'workplace.day.handover', { revision, ticketKey: key, waitingFor: owner.value });
              i.waitingFor = owner.value; summary.textContent = reason(i); confirmed.delete(key); commit.control.checked = false; compose();
            } finally { owner.value = i.waitingFor; owner.disabled = false; }
          });
          return el('article', {}, el('strong', { text: 'Nº ' + i.id + ' · ' + i.title }), summary,
            note(i.basis + (i.at ? ' · ' + date(i.at) : '') + (i.waitingFor ? ' · correction locale' : '')),
            toolbar(include.element, commit.element, field('Attente locale', owner)));
        }), items.length ? pager(page, 25, items.length, n => { page = n; drawRows(); }) : note('Aucun dossier correspondant.'));
      compose();
    }
    drawRows();
  });
  hours.onchange = all.control.onchange = refresh;
  body.replaceChildren(toolbar(field('Durée du service en heures', hours), all.element), rows,
    field('Texte à transmettre sans titres, notes ni brouillons', output), button('Sélectionner le texte à copier', () => { output.focus(); output.select(); }));
  void refresh();
}

export async function possibleOutages(ctx, body, revision) {
  const data = await call(ctx, 'workplace.day.outages', { revision });
  if (data.message) { body.replaceChildren(note(data.message)); return; }
  body.replaceChildren(note('Hypothèses du ' + data.day + ' · trois demandes ou plus sur un même service, sur 60 minutes lorsque les heures sont lisibles. Tickets non résolus identifiables du relevé, y compris les statuts inconnus. ' + (data.complete ? '' : 'Couverture partielle.')),
    ...data.groups.map(group => el('details', {},
      el('summary', { text: 'Hypothèse · ' + group.service + ' · ' + (group.site || 'Site inconnu') + ' · ' + group.range + ' · ' + group.tickets.length + ' dossiers' }),
      ...group.symptoms.map(s => el('details', {},
        el('summary', { text: 'Symptôme possible · ' + s.label + ' · ' + s.ids.length + ' dossiers' }),
        note('Rapprochement par vocabulaire du titre et de la description. Vérifier les fiches.'),
        ...group.tickets.filter(t => s.ids.includes(t.id)).map(t => toolbar(ticketButton(t.id,
          () => ctx.navigate('tickets', { rowIndex: t.rowIndex, revision: data.revision, ticketId: t.id })), el('span', { text: t.time + ' · ' + t.title }))))),
      note(group.terms.length ? 'Mots communs dans au moins trois titres · ' + group.terms.join(', ') : 'Pas de symptôme commun confirmé par les titres. Vérifiez le lien entre ces demandes.'),
      !group.site || !group.timed ? note('Rapprochement moins précis. Le lieu ou le créneau exact reste à vérifier.') : null,
      ...group.tickets.map(t => toolbar(ticketButton(t.id, () => ctx.navigate('tickets', { rowIndex: t.rowIndex, revision: data.revision, ticketId: t.id })),
        el('span', { text: t.time + ' · ' + t.title }))))),
    ...(data.groups.length ? [] : [note('Aucun groupe identifiable sur la journée du relevé.')]));
}

export async function renderDay(ctx) {
  const prefs = await call(ctx, 'workplace.get'); let page = 0; let active = ctx.params?.section || 'list'; let selected = null; let currentData; let disposed = false;
  const search = input(prefs.daySearch || '', { maxLength: 300, placeholder: 'Ticket, titre, ville ou notes' });
  const scopes = ['Aujourd’hui', 'Tickets attribués', 'File personnelle', 'Épinglés', 'Rappels à traiter', 'Reportés', 'Tous les conservés'];
  const scope = select(scopes.map((label, value) => ({ value: String(value), label })), String(prefs.dayScope || 0));
  const intro = el('div'); const content = el('div'); const selectedContent = el('div', { class: 'work-day-editor' });
  const choose = async row => {
    const selectedRevision = currentData.revision;
    selected = row; await call(ctx, 'workplace.preferences.save', { daySelectedKey: row.ticketKey, daySearch: search.value, dayScope: Number(scope.value) });
    const ticket = await call(ctx, 'workplace.ticket.open', row.saved ? { ticketKey: row.ticketKey } : { rowIndex: row.rowIndex, revision: selectedRevision, ticketId: row.id });
    selectedContent.replaceChildren(card(`#${row.id} · ${row.title}`, toolbar(button('Lire la fiche', () => ctx.navigate('tickets', { ticketKey: ticket.personal.key })), button('↑ Dans la file', run(ctx, async () => { await call(ctx, 'workplace.queue.move', { ticketKey: ticket.personal.key, direction: -1 }); await load(); })), button('↓ Dans la file', run(ctx, async () => { await call(ctx, 'workplace.queue.move', { ticketKey: ticket.personal.key, direction: 1 }); await load(); }))), personalEditor(ctx, ticket.personal, currentData.templates, async () => { await load(); })));
  };
  const saveView = () => call(ctx, 'workplace.preferences.save', { daySearch: search.value, dayScope: Number(scope.value), daySelectedKey: selected?.ticketKey || prefs.daySelectedKey || '' });
  const load = async () => {
    currentData = await call(ctx, 'workplace.day.get', { search: search.value, scope: Number(scope.value), page }); if (disposed) return;
    const personalName=currentData.personalName||(ctx.state.identity?.key===currentData.personalTechnician?ctx.state.identity.label:'');
    intro.replaceChildren(note(personalName ? `Identité : ${personalName}${currentData.sourceDate?' · relevé du '+date(currentData.sourceDate):''}` : 'Sélectionner une identité pour filtrer les tickets attribués.'), toolbar(button('Choisir l’identité', () => ctx.chooseIdentity?ctx.chooseIdentity():ctx.navigate('technicians')), button('Tableau de bord personnel', () => ctx.navigate('dashboard', { technicianKey: currentData.personalTechnician }), { disabled: !currentData.personalTechnician }), badge(currentData.complete ? 'Relevé complet' : 'Couverture partielle ou non confirmée')));
    draw();
  };
  function draw() {
    const body = el('div'); const data = currentData;
    content.replaceChildren(tabs([{ key: 'list', label: 'À faire' }, { key: 'briefing', label: 'Briefing de session' }, { key: 'handover', label: 'Relève' }, { key: 'outages', label: 'Pannes possibles' }, { key: 'tours', label: 'Tournées du jour' }, { key: 'templates', label: 'Modèles de listes' }, { key: 'preferences', label: 'Mes rappels' }], active, value => { active = value; draw(); }), body);
    if (active === 'list') {
      body.replaceChildren(toolbar(search, scope, button('Appliquer', run(ctx, async () => { page = 0; await saveView(); await load(); }), { primary: true })),
        dataTable(data.rows, [{ key: 'id', label: 'Ticket', render: row => ticketButton(row.id, run(ctx, () => choose(row))) }, { key: 'title', label: 'Titre' }, { key: 'status', label: 'État observé' }, { key: 'city', label: 'Ville' }, { key: 'due', label: 'Échéance GLPI', render: row => date(row.due) }, { key: 'reminderAt', label: 'Rappel personnel', render: row => el('span', { class: row.reminderDue ? 'work-urgent' : '', text: date(row.reminderAt) }) }, { key: 'snoozedUntil', label: 'Reprise personnelle', render: row => date(row.snoozedUntil) }, { key: 'coverage', label: 'Couverture', render: row => row.inSource ? 'Présent dans le relevé' : 'Absent du relevé · état non vérifié' }], { key: 'ticketKey', selected: selected?.ticketKey, onSelect: run(ctx, choose) }),
        pager(data.page, data.pageSize, data.total, run(ctx, async value => { page = value; await load(); })), selectedContent);
    } else if (active === 'outages') {
      void run(ctx, () => possibleOutages(ctx, body, data.revision))();
    } else if (active === 'handover') {
      renderHandover(ctx, body, data.revision);
    } else if (active === 'briefing') {
      let briefingPage = 0; const rows = el('div'); const render = () => rows.replaceChildren(dataTable(data.briefing.lines.slice(briefingPage * 50, briefingPage * 50 + 50), [{ key: 'ticketId', label: 'Ticket' }, { key: 'kind', label: 'Événement observé' }, { key: 'message', label: 'Détail' }]), pager(briefingPage, 50, data.briefing.lines.length, value => { briefingPage = value; render(); })); render(); body.replaceChildren(note(data.briefing.summary), rows);
    } else if (active === 'tours') {
      body.replaceChildren(note('Tournées du jour attribuées à l’identité sélectionnée et tournées sans technicien. En l’absence d’identité choisie, toutes les tournées du jour sont visibles.'), dataTable(data.tours, [{ key: 'name', label: 'Tournée', render: row => button(row.name, () => ctx.navigate('tours', { tourId: row.tourId })) }, { key: 'state', label: 'État', render: row => ({ draft: 'Brouillon', ready: 'Prête', done: 'Terminée' }[row.state] || row.state) }, { key: 'startTime', label: 'Début' }, { key: 'endTime', label: 'Fin' }, { key: 'ticketIds', label: 'Tickets', render: row => row.ticketIds.join(', ') }]), button('Ouvrir les tournées', () => ctx.navigate('tours')));
    } else if (active === 'templates') {
      const choice = select([{ value: '', label: 'Nouveau modèle' }, ...Object.keys(data.templates).map(value => ({ value, label: value }))], ''); const name = input('', { maxLength: 100 }); const lines = textArea('', 20000, 12);
      choice.addEventListener('change', () => { name.value = choice.value; lines.value = (data.templates[choice.value] || []).join('\n'); });
      body.replaceChildren(field('Modèle enregistré', choice), field('Nom du modèle', name), field('Une action par ligne (40 maximum)', lines), toolbar(button('Enregistrer le modèle', run(ctx, async () => { await call(ctx, 'workplace.template.save', { name: name.value, items: lines.value.split(/\r?\n/).filter(Boolean) }); await load(); ctx.notify('Modèle enregistré.'); }), { primary: true }), button('Supprimer ce modèle…', run(ctx, async () => { if (!choice.value || !await confirm('Supprimer le modèle ?', choice.value, 'Supprimer')) return; await call(ctx, 'workplace.template.remove', { name: choice.value }); await load(); }), { danger: true })));
    } else {
      const enabled = checkbox(data.desktopReminders, 'Afficher une notification Windows pour mes rappels');
      enabled.control.addEventListener('change', run(ctx, async () => { await call(ctx, 'workplace.preferences.save', { desktopReminders: enabled.control.checked }); data.desktopReminders = enabled.control.checked; ctx.notify('Préférence de rappels enregistrée.'); }));
      body.replaceChildren(enabled.element, note('Pendant l’ouverture de GLPI Pilot, les rappels restent visibles dans cette liste. Les notifications affichent uniquement un nombre. Les plages de silence et le verrouillage de session suspendent l’affichage sans consommer les rappels.'), button('Vérifier les rappels maintenant', run(ctx, async () => { const result = await call(ctx, 'workplace.reminders.check'); ctx.notify(`${result.count} rappel(s) à traiter` + (result.notified ? ' · notification affichée.' : result.deferred ? ' · notification différée.' : '.')); })));
    }
  }
  ctx.root.replaceChildren(heading('Priorités', 'File personnelle, rappels et changements depuis la précédente session.'), intro, content);
  scope.addEventListener('change', run(ctx, async () => { page = 0; await saveView(); await load(); }));
  search.addEventListener('keydown', e => { if (e.key === 'Enter') run(ctx, async () => { page = 0; await saveView(); await load(); })(); });
  await load();
  const restored = currentData.rows.find(row => row.ticketKey === prefs.daySelectedKey);
  if (restored && active === 'list') await choose(restored);
  const unsubscribe = ctx.api.on('tours.changed', () => run(ctx, load)());
  return () => { disposed = true; unsubscribe(); };
}

export async function renderEnrichment(ctx) {
  if(fileSourceUnavailable(ctx))return;
  let queue = await call(ctx, 'workplace.enrichment.get'); let page = 0; let selected = ''; let running = false; let controller; let disposed = false;
  const title = input(queue.label, { maxLength: 1000 }); const limit = input(String(queue.limit), { type: 'number', min: 1, max: 100 });
  const status = el('div', { class: 'work-job-progress', 'aria-live': 'polite' }); const actions = el('div'); const list = el('div');
  const update = async args => { queue = await call(ctx, 'workplace.enrichment.update', { label: title.value, limit: Number(limit.value), ...args }); draw(); };
  function drawActions() {
    actions.replaceChildren(toolbar(field('Nom de la file', title), field('Lectures par lancement (1 à 100)', limit),
      button('Enregistrer les réglages', run(ctx, () => update({})), { disabled: running }),
      button('Lire les tickets restants', run(ctx, launch), { primary: true, disabled: running || queue.total === 0 }),
      button('Annuler la lecture', () => controller?.abort(), { disabled: !running }),
      button('Mettre en tête', run(ctx, () => update({ priorityKey: selected })), { disabled: running || !selected }),
      button('Retirer de la file', run(ctx, () => update({ removeKey: selected })), { disabled: running || !selected }),
      button('Réinitialiser pour relire…', run(ctx, async () => { if (await confirm('Relire volontairement cette file ?', 'Les résultats datés de la file seront remis à zéro. Les données historiques et les notes resteront conservées.', 'Réinitialiser la file')) await update({ reset: true, confirmed: true }); }), { disabled: running })));
  }
  function draw() {
    if (disposed) return; drawActions();
    const rows = queue.rows.slice(page * 50, page * 50 + 50);
    list.replaceChildren(dataTable(rows, [{ key: 'order', label: 'Ordre' }, { key: 'id', label: 'Ticket', render: row => ticketButton(row.id, run(ctx, async () => { const result = await call(ctx, 'workplace.enrichment.open', { ticketKey: row.ticketKey }); ctx.navigate('tickets', { ticketKey: result.ticketKey }); }), { disabled: running }) }, { key: 'state', label: 'Lecture', render: row => row.outcome?.state || 'Non lu' }, { key: 'observedStatus', label: 'Statut observé', render: row => row.outcome?.observedStatus || 'Inconnu' }, { key: 'readAt', label: 'Lu le', render: row => date(row.outcome?.readAt) }, { key: 'sections', label: 'Rubriques', render: row => row.outcome?.sections ?? '—' }, { key: 'message', label: 'Détail', render: row => row.outcome?.message || 'Aucune conclusion avant lecture.' }], { key: 'ticketKey', selected, onSelect: row => { selected = row.ticketKey; drawActions(); } }), pager(page, 50, queue.total, value => { page = value; draw(); }));
  }
  async function launch() {
    await update({}); controller = new AbortController(); const abort = () => controller.abort(); ctx.signal?.addEventListener('abort', abort, { once: true }); running = true; drawActions();
    status.replaceChildren(note('Lecture séquentielle des tickets encore sans résultat réussi…'));
    try {
      const result = await ctx.api.call('workplace.enrichment.run', {}, { signal: controller.signal }); queue = result.queue;
      status.replaceChildren(note(result.interrupted ? 'Lecture interrompue. Les tickets non lus restent d’état inconnu.' : `${result.attempted} lecture(s) tentée(s). Les résultats portent leur propre date d’observation.`));
    } catch (error) {
      if (error.name === 'AbortError') status.replaceChildren(note('Annulation demandée. Les observations terminées sont conservées.'));
      else { status.replaceChildren(note('Lecture arrêtée : ' + error.message)); message(ctx, error); }
    } finally {
      running = false; ctx.signal?.removeEventListener('abort', abort);
      if (!disposed && !ctx.signal?.aborted) { queue = await call(ctx, 'workplace.enrichment.get'); draw(); }
    }
  }
  const unsubscribe = ctx.api.on('workplace.enrichment.progress', data => {
    const row = queue.rows.find(row => row.ticketKey === data.ticketKey); if (row) row.outcome = data.outcome;
    status.replaceChildren(note(`${data.completed} / ${data.total} ticket(s) lus avec succès. État observé séparément du relevé et des archives.`)); draw();
  });
  ctx.root.replaceChildren(heading('Lectures ciblées', 'Préparez une sélection depuis le relevé ou l’historique, puis choisissez explicitement de la lire.'),
    note('La restauration d’une file ne lance aucune lecture. Un prochain lancement reprend les candidats sans lecture réussie. Un statut récemment relu ne réécrit jamais une comparaison historique.'), actions, status, list);
  draw(); return () => { disposed = true; controller?.abort(); unsubscribe(); };
}
