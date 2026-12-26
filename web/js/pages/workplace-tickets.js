import { el, replaceChildren, button, card, toolbar, input, select, field, table, dialog, confirm, badge, empty, isSimulation, fileSourceUnavailable } from '../ui.js';
import { call, run, message, note, pre, date, dataTable, pager, ticketButton, checkbox, textArea, toLocalInput, toIso } from './workplace-common.js';
import { renderDraft, renderActions, renderInsights } from './workplace-actions.js';
import { openLibraryPrecedents } from '../library-ticket.js';
import { publishSharedOperation } from './shared-operations.js';
import { mountMap } from './maps.js';
import { searchForTools, searchToolParams } from '../ticket-search-context.js';
import { createTicketLiveRead } from './ticket-live-read.js';
import { ticketCacheIndicator, ticketCacheDates } from './ticket-cache-ui.js';
import { ticketNumber, sameTicketNumber } from '../ticket-number.js';
import { autosave, forgetPersonal, pendingPersonal, rememberPersonal, savedAt } from '../ticket-drafts.js';

export async function renderTickets(ctx) {
  const { renderTicketsWorkspace } = await import('./tickets-workspace.js');
  return renderTicketsWorkspace(ctx, { resumeActive: true });
}

// The full-page ticket combines source facts, collected observations and
// a dedicated personal follow-up area. Specialist tools open in context.
export async function renderTicketReader(ctx, { openingSignal, onTicketOpened, onTicketCacheChanged, onSourceChanged, onTicketClosed } = {}) {
  if(fileSourceUnavailable(ctx,{allowCachedDetails:true}))return;
  const simulation = isSimulation(ctx.state.session);
  let state = await call(ctx, 'workplace.get'), current = null, source = null, opened = null;
  let personal = null, tool = null, disposed = false, version = 0, mapController = null;
  let readStatus = 'idle', readError = null, readIndicator = null;
  let readSuspended = false, openingTicket = false, localLookup = null;
  let applyingRead = null;
  const reader = el('section', { class: 'work-ticket-reader tickets-working-panel', 'aria-label': 'Lecture du ticket' });
  ctx.root.replaceChildren(reader);
  function paintReadStatus() {
    if (!readIndicator) return;
    // No scanner for unavailable sources. Keep its geometry while editing so
    // a focus change cannot move the button between pointer-down and click.
    readIndicator.hidden = simulation || ctx.state.session?.cachedSource || !current?.canRead || ['idle', 'unavailable'].includes(readStatus);
    readIndicator.dataset.state = readStatus;
    const labels = {
      paused: 'Actualisation en pause',
      waiting: (current?.cache?.hasContent ?? current?.loaded)
        ? 'Copie disponible · vérification dans un instant' : 'Lecture de la fiche dans un instant',
      reading: 'Lecture fraîche de la fiche GLPI…',
      fresh: 'Dernière lecture · ' + date(current?.cache?.readAt || current?.readAt),
      error: 'Lecture indisponible · dernière observation conservée'
    };
    readIndicator.querySelector('.ticket-live-read-text').textContent = labels[readStatus] || '';
    readIndicator.title = readStatus === 'error' ? readError?.message || 'Relance manuelle disponible.' : labels[readStatus] || '';
  }
  function showReadStatus(status, error = null) {
    readStatus = status; readError = error;
    paintReadStatus();
  }
  const liveRead = createTicketLiveRead({
    onState: showReadStatus,
    read: async (ticketKey, signal, { automatic = false } = {}) => {
      const generation = version;
      const updated = await ctx.api.call('workplace.ticket.read', { ticketKey, automatic },
        { signal: ctx.signal ? AbortSignal.any([ctx.signal, signal]) : signal });
      if (disposed || signal.aborted || generation !== version || current?.personal.key !== ticketKey) return;
      // A note typed during the reading is saved after GLPI has answered: keep it, not the older copy that came with the answer.
      const known = current.personal;
      personal?.remember();
      await personal?.dispose();
      if (current?.personal.key === ticketKey && current.personal !== known) updated.personal = current.personal;
      if (disposed || signal.aborted || generation !== version || current?.personal.key !== ticketKey) return;
      const applying = { ticketKey, generation }; applyingRead = applying;
      try {
        current = updated;
        await draw();
        if (!disposed && !signal.aborted && generation === version && current?.personal.key === ticketKey)
          onTicketCacheChanged?.(updated, opened);
      } finally { if (applyingRead === applying) applyingRead = null; }
      return updated;
    }
  });
  ctx.signal?.addEventListener('abort', () => liveRead.cancel(), { once: true });
  const eligibleForLiveRead = ticket => !simulation && !!ticket?.canRead && !ctx.state.session?.cachedSource;
  const editing = () => reader.contains(document.activeElement)
    && document.activeElement?.matches('input,textarea,select,[contenteditable=true]');
  function resumeLiveRead() {
    if (disposed || readSuspended || openingTicket || !current || ctx.signal?.aborted) return;
    if (tool || localLookup || editing() || document.querySelector('dialog[open]')) {
      liveRead.cancel(); showReadStatus('paused'); return;
    }
    // Applying a successful read can move focus and mark the cache unchanged.
    // Let that active result finish; explicit editor/navigation pauses still win.
    const eligible = eligibleForLiveRead(current);
    if (eligible && applyingRead?.ticketKey === current.personal.key && applyingRead.generation === version) return;
    liveRead.schedule(current.personal.key, eligible && current.cache?.autoRead !== false, current.cache?.sourceToken);
  }
  function pauseForEditor(event) {
    if (disposed || !current) return;
    if (event.type === 'pilot:editor' ? event.detail : editing()) {
      liveRead.cancel(); showReadStatus('paused');
    } else queueMicrotask(resumeLiveRead);
  }
  // A read must not replace an editor, an open dialog, or the button waiting for
  // a local cache lookup. Pauses end only in the still-visible, current reader.
  window.addEventListener('pilot:editor', pauseForEditor, { signal: ctx.signal });
  reader.addEventListener('focusin', pauseForEditor);
  reader.addEventListener('focusout', () => queueMicrotask(resumeLiveRead));
  function cancelLocalLookup() {
    const previous = localLookup; localLookup = null;
    if (previous) { previous.controller.abort(); previous.modal?.close(); }
  }
  async function showPrecedents(event) {
    if (localLookup || !current || disposed) return;
    const ticket = current, generation = version;
    const lookup = { controller: new AbortController(), modal: null };
    localLookup = lookup; liveRead.cancel(); showReadStatus('paused');
    const release = () => {
      if (localLookup !== lookup) return;
      localLookup = null;
      if (version === generation && current?.personal.key === ticket.personal.key) resumeLiveRead();
    };
    try {
      const signal = ctx.signal ? AbortSignal.any([ctx.signal, lookup.controller.signal]) : lookup.controller.signal;
      const modal = await openLibraryPrecedents({ api: ctx.api, signal, state: ctx.state, navigate: ctx.navigate },
        { id: ticket.personal.id, url: ticket.personal.url }, { returnFocus: event.currentTarget });
      lookup.modal = modal;
      if (signal.aborted || disposed || version !== generation || localLookup !== lookup) { modal?.close(); release(); return; }
      if (modal?.element.isConnected) modal.element.addEventListener('pilot:closed', release, { once: true });
      else release();
    } catch (error) { release(); throw error; }
  }
  const savePosition = async (ticket, patch = {}) => {
    ticket.personal.readingPosition = { ...ticket.personal.readingPosition, pageIndex: 0, ...patch };
    await ctx.api.call('workplace.ticket.position', { ticketKey: ticket.personal.key, position: ticket.personal.readingPosition });
  };
  async function closeTool() {
    if (!tool) return;
    const closing = tool; await closing.close(); if (tool === closing) tool = null;
  }
  async function readSource(args) {
    if (args?.rowIndex == null) return null;
    const data = await call(ctx, 'records.list', { revision: ctx.state.session.revision, indices: [args.rowIndex], limit: 1 });
    return data.rows[0] ? { headers: data.headers, row: data.rows[0], revision: data.revision } : null;
  }
  async function open(args, opening = ctx.signal) {
    const generation = ++version; openingTicket = true; readSuspended = false;
    cancelLocalLookup(); liveRead.cancel(); showReadStatus('idle');
    try {
      await closeTool(); await personal?.dispose(); personal = null;
      const ticket = await call(ctx, 'workplace.ticket.open', args, { signal: opening });
      // The number asked for is the only proof the person has. A row that moved
      // under the same position must never be shown in its place.
      if (ticketNumber(args.ticketId) && !sameTicketNumber(args.ticketId, ticket.listedNumber || ticket.personal.id))
        throw new Error('La liste a changé pendant l’ouverture. Relancez la recherche.');
      // The list may have been refreshed since the click: keep the row that holds this number now.
      if (ticket.listedNumber) args = { ...args, rowIndex: ticket.rowIndex ?? undefined, revision: ticket.revision };
      const next = await call(ctx, 'workplace.get'), row = await readSource(args);
      if (disposed || ctx.signal?.aborted || generation !== version) return;
      current = ticket; state = next; opened = args; source = row;
    } catch (error) {
      if (!disposed && generation === version) {
        openingTicket = false;
        // Redrawn for a later return, without waiting: its journal can queue behind the operation that was just given up.
        if (current) void draw().catch(() => {});
      }
      throw error;
    }
    await draw();
    if (disposed || generation !== version) return;
    openingTicket = false;
    onTicketOpened?.(current, args);
    if (args.section === 'personal') focusPersonal();
    else if (args.section && args.section !== 'reader') await openTool(args.section);
    if (!disposed && generation === version) resumeLiveRead();
  }
  function focusPersonal() {
    const control = reader.querySelector('.tickets-personal textarea');
    if (control) { control.scrollIntoView({ block: 'nearest' }); control.focus({ preventScroll: true }); }
  }
  function sourceFacts(ticket) {
    const body = el('div', { class: 'tickets-source-facts' });
    if (!source) { body.append(note('Dossier conservé. Les notes personnelles ne modifient pas les valeurs du relevé.')); return body; }
    const normalize = value => String(value).normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('fr').replace(/[^a-z0-9]+/g, ' ').trim();
    const wanted = [['Statut', 'État'], ['Priorité'], ['Attribué à - Technicien', 'Technicien'], ['Attribué à - Groupe de techniciens', 'Groupe'], ['Catégorie'], ["Date d'ouverture", 'Date d’ouverture']];
    for (const names of wanted) {
      const index = source.headers.findIndex(header => names.some(name => normalize(header) === normalize(name)));
      if (index >= 0) body.append(el('div', {}, el('span', { text: source.headers[index] }), el('strong', { text: source.row.cells[index] || 'Non renseigné' })));
    }
    const descriptionHeader=ctx.state.settings.dashboard?.columnMappings?.description;
    const mappedDescription=descriptionHeader?source.headers.indexOf(descriptionHeader):-1;
    const description=mappedDescription>=0?mappedDescription:source.headers.findIndex(header=>['description','contenu','description de la demande'].includes(normalize(header)));
    const frozen = source;
    if(description>=0)body.append(el('section',{class:'tickets-request-description'},el('h3',{text:'Description de la demande'}),
      el('p',{text:source.row.cells[description]||'Non renseignée dans le relevé.'}),
      button('Lire la description complète',run(ctx,async()=>{const cell=await call(ctx,'records.cell',{revision:frozen.revision,row:frozen.row.index,column:description});dialog(cell.header,pre(cell.raw));}),{icon:'search'})));
    body.append(button('Toutes les données du relevé', () => {
      const content = dataTable(frozen.headers.map((name, index) => ({ name, index, value: frozen.row.cells[index] || '—' })), [
        { key: 'name', label: 'Champ' }, { label: 'Valeur source', render: row => el('div', {}, pre(row.value), button('Lire la valeur complète', run(ctx, async () => {
          const cell = await call(ctx, 'records.cell', { revision: frozen.revision, row: frozen.row.index, column: row.index });
          dialog(cell.header, pre(cell.raw), [{ label: 'Copier', action: () => ctx.api.call('app.copy', { text: cell.raw }) }]);
        }))) }]);
      dialog(`Ticket ${ticket.personal.id} · données source`, content);
    }, { icon: 'table' }));
    return body;
  }
  function compareIncidents(ticket) {
    const choices = state.openTickets.filter(p => p.key !== ticket.personal.key).map(p => ({ value: p.key, label: '#' + p.id + ' · ' + p.title }));
    if (!choices.length) throw new Error('Ouvrez et lisez un deuxième ticket avant de comparer.');
    const selected = select(choices, choices[0].value), result = el('div');
    const compare = run(ctx, async () => {
      result.replaceChildren();
      const { left, right } = await call(ctx, 'workplace.ticket.compare', { ticketKey: ticket.personal.key, otherKey: selected.value });
      if (right.id !== state.openTickets.find(t => t.key === selected.value)?.id) return;
      const labels = { title: 'Incident', product: 'Produit et version', versions: 'Versions citées dans les champs ou le texte', symptoms: 'Symptômes', actions: 'Actions récentes', result: 'Résultat', updated: 'Mise à jour GLPI', documents: 'Pièces observées', readAt: 'Dernière lecture' };
      result.replaceChildren(...(left.versions && right.versions && left.versions.toLocaleLowerCase() !== right.versions.toLocaleLowerCase()
        ? [el('p', { class: 'notice warning', text: 'Les versions citées diffèrent. Vérifiez la compatibilité de la résolution et ses justificatifs.' })] : []),
        dataTable(Object.entries(labels).map(([key, label]) => ({ key, label })), [{ key: 'label', label: 'Champ' },
        ...[left, right].map(side => ({ label: '#' + side.id, render: row => pre(row.key === 'readAt' ? date(side.readAt) : side[row.key] || 'Non observé') }))]));
    });
    dialog('Comparer deux incidents', el('div', {}, field('Autre ticket ouvert récemment', selected), note('Rubriques disponibles et quatre dernières actions par dossier. Les pièces ne sont pas téléchargées.'), result));
    selected.onchange = compare; void compare();
  }
  function unread(ticket) {
    const delta = ticket.unread;
    if (!delta?.count) return null;
    const jump = row => run(ctx, async () => {
      await savePosition(ticket, { sectionKey: row.key, rowIndex: row.index, search: '', type: '', author: '', from: null, to: null, scrollOffset: 0 });
      await openTool('reader');
    });
    return el('section', {}, toolbar(badge(delta.count + ' élément(s) nouveaux ou modifiés depuis le ' + date(ticket.changes.previousReadAt), 'info'),
      button('Premier élément non lu', jump(delta.rows[0]))),
      el('details', {}, el('summary', { text: 'Suivis, priorités et échéances · ' + delta.rows.length + ' affichés' }),
        ...delta.rows.map(row => button(row.label + ' · ' + row.text, jump(row)))),
      !ticket.changes.rowComparisonComplete ? note('Comparaison partielle des rubriques relues.') : null);
  }
  async function journal(ticket) {
    const section = ticket.sections?.find(value => value.kind === 'timeline');
    const body = el('div', { class: 'tickets-journal' });
    const heading = el('div', { class: 'tickets-panel-section-title' }, el('h3', { text: 'Journal recueilli' }),
      button('Consulter les observations', () => openTool('reader'), { icon: 'search', disabled: !ticket.loaded, attributes: { 'aria-haspopup': 'dialog' } }));
    body.append(heading);
    if (!section) { body.append(note(ticket.loaded ? 'Aucun suivi ou tâche recueilli dans les rubriques lues.' : ctx.state.session?.cachedSource ? 'Aucune rubrique détaillée conservée pour ce ticket. Les données du relevé restent disponibles ci-dessus.' : 'La fiche n’a pas encore été lue. Actualisez-la explicitement pour recueillir ses rubriques.')); return body; }
    const result = await call(ctx, 'workplace.ticket.section', { ticketKey: ticket.personal.key, sectionIndex: section.index, page: 0 });
    for (const row of result.rows.slice(0, 4)) body.append(el('article', { class: 'tickets-journal-event' },
      toolbar(badge(row.values[0] || 'Événement'), row.withheld ? badge(row.withheld, 'warning') : null, el('small', { text: row.values[1] || 'Date non renseignée' })),
      el('strong', { text: row.values[2] || 'Auteur non renseigné' }), el('p', { text: (row.values[3] || row.values.join(' · ')).slice(0, 420) }),
      /suivi|followup/i.test(row.values[0]) ? button('Préparer un rappel local', () => personal?.promise(row)) : null,
      (row.values[3] || '').length > 420 || row.truncatedColumns?.length ? button('Lire le texte complet', run(ctx, async () => {
        const cell = await call(ctx, 'workplace.ticket.cell', { ticketKey: ticket.personal.key, sectionIndex: section.index, rowIndex: row.index, columnIndex: Math.min(3, result.headers.length - 1), readAt: result.readAt });
        dialog(cell.section + ' · ' + cell.header, pre(cell.text));
      })) : null));
    if (result.total > 4) body.append(note(`${result.total} événements dans cette rubrique · les quatre premiers sont affichés.`));
    if (!result.complete) body.append(note('Couverture de cette rubrique partielle ou non confirmée.'));
    return body;
  }
  const cacheFor = ticket => ticket.cache || { readAt: ticket.readAt };
  function paintCache() {
    if (disposed || !current) return;
    const heading = reader.querySelector('.tickets-panel-heading');
    heading?.querySelector('.ticket-cache-indicator')?.replaceWith(ticketCacheIndicator(cacheFor(current)));
    heading?.querySelector('.ticket-cache-dates')?.replaceWith(ticketCacheDates(cacheFor(current)));
    paintReadStatus();
    onTicketCacheChanged?.(current, opened);
  }
  async function draw() {
    const ticket = current, generation = version;
    const refresh = run(ctx, () => liveRead.refresh(ticket.personal.key, current?.cache?.sourceToken));
    const facts = sourceFacts(ticket), journalHost = el('div'), planningHost=el('section',{class:'tickets-plan-links',hidden:true,'aria-label':'Interventions liées au ticket'});
    const mapHost = el('div', { class: 'tickets-map-host' });
    const mapDisclosure=el('details',{class:'tickets-context-map'},el('summary',{text:'Aperçu de la localisation'}),mapHost);
    let mapLoading=false;
    readIndicator = el('div', { class: 'ticket-live-read', role: 'status', 'aria-live': 'polite', dataset: { state: readStatus } },
      el('span', { class: 'ticket-live-read-track', 'aria-hidden': 'true' }, el('span', { class: 'ticket-live-read-sweep' })),
      el('span', { class: 'ticket-live-read-text' }));
    personal = ticketPersonalEditor(ctx, ticket.personal, state.checklistTemplates, value => { if (current?.personal.key === ticket.personal.key) current.personal = value; }, () => { current = null; onTicketClosed?.(); });
    replaceChildren(reader,
      el('header', { class: 'work-ticket-heading tickets-panel-heading' },
        toolbar(badge(`#${ticket.personal.id}`, 'info'), badge(simulation ? 'Simulation locale' : ctx.state.session?.cachedSource ? 'Contenu local · hors connexion' : ticket.loaded ? 'Observation datée' : 'Lecture à demander')),
        el('div', { class: 'tickets-cache-heading' },
          el('h2', { text: `#${ticket.personal.id} · ${ticket.title || ticket.personal.title}` }), ticketCacheIndicator(cacheFor(ticket))),
        ticketCacheDates(cacheFor(ticket)),
        readIndicator,
        toolbar(button('Actualiser la fiche', refresh, { icon: 'refresh', disabled: !ticket.canRead }),
          button(simulation ? 'Afficher la fiche simulée' : 'Afficher dans GLPI', run(ctx, async () => { await call(ctx, 'workplace.ticket.browser', { ticketKey: ticket.personal.key }); if (simulation) await refresh(); }), { disabled: !ticket.canRead }))),
      ticket.outsideList ? note('Ce ticket n’est pas dans la liste affichée.') : null, unread(ticket), !ticket.canRead ? note(ticket.readReason) : null, ...(ticket.warnings || []).map(note), facts,
      el('div', { class: 'tickets-actionbar' }, button('Planifier', () => ctx.navigate('interventions', {plan:true,ticketKey:ticket.personal.key}), {icon:'calendar'}), button('Notes et rappels', focusPersonal, { icon: 'log' }),
        button('Enquêter', () => ctx.navigate('assistant', { ticket: { id: ticket.personal.id, title: ticket.title || ticket.personal.title, url: ticket.personal.url } }), { icon: 'spark', title: 'Chercher les gestes qui ont déjà réglé ce problème' }),
        button('Brouillon de suivi', () => openTool('draft'), { icon: 'log', attributes: { 'aria-haspopup': 'dialog' } }), button('Répondre', () => openTool('reply'), { icon: 'arrow', primary: true, disabled: !!ctx.state.session?.cachedSource, title: ctx.state.session?.cachedSource ? 'Répondre nécessite une connexion à GLPI ; le brouillon reste disponible.' : '', attributes: { 'aria-haspopup': 'dialog' } }),
        button('Actions assistées', () => openTool('actions'), { icon: 'check', disabled: !!ctx.state.session?.cachedSource, title: ctx.state.session?.cachedSource ? 'Les actions GLPI nécessitent une connexion ; les brouillons et notes restent disponibles.' : '', attributes: { 'aria-haspopup': 'dialog' } }),
        button('Autres outils', moreTools, { icon: 'settings' }),
        button('Comparer les incidents', run(ctx, () => compareIncidents(ticket)), { disabled: !ticket.loaded }),
        button('Voir sur la carte', run(ctx, async () => {
          const params=searchToolParams(ctx.state,{tab:'map',ticketMap:true});
          const ticketSearch=params.ticketSearch;if(ticketSearch)delete ticketSearch.selectedRows;
          const model = await ctx.api.call('maps.workspace.get', ticketSearch ? { ticketSearch } : {});
          const focused = await ctx.api.call('maps.workspace.search', { token: model.token, ...(opened?.rowIndex!=null?{rowIndex:opened.rowIndex}:{}) });
          await ctx.navigate('interventions', { ...params,ticketSearch,
            ...(focused.focusedPlaceKey?{mapPlaceKey:focused.focusedPlaceKey}:{}),mapFocusRow:focused.focusedRow });
        }), { icon: 'map' }),
        button('Ajouter à la tournée', () => ctx.navigate('interventions', searchToolParams(ctx.state, { tab: 'tours', rows: [opened?.rowIndex], revision: ctx.state.session?.revision })), { icon: 'route' })),
      button('Chercher des solutions similaires', run(ctx, showPrecedents), { icon: 'search' }),
      mapDisclosure,
      planningHost, el('div',{class:'tickets-detail-content'},journalHost,personal.element));
    paintReadStatus();
    mapController?.dispose?.(); mapController = null;
    const mapGeneration = version;
    mapDisclosure.addEventListener('toggle',async()=>{
      if(!mapDisclosure.open||mapLoading||mapController)return;
      mapLoading=true;
      try {
        const ticketSearch=searchForTools(ctx.state);if(ticketSearch)delete ticketSearch.selectedRows;
        const model=await ctx.api.call('maps.workspace.get',ticketSearch?{ticketSearch}:{});
        if(disposed||version!==mapGeneration||current?.personal.key!==ticket.personal.key)return;
        mapHost.replaceChildren();mapController=mountMap(ctx,model,mapHost,{});
      } catch(error){if(!disposed&&version===mapGeneration)mapHost.replaceChildren(empty('Carte indisponible',error.message));}
      finally{mapLoading=false;}
    });
    if(ctx.state.capabilities?.includes('calendar.forTicket'))void call(ctx,'calendar.forTicket',{ticketKey:ticket.personal.key}).then(planning=>{
      if(disposed||generation!==version||current?.personal.key!==ticket.personal.key)return;
      const rows=[...(planning.upcoming||[]),...(planning.past||[])];
      planningHost.hidden=false;
      replaceChildren(planningHost,el('header',{},el('h3',{text:'Interventions liées'}),button('Planifier',()=>ctx.navigate('interventions',{plan:true,ticketKey:ticket.personal.key}),{icon:'calendar'})),
        ...rows.map(item=>el('article',{class:'tickets-plan-link'},el('div',{},el('strong',{text:item.title}),el('small',{text:`${String(item.startLocal).replace('T',' ')} · ${item.state==='done'?'Effectuée':item.state==='cancelled'?'Annulée':'Prévue'}${item.location?' · '+item.location:''}`})),
          button('Ouvrir',()=>ctx.navigate('interventions',{eventId:item.interventionId,interventionId:item.interventionId,occurrenceKey:item.key,date:item.startLocal?.slice(0,10)}),{icon:'calendar'}))),
        rows.length?el('small',{class:'help',text:`${planning.total} occurrence(s) dans la période consultée. L’état d’une intervention est indépendant de celui du ticket.`}):el('p',{class:'help',text:'Aucune intervention dans la période consultée. Plusieurs passages peuvent être associés au même ticket.'}));
    }).catch(reason=>{if(!disposed&&reason.name!=='AbortError'){planningHost.hidden=false;planningHost.replaceChildren(el('p',{class:'help',text:'Planning du ticket : '+reason.message}));}});
    const content = await journal(ticket);
    if (!disposed && generation === version && current?.personal.key === ticket.personal.key) journalHost.replaceChildren(content);
  }
  function moreTools() {
    let modal; const item = (label, key) => button(label, () => { modal.close(); return openTool(key); });
    modal = dialog('Outils du ticket', el('div', { class: 'tickets-tools-menu' },
      item('Synthèse des observations', 'summary'), item('Chercher dans les rubriques', 'search'), item('Passation', 'handover'),
      item('Rapprochements', 'intelligence'), item('Planification et relations', 'insights')));
  }
  async function openTool(kind) {
    if (!current) return;
    if (['actions', 'reply'].includes(kind) && ctx.state.session?.cachedSource) { ctx.notify('Les actions GLPI nécessitent une connexion. Les contenus conservés, brouillons et notes restent disponibles.', 'info'); return; }
    if (kind === 'personal') { focusPersonal(); return; }
    personal?.remember(); await closeTool();
    const ticket = current, titles = { reader: 'Observations du ticket', summary: 'Synthèse du ticket', search: 'Rechercher dans le ticket', handover: 'Passation du ticket', intelligence: 'Rapprochements', insights: 'Planification et relations', draft: 'Brouillon de suivi', actions: 'Actions assistées', reply: 'Répondre au ticket ' + ticket.personal.id };
    if (!titles[kind]) return;
    // A tool may contain edits. Never let a delayed/background refresh replace
    // the ticket beneath it; resume only after the same ticket's tool closes.
    liveRead.cancel(); showReadStatus('paused');
    const openingVersion = version;
    const content = el('div', { class: 'work-reader-body tickets-tool-content' }), modal = dialog(titles[kind], content);
    modal.element.classList.add('tickets-tool-modal');
    const nativeClose = modal.close;
    const record = { modal, cleanup: null, ready: null, finishing: null, closing: null,
      finish() {
        return this.finishing ||= Promise.resolve(this.ready).catch(() => {}).then(async () => { await this.cleanup?.(); this.cleanup = null; })
          .catch(error => { this.finishing = null; throw error; });
      },
      close() {
        if (this.closing) return this.closing;
        content.inert = true;
        return this.closing = this.finish().then(() => {
          nativeClose();
          if (tool === record) {
            tool = null;
            if (!disposed && version === openingVersion && current?.personal.key === ticket.personal.key && !ctx.signal?.aborted)
              resumeLiveRead();
          }
        })
          .catch(error => { content.inert = false; this.closing = null; throw error; });
      }
    };
    modal.close = () => record.close(); tool = record;
    const requestClose = event => { event.preventDefault(); event.stopImmediatePropagation(); void record.close().catch(error => message(ctx, error)); };
    modal.element.querySelector(':scope > .modal-heading button')?.addEventListener('click', requestClose, { capture: true });
    modal.element.addEventListener('cancel', requestClose, { capture: true });
    record.ready = (async () => {
      const persist = patch => savePosition(ticket, patch);
      if (kind === 'reader') record.cleanup = await renderSections(ctx, content, ticket, state, persist, async updated => {
        if (current?.personal.key === ticket.personal.key) { current = updated; await closeTool(); await personal?.dispose(); await draw(); if (current?.personal.key === ticket.personal.key) onTicketCacheChanged?.(updated, opened); }
      }, row => personal?.promise(row));
      else if (kind === 'draft') record.cleanup = await renderDraft(ctx, content, ticket);
      else if (kind === 'actions' || kind === 'reply') record.cleanup = await renderActions(ctx, content, ticket, async updated => {
        if (disposed || current?.personal.key !== updated.personal.key) return;
        current = updated; await onSourceChanged?.(updated); source = await readSource(opened);
        const facts = reader.querySelector('.tickets-source-facts'); if (facts) facts.replaceWith(sourceFacts(updated));
        paintCache();
      }, { reply: kind === 'reply' });
      else if (kind === 'insights') await renderInsights(ctx, content, ticket);
      else if (kind === 'intelligence') await renderIntelligence(ctx, content, ticket, persist);
      else if (kind === 'summary') content.replaceChildren(dataTable((ticket.summary || []).map(row => ({ label: row[0], value: row[1] })), [{ key: 'label', label: 'Élément' }, { key: 'value', label: 'Observation', render: row => pre(row.value) }]));
      else if (kind === 'handover') { const result = await call(ctx, 'workplace.ticket.handover', { ticketKey: ticket.personal.key }); content.replaceChildren(pre(result.text), button('Copier la passation', run(ctx, async () => { await call(ctx, 'workplace.ticket.handover', { ticketKey: ticket.personal.key, copy: true }); ctx.notify('Passation copiée.'); }))); }
      else if (kind === 'search') {
        const query = input(ticket.personal.readingPosition?.wholeTicketSearch || '', { maxLength: 500, placeholder: 'Dans les rubriques effectivement lues' }), results = el('div');
        const find = run(ctx, async () => {
          await persist({ wholeTicketSearch: query.value }); const hits = await call(ctx, 'workplace.ticket.search', { ticketKey: ticket.personal.key, search: query.value }); let page = 0;
          const paint = () => results.replaceChildren(note(`${hits.length} résultats · documents joints non indexés.`), dataTable(hits.slice(page * 100, page * 100 + 100), [{ key: 'section', label: 'Rubrique' }, { key: 'text', label: 'Extrait', render: hit => pre(hit.text) }, { label: '', render: hit => button('Voir la rubrique', run(ctx, async () => { await persist({ sectionKey: ticket.sections.find(section => section.index === hit.sectionIndex)?.key || '', rowIndex: hit.rowIndex, search: '', type: '', author: '', from: null, to: null }); await closeTool(); await openTool('reader'); })) }]), pager(page, 100, hits.length, value => { page = value; paint(); })); paint();
        });
        content.replaceChildren(toolbar(query, button('Chercher', find, { primary: true })), results); query.addEventListener('keydown', event => { if (event.key === 'Enter') find(); }); if (query.value) await find();
      }
    })();
    try { await record.ready; } catch (error) { content.replaceChildren(empty('Cet outil n’a pas pu être chargé', error.message)); throw error; }
  }
  if (ctx.params?.rowIndex != null) await open({ ...ctx.params, rowIndex: Number(ctx.params.rowIndex), revision: Number(ctx.params.revision) }, openingSignal);
  else if (ctx.params?.ticketKey || ctx.params?.ticketId) await open({ ...ctx.params }, openingSignal);
  const cleanup = async () => {
    readSuspended = true; cancelLocalLookup(); liveRead.dispose(); window.removeEventListener('pilot:editor', pauseForEditor);
    await closeTool();
    // The editor can stay visible while another ticket's note is retried. Once
    // its last save starts it must not accept text that nobody will read.
    const editor = personal;
    if (editor) {
      editor.element.inert = true;
      try { await editor.dispose(); }
      catch (error) { editor.element.inert = false; throw error; }
    }
    personal = null; mapController?.dispose?.(); mapController = null; disposed = true; version++;
  };
  cleanup.openTicket = open;
  cleanup.ticketKey = () => current?.personal.key;
  cleanup.followSource = async rowIndex => {
    if (!current) return;
    const key = current.personal.key, row = await readSource({ rowIndex });
    if (disposed || current?.personal.key !== key) return;
    source = row; opened = { ...opened, rowIndex: rowIndex ?? undefined, revision: ctx.state.session?.revision };
    reader.querySelector('.tickets-source-facts')?.replaceWith(sourceFacts(current));
  };
  cleanup.pauseLiveRead = () => { readSuspended = true; cancelLocalLookup(); liveRead.cancel(); showReadStatus('paused'); };
  cleanup.resumeLiveRead = () => { readSuspended = false; resumeLiveRead(); };
  return cleanup;
}

function ticketPersonalEditor(ctx, personal, templates, onSaved, onRemoved) {
  const simulation = isSimulation(ctx.state.session);
  const draft = pendingPersonal(ctx.state, personal.key), notes = textArea(draft?.notes ?? personal.notes, 8000, 4);
  const pinned = checkbox(draft?.pinned ?? personal.pinned, 'Épingler ce ticket'), queued = checkbox(draft?.queued ?? personal.queueOrder != null, 'Dans la file personnelle'), offline = checkbox(draft?.offline ?? personal.offline, 'Conserver les rubriques lues hors connexion');
  const reminder = input(toLocalInput(draft?.reminderAt ?? personal.reminderAt), { type: 'datetime-local' }), snooze = input(toLocalInput(draft?.snoozedUntil ?? personal.snoozedUntil), { type: 'datetime-local' }), reason = input(draft?.snoozeReason ?? personal.snoozeReason ?? '', { maxLength: 1200 });
  const checklist = (draft?.checklist || personal.checklist || []).map(item => ({ ...item })), list = el('div', { class: 'work-checklist' }), status = el('span', { class: 'tickets-save-status', text: draft ? 'Non enregistré · nouvel essai à la prochaine frappe' : simulation ? 'Notes privées de simulation' : 'Notes privées sur ce poste' });
  let dirty = !!draft, disposed = false, saving = Promise.resolve();
  const patch = () => ({ ticketKey: personal.key, notes: notes.value, pinned: pinned.control.checked, queued: queued.control.checked, offline: offline.control.checked, checklist: checklist.filter(item => item.text.trim()), reminderAt: toIso(reminder.value), snoozedUntil: toIso(snooze.value), snoozeReason: reason.value });
  const remember = () => dirty ? rememberPersonal(ctx.state, patch(), personal.id) : forgetPersonal(ctx.state, personal.key);
  const save = (announce = false) => {
    timer.cancel(); saving = saving.catch(() => {}).then(async () => {
      if (!dirty && !announce) return;
      const value = patch(), signature = JSON.stringify(value); const result = await ctx.api.call('workplace.personal.save', value);
      if (signature === JSON.stringify(patch())) dirty = false;
      remember();
      onSaved?.(result); if (!disposed) status.textContent = dirty ? 'Modifications en cours…' : savedAt(ctx.state);
      if (announce) ctx.notify(simulation ? 'Travail personnel enregistré dans la simulation.' : 'Travail personnel enregistré.', 'success');
    });
    return saving;
  };
  const refused = error => { remember(); if (!disposed) status.textContent = 'Non enregistré : ' + error.message; ctx.notify('Notes du ticket ' + personal.id + ' non enregistrées : ' + error.message + ' Le texte est gardé.', 'danger'); };
  const timer = autosave(ctx, save, refused);
  const changed = () => { if (disposed) return; dirty = true; status.textContent = 'Modification en attente d’enregistrement…'; remember(); timer.schedule(); };
  const renderList = () => list.replaceChildren(...checklist.map((item, index) => {
    const done = checkbox(item.done, ''); done.control.setAttribute('aria-label', `Terminé : ${item.text}`); const text = input(item.text, { maxLength: 500, 'aria-label': 'Action personnelle' });
    done.control.addEventListener('change', () => { item.done = done.control.checked; changed(); }); text.addEventListener('input', () => { item.text = text.value; changed(); });
    return toolbar(done.element, text, button('Retirer', () => { checklist.splice(index, 1); renderList(); changed(); }));
  })); renderList();
  const template = select(Object.keys(templates || {}).map(name => ({ value: name, label: name })), Object.keys(templates || {})[0] || '');
  const savedContact = note(personal.reminderContact ? personal.reminderContact + ' · ' + personal.reminderZone : '');
  reminder.addEventListener('input', () => { savedContact.textContent = ''; });
  function promise(row) {
    const text = row.values[3] || '', zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    const match = text.toLowerCase().match(/rappell?\w*[^.!?\n]{0,80}?\b(demain|lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche)\b(?:\s+à\s+(\d{1,2})\s*h\s*(\d{2})?)?/);
    const base = row.occurredAt ? new Date(row.occurredAt) : new Date();
    if (match) {
      const day = ['dimanche','lundi','mardi','mercredi','jeudi','vendredi','samedi'].indexOf(match[1]);
      base.setDate(base.getDate() + (day < 0 ? 1 : (day - base.getDay() + 7) % 7 || 7));
      base.setHours(Number(match[2] || 9), Number(match[3] || 0), 0, 0);
    }
    const at = input(match ? toLocalInput(base) : '', { type: 'datetime-local', required: true });
    const contact = input('', { maxLength: 150, required: true });
    const check = checkbox(false, 'Je confirme la personne, la date et le fuseau local ' + zone);
    dialog('Rappel privé de ce suivi', el('div', {}, pre(text.slice(0, 600)),
      note((match ? 'Date proposée depuis ' + (row.occurredAt ? 'la date du suivi' : 'aujourd’hui') + (match[2] ? '.' : ', à 9 h par défaut.') : 'Date à saisir.') + ' Aucune échéance GLPI ne change.'),
      reminder.value ? note('Ce rappel remplacera celui du ' + date(reminder.value) + '.') : null, field('Personne à rappeler', contact), field('Date et heure locales', at), check.element),
      [{ label: 'Enregistrer ce rappel', primary: true, action: run(ctx, async close => {
        if (disposed || !contact.value.trim() || !zone || !check.control.checked || !at.reportValidity() || toLocalInput(at.value) !== at.value || Date.parse(at.value) <= Date.now())
          throw new Error('Vérifiez la personne, une date future valide et le fuseau du poste.');
        await saving;
        const result = await call(ctx, 'workplace.personal.save', { ticketKey: personal.key, reminderAt: toIso(at.value), reminderContact: contact.value.trim(), reminderZone: zone });
        reminder.value = toLocalInput(result.reminderAt); savedContact.textContent = result.reminderContact + ' · ' + result.reminderZone;
        remember(); onSaved?.(result); close(); ctx.notify('Rappel personnel enregistré.');
      }) }]);
  }
  const advanced = el('details', { class: 'tickets-personal-options' }, el('summary', { text: 'Checklist, rappels et conservation' }), list,
    toolbar(button('Ajouter une action', () => { if (checklist.length >= 40) throw new Error('La liste est limitée à 40 actions.'); checklist.push({ text: '', done: false }); renderList(); }), template,
      button('Reprendre le modèle', () => { checklist.splice(0, checklist.length, ...(templates[template.value] || []).map(text => ({ text, done: false }))); renderList(); changed(); })),
    field('Rappel personnel', reminder), savedContact, field('Reporter jusqu’au', snooze), field('Motif du report', reason), offline.element,
    button('Rappel traité', run(ctx, async () => { await call(ctx, 'workplace.personal.save', { ticketKey: personal.key, acknowledge: true }); ctx.notify('Rappel marqué comme traité.'); })),
    button('Retirer le dossier conservé…', run(ctx, async () => { if (!await confirm('Retirer ce dossier ?', 'Les notes, le brouillon, la liste et la copie hors connexion de ce dossier seront retirés. Les reçus d’actions restent conservés.', 'Retirer le dossier')) return; await saving; await call(ctx, 'workplace.personal.remove', { ticketKey: personal.key, confirmed: true }); timer.cancel(); dirty = false; forgetPersonal(ctx.state, personal.key); onRemoved?.(); await ctx.navigate('records'); }), { danger: true }));
  const element = el('section', { class: 'tickets-personal' }, el('div', { class: 'tickets-panel-section-title' }, el('h3', { text: 'Suivi personnel' }), status),
    toolbar(pinned.element, queued.element), field('Notes personnelles', notes), advanced,
    toolbar(button('Enregistrer', () => save(true), { primary: true, icon: 'check' }), button('Enregistrer et partager la note', run(ctx, async () => { await save(); await publishSharedOperation(ctx, 'workspace.publishPersonalNote', { ticketKey: personal.key }); }), { icon: 'users' }), button('Voir le travail partagé', () => ctx.navigate('library', { view: 'team' }))));
  for (const control of [notes, pinned.control, queued.control, offline.control, reminder, snooze, reason]) { control.addEventListener('input', changed); control.addEventListener('change', changed); }
  return { element, save, remember, promise, async dispose() {
    timer.cancel(); await saving.catch(() => {});
    // A refused save does not lock the person on this ticket: the text waits in memory.
    if (dirty) await save().catch(refused);
    disposed = true;
  } };
}

async function renderSections(ctx, root, ticket, state, savePosition, replaceTicket, promise) {
  const key = ticket.personal.key; const position = ticket.personal.readingPosition || {}; const ordered = [...(ticket.sections || [])].sort((a, b) => {
    const rank = s => { const i = state.sectionOrder.indexOf(s.key); return i < 0 ? 100000 + s.index : i; }; return rank(a) - rank(b);
  });
  let selected = ordered.find(s => s.key === position.sectionKey) || ordered.find(s => s.key === state.defaultSection || s.kind === state.defaultSection || ticket.tabs?.some(t => t.category === state.defaultSection && t.key === s.tabKey)) || ordered[0];
  const sectionList = select(ordered.map(s => ({ value: s.key, label: (state.favoriteSections.includes(s.key) ? '★ ' : '') + s.name + ` (${s.rows})` })), selected?.key || '');
  const search = input(position.search || '', { placeholder: 'Filtrer cette rubrique', maxLength: 500 }); const author = input(position.author || '', { maxLength: 200 }); const type = input(position.type || '', { maxLength: 100 });
  const from = input(position.from?.slice(0, 10) || '', { type: 'date' }); const to = input(position.to?.slice(0, 10) || '', { type: 'date' });
  const mode = select([{ value: '0', label: 'Lecture chronologique' }, { value: '1', label: 'Tableau' }], String(position.viewMode || 0));
  const grouped = el('input', { type: 'checkbox' }); grouped.checked = state.groupTimelineByDay;
  const list = el('div', { class: 'work-section-content', tabIndex: 0 }); let page = Math.floor(Math.max(0, position.rowIndex || 0) / 50); let selectedRow = position.rowIndex ?? -1; let restoreFocus = selectedRow >= 0; let disposed = false;
  const persist = () => savePosition({ sectionKey: selected?.key || '', search: search.value, type: type.value, author: author.value, from: from.value ? from.value + 'T00:00:00' : null, to: to.value ? to.value + 'T00:00:00' : null, viewMode: Number(mode.value), rowIndex: selectedRow, scrollOffset: list.scrollTop });
  async function load() {
    if (!selected) { list.replaceChildren(empty('Aucune rubrique collectée', ctx.state.session?.cachedSource ? 'Seuls les contenus déjà enregistrés sont consultables hors connexion.' : 'Les onglets non lus peuvent être chargés séparément ci-dessus.')); return; }
    const result = await call(ctx, 'workplace.ticket.section', { ticketKey: key, sectionIndex: selected.index, page, focusRowIndex: restoreFocus ? selectedRow : undefined, search: search.value, type: type.value, author: author.value, from: from.value, to: to.value }); if (disposed) return;
    restoreFocus = false; page = result.page;
    const fullText = (row, column) => button('Lire le texte complet', run(ctx, async () => {
      const cell = await call(ctx, 'workplace.ticket.cell', { ticketKey: key, sectionIndex: result.sectionIndex, rowIndex: row.index, columnIndex: column, readAt: result.readAt });
      dialog(cell.section + ' · ' + cell.header, pre(cell.text), [{ label: 'Fermer', action: close => close() }]);
    }));
    const marker = () => el('div', { class: 'work-reading-marker', text: 'DERNIÈRE LECTURE · ' + date(result.previousReadAt) + ' · les lignes surlignées ont changé depuis ce repère.' });
    const renderTimeline = () => {
      const items = result.rows.map(row => {
        const values = row.values; const item = el('article', { class: 'work-timeline-event' + (row.changed ? ' work-changed' : '') },
          toolbar(badge(values[0] || 'Événement'), row.withheld ? badge(row.withheld, 'warning') : null, el('time', { text: values[1] || 'Date non recueillie' }), el('strong', { text: values[2] || 'Auteur non recueilli' }), row.changed ? badge('Nouveau ou modifié', 'warning') : null), pre(values[3] || values.join('\n')), ...(row.truncatedColumns || []).map(column => fullText(row, column)));
        if (/suivi|followup/i.test(values[0])) item.append(button('Préparer un rappel local', () => promise(row)));
        if (selectedRow === row.index) { item.tabIndex = -1; item.dataset.readingTarget = 'true'; }
        item.addEventListener('click', () => { selectedRow = row.index; run(ctx, persist)(); }); return { date: values[1] || 'Date inconnue', occurredAt: row.occurredAt ? Date.parse(row.occurredAt) : null, item };
      });
      if (result.previousReadAt) {
        const baseline = Date.parse(result.previousReadAt); const dated = items.filter(item => item.occurredAt != null);
        const descending = dated.every((item, index) => index === 0 || item.occurredAt <= dated[index - 1].occurredAt);
        const ascending = dated.every((item, index) => index === 0 || item.occurredAt >= dated[index - 1].occurredAt);
        // An unknown date stays unknown; place the marker only against an ordered, parsed sequence.
        let boundary = descending ? items.findIndex(item => item.occurredAt != null && item.occurredAt <= baseline)
          : ascending ? items.findIndex(item => item.occurredAt != null && item.occurredAt > baseline) : 0;
        if (boundary < 0) boundary = dated.length ? items.lastIndexOf(dated.at(-1)) + 1 : 0;
        items.splice(boundary, 0, { date: items[boundary]?.date || items[boundary - 1]?.date || '', item: marker() });
      }
      if (!grouped.checked) return el('div', { class: 'work-timeline' }, ...items.map(i => i.item));
      const groups = new Map(); for (const item of items) { const match = item.date.match(/\d{1,2}\/\d{1,2}\/\d{4}|\d{4}-\d{2}-\d{2}/); const day = match?.[0] || 'Sans date lisible'; if (!groups.has(day)) groups.set(day, []); groups.get(day).push(item.item); }
      return el('div', { class: 'work-timeline' }, ...[...groups.entries()].map(([day, entries]) => el('details', { open: true }, el('summary', { text: day + ` · ${entries.length} événement(s)` }), ...entries)));
    };
    const grid = () => table(result.rows, result.headers.map((header, index) => ({ key: String(index), label: header, render: row => el('span', { class: row.changed ? 'work-cell-changed' : '' }, el('span', { text: row.values[index] || '' }), row.truncatedColumns?.includes(index) ? fullText(row, index) : null) })), { key: 'index', selected: selectedRow, onSelect: row => { selectedRow = row.index; run(ctx, persist)(); }, maxRows: 100 });
    replaceChildren(list, result.previousReadAt ? result.kind === 'timeline' && mode.value === '0' ? null : marker() : note('Première observation mémorisée.'),
      result.unreadableDates ? note(`${result.unreadableDates} événement(s) exclus du filtre de dates : date illisible.`) : null,
      result.kind === 'timeline' && mode.value === '0' ? renderTimeline() : grid(),
      pager(result.page, result.pageSize, result.total, run(ctx, async value => { page = value; selectedRow = page * 50; await persist(); await load(); })),
      ...(result.warnings || []).map(w => note(w)), !result.complete ? note('Rubrique partielle ou exhaustivité non confirmée.') : null);
    list.querySelector('[data-reading-target]')?.focus();
  }
  const apply = run(ctx, async () => { page = 0; selectedRow = -1; await persist(); await load(); });
  sectionList.addEventListener('change', run(ctx, async () => { selected = ordered.find(s => s.key === sectionList.value); page = 0; selectedRow = -1; await persist(); await load(); }));
  mode.addEventListener('change', apply);
  grouped.addEventListener('change', run(ctx, async () => { state.groupTimelineByDay = grouped.checked; await call(ctx, 'workplace.preferences.save', { groupTimelineByDay: grouped.checked }); await load(); }));
  async function move(direction) { if (!selected) return; const index = ordered.indexOf(selected); const target = Math.max(0, Math.min(ordered.length - 1, index + direction)); [ordered[index], ordered[target]] = [ordered[target], ordered[index]]; state.sectionOrder = ordered.map(s => s.key); await call(ctx, 'workplace.preferences.save', { sectionOrder: state.sectionOrder }); sectionList.replaceChildren(...ordered.map(s => el('option', { value: s.key, text: s.name }))); sectionList.value = selected.key; }
  replaceChildren(root, ticket.tabs?.some(t => !t.loaded) ? card('Onglets GLPI à lire', note(ctx.state.session?.cachedSource ? 'Ces onglets n’ont pas été enregistrés. Les rubriques conservées restent consultables ci-dessous ; aucune lecture réseau ne sera lancée.' : 'Chaque bouton charge seulement l’onglet de consultation découvert. Une lecture impossible conserve ses observations précédentes.'), toolbar(...ticket.tabs.filter(t => !t.loaded).map(tab => button(tab.name, run(ctx, async () => { const result = await call(ctx, 'workplace.ticket.tab', { ticketKey: key, tabKey: tab.key }); if (!result.loaded) ctx.notify(result.warnings.join('\n') || 'Cet onglet n’a pas pu être lu.', 'warning'); await replaceTicket(result.ticket); }), {disabled:!ticket.canRead,title:ticket.canRead?'':ticket.readReason || 'Lecture en ligne indisponible.'})))) : null,
    toolbar(sectionList, button('★ Favori', run(ctx, async () => { if (!selected) return; state.favoriteSections = state.favoriteSections.includes(selected.key) ? state.favoriteSections.filter(k => k !== selected.key) : [...state.favoriteSections, selected.key]; await call(ctx, 'workplace.preferences.save', { favoriteSections: state.favoriteSections }); ctx.notify(state.favoriteSections.includes(selected.key) ? 'Rubrique ajoutée aux favoris.' : 'Rubrique retirée des favoris.'); })), button('Ouvrir ici par défaut', run(ctx, async () => { if (selected) { state.defaultSection = selected.key; await call(ctx, 'workplace.preferences.save', { defaultSection: selected.key }); ctx.notify('Rubrique d’ouverture mémorisée.'); } })), button('↑', run(ctx, () => move(-1)), { title: 'Monter la rubrique' }), button('↓', run(ctx, () => move(1)), { title: 'Descendre la rubrique' })),
    toolbar(search, mode, el('label', { class: 'work-check' }, grouped, el('span', { text: 'Regrouper par jour' }))),
    el('details', {}, el('summary', { text: 'Filtres de chronologie' }), el('div', { class: 'work-form-grid' }, field('Type d’événement', type), field('Auteur', author), field('Du', from), field('Au', to))),
    toolbar(button('Appliquer les filtres', apply, { primary: true }), button('Effacer les filtres', run(ctx, async () => { search.value = author.value = type.value = from.value = to.value = ''; await apply(); }))), list);
  await load(); list.scrollTop = position.scrollOffset || 0;
  return async () => { try { await persist(); disposed = true; } catch (error) { ctx.notify('Position de lecture non enregistrée : ' + error.message, 'error'); throw error; } };
}

async function renderIntelligence(ctx, root, ticket, savePosition) {
  const key = ticket.personal.key; const result = await call(ctx, 'workplace.ticket.intelligence', { ticketKey: key });
  const search = input(ticket.personal.readingPosition?.intelligenceSearch || '', { maxLength: 300, placeholder: 'Rechercher une solution recueillie' }); const related = el('div'); const recurrence = el('div');
  const draw = () => { const rows = result.related.filter(row => !search.value || (row.title + ' ' + row.solution).toLocaleLowerCase('fr').includes(search.value.toLocaleLowerCase('fr'))); related.replaceChildren(dataTable(rows, [{ key: 'id', label: 'Ticket', render: row => ticketButton(row.id, () => ctx.navigate('tickets', { rowIndex: row.sourceIndex, revision: result.revision })) }, { key: 'title', label: 'Titre' }, { key: 'relationship', label: 'Rapprochement' }, { key: 'evidence', label: 'Critères' }, { key: 'solution', label: 'Solution effectivement recueillie', render: row => row.hasSolution ? el('details', {}, el('summary', { text: row.solutionSource + ' · ' + date(row.observedAt) }), pre(row.solution)) : note(row.solutionSource) }])); };
  search.addEventListener('input', () => { draw(); }); search.addEventListener('change', run(ctx, () => savePosition({ intelligenceSearch: search.value })));
  const equipment = input('', { placeholder: 'Nom exact d’une colonne équipement, ou détection automatique', maxLength: 500 });
  root.replaceChildren(note(result.message), toolbar(search), related, card('Récurrences dans les relevés compatibles', note('Un identifiant observé dans plusieurs relevés reste un seul dossier. L’analyse est limitée à 20 relevés et 500 000 lignes.'), field('Colonne équipement', equipment), button('Analyser les récurrences', run(ctx, async () => {
    const data = await call(ctx, 'workplace.ticket.recurrence', { ticketKey: key, equipmentColumn: equipment.value });
    let page = 0; const list = el('div'); const drawRecurrences = () => list.replaceChildren(dataTable(data.result.incidents.slice(page * 50, page * 50 + 50), [{ key: 'id', label: 'Ticket' }, { key: 'title', label: 'Titre' }, { key: 'equipment', label: 'Équipement' }, { key: 'category', label: 'Catégorie' }, { key: 'observations', label: 'Observations' }, { key: 'firstSeen', label: 'Première observation', render: r => date(r.firstSeen) }, { key: 'lastSeen', label: 'Dernière observation', render: r => date(r.lastSeen) }, { key: 'evidence', label: 'Critères' }]), pager(page, 50, data.result.incidents.length, p => { page = p; drawRecurrences(); })); drawRecurrences();
    recurrence.replaceChildren(note(data.result.summary), ...data.warnings.map(w => note(w)), list);
  }), { primary: true }), recurrence)); draw();
}
