import { el, replaceChildren, button, toolbar, badge, empty, dialog, input, isSimulation, formatNumber, extractionStatus, isFileSource, fileSourceDetailHelp } from '../ui.js';
import { importLocalTestFile } from '../local-file-test.js';
import { renderRecordList } from './records.js';
import { openCachedTicketSearch } from '../library-ticket.js';
import { renderTicketReader } from './workplace-tickets.js';
import { bindTicketNavigation } from '../ticket-navigation.js';
import { ticketNumber, sameTicketNumber } from '../ticket-number.js';

// One visible workspace owns the search and its full-page ticket reader. The historical
// route IDs are only entry points into this same list/selection state.
export async function renderTicketsWorkspace(ctx, { resumeActive = false } = {}) {
  ctx.root.dataset.workspace = 'records';
  const shell = el('div', { class: 'tickets-workspace', dataset: { view: 'list' } });
  const list = el('section', { class: 'tickets-list-pane', 'aria-label': 'Liste des tickets' });
  const detail = el('section', { class: 'tickets-detail-pane', 'aria-label': 'Fiche et suivi du ticket', hidden: true });
  const path = el('nav', { class: 'tickets-path', 'aria-label': 'Parcours Tickets' });
  const readerRoot = el('div', { class: 'tickets-reader-host' });
  const opening = el('p', { class: 'tickets-opening', role: 'status', hidden: true });
  const resumeHost = el('div', { class: 'tickets-resume' });
  const source = ctx.state.session || {};
  const summary = el('div', { class: 'tickets-source-summary' });
  const drawSummary = () => {
    const now = ctx.state.session || {}, receipt = extractionStatus(now);
    replaceChildren(summary,
      el('p', { text: now.loaded ? `${formatNumber(now.rows)} lignes · ${isSimulation(now) ? now.demo ? 'démonstration fictive' : 'fichier local en simulation' : isFileSource(now) ? 'source CSV / Excel' : now.provenance?.method === 'ticket-library' ? 'historique en cache' : now.historical ? 'relevé archivé' : 'relevé courant'}` : 'Aucun relevé chargé.' }),
      now.loaded ? el('div', { class: 'tickets-receipt' }, badge(receipt.receipt, receipt.tone),
        receipt.attention ? el('span', { class: 'tickets-receipt-attention', text: receipt.attention }) : null) : null);
  };
  drawSummary();
  // Reading GLPI again takes minutes; redrawing the list does not. They are two commands.
  const live = ctx.collect && source.loaded && !isSimulation(source) && !isFileSource(source) && !source.cachedSource && !source.historical;
  const heading = el('header', { class: 'tickets-workspace-heading' },
    summary,
    toolbar(!isSimulation(source) ? button('Rechercher dans les tickets du cache', () => openCachedTicketSearch(ctx),
      { icon: 'search', title: 'Remplacer le relevé affiché par les tickets conservés pour une installation GLPI' }) : null,
      !isSimulation(source) && !isFileSource(source) ? button('Assistant', () => ctx.navigate('assistant'), { icon: 'spark' }) : null,
      !source.loaded && !isSimulation(source) ? button('Chercher dans les fiches', () => ctx.navigate('data', { panel: 'library' }), { icon: 'folder' }) : null,
      button('Dossiers conservés', () => savedDossiers(), { icon: 'folder', disabled:isFileSource(source), title:isFileSource(source)?fileSourceDetailHelp:'' }), button('Importer un fichier', () => importLocalTestFile(ctx), { icon: 'folder' }),
      live ? button('Vérifier GLPI maintenant', () => ctx.collect(), { icon: 'refresh', title: 'Relire la liste dans GLPI. La recherche et la sélection restent en place.' })
        : button(isSimulation(source) ? 'Simuler une collecte' : 'Collecter', () => ctx.navigate('collect'), { icon: 'refresh' })));
  detail.append(path, opening, readerRoot);
  shell.append(heading, resumeHost, el('div', { class: 'tickets-split' }, list, detail));
  ctx.root.replaceChildren(shell);
  if(isFileSource(source))heading.append(el('p',{class:'notice info',text:fileSourceDetailHelp}));

  const listParams = {};
  for (const key of ['indices', 'rows', 'revision', 'mine', 'identityView', 'returnToSearch']) if (ctx.params?.[key] != null) listParams[key] = ctx.params[key];
  let listCleanup = null, readerCleanup = null, listRevision = null;
  let listPosition = { top: 0, left: 0 }, lastFocus = null, currentTicket = null, currentArgs = null;
  let opener = null;
  let sequence = null, activeRow = null, disposed = false, queue = Promise.resolve(), showingDetail = false;

  // The shell scrolls its main area, not the page content inside it.
  const scrollHost = ctx.root.closest('.workspace') || document.scrollingElement;
  const perform = action => { const next = queue.then(() => !disposed && !ctx.signal?.aborted ? action() : undefined); queue = next.catch(() => {}); return next; };
  const sameRow = args => args.rowIndex != null && args.rowIndex === currentArgs?.rowIndex && args.revision === currentArgs?.revision;
  const sameTicket = args => !!currentTicket && readerCleanup?.ticketKey() === currentTicket.personal.key
    && (sameRow(args) || args.ticketKey === currentTicket.personal.key || args.rowIndex == null && !args.ticketKey && sameTicketNumber(args.ticketId, currentTicket.personal.id));
  function updateLayout() {
    shell.classList.toggle('has-detail', showingDetail); shell.dataset.view = showingDetail ? 'detail' : 'list';
    list.hidden = showingDetail; detail.hidden = !showingDetail; heading.hidden = showingDetail;
    if (list.hidden) listCleanup?.suspend?.(); else listCleanup?.resume?.();
  }

  const rememberList = () => {
    if (list.hidden) return;
    listPosition = { top: scrollHost.scrollTop, left: scrollHost.scrollLeft };
    const active = document.activeElement;
    if (active && list.contains(active)) lastFocus = active.dataset.focusKey || lastFocus;
    listCleanup?.remember?.();
  };
  const focusReader = () => {
    const target = readerRoot.querySelector('.work-ticket-heading h2');
    if (target) { target.tabIndex = -1; target.focus({ preventScroll: true }); }
  };
  // Opening can wait behind a long collection: leaving must not wait with it.
  const returnToList = () => { opener?.abort(); readerCleanup?.pauseLiveRead?.(); return perform(showList); };
  const ticketTitle = () => `#${currentTicket.personal.id} · ${currentTicket.title || currentTicket.personal.title}`;
  function drawPath() {
    const position = sequence?.revision === ctx.state.session?.revision ? sequence.rows.indexOf(activeRow) : -1;
    const absolute=position<0?-1:(sequence.offset||0)+position;
    const move = moveTicket;
    replaceChildren(path, button('Retour à la liste', returnToList, { icon: 'arrow', attributes: { class: 'button tickets-back' } }),
      currentTicket && !readerRoot.hidden ? el('strong', { class: 'tickets-path-title', title: ticketTitle(), text: ticketTitle() }) : null,
      position >= 0 ? toolbar(badge(`${absolute + 1} / ${sequence.total}`),
        button('Ticket précédent', () => move(-1), { disabled: absolute === 0, icon: 'arrow', attributes: { class: 'button tickets-back' } }),
        button('Ticket suivant', () => move(1), { disabled: absolute === sequence.total - 1, icon: 'arrow' })) : null,
      button('Dossiers conservés',()=>savedDossiers(),{icon:'folder'}),
      button('Préparer le matériel',prepareCurrentTicket,{icon:'layers',attributes:{'data-field-context':'ticket'}}));
  }
  function moveTicket(delta) {
    readerCleanup?.pauseLiveRead?.();
    return perform(async () => {
      const position=sequence?.revision===ctx.state.session?.revision?sequence.rows.indexOf(activeRow):-1;
      if(position<0)return;
      const args=await listCleanup.ticketAt((sequence.offset||0)+position+delta);
      if(args)await showTicket(args);
    });
  }
  const releaseNavigation=bindTicketNavigation({root:shell,signal:ctx.signal,
    enabled:()=>showingDetail&&!disposed,move:moveTicket,onError:error=>ctx.notify(error.message,'error')});
  async function prepareCurrentTicket(){
    const args=currentArgs||{};
    let key=args.ticketKey||readerCleanup?.ticketKey?.();
    if(!key){const result=await ctx.api.call('calendar.tickets',{rowIndex:args.rowIndex,revision:args.revision,limit:1},{signal:ctx.signal});key=result.rows?.[0]?.key;}
    if(!key)throw new Error('Le ticket sélectionné n’est plus disponible. Actualisez la liste.');
    return ctx.navigate('interventions',{tab:'preparation',fieldTicketKey:key});
  }
  function drawResume() {
    if(isFileSource(source)){resumeHost.replaceChildren();return;}
    resumeHost.replaceChildren();
    if (!currentTicket || showingDetail) return;
    resumeHost.append(el('div', { class: 'tickets-resume-card' },
      el('div', {}, badge('Fiche en cours'), el('strong', { text: ticketTitle() })),
      button('Reprendre la fiche', () => perform(() => showTicket({ ticketKey: currentTicket.personal.key })), { icon: 'ticket' })));
  }
  const readerNavigate = (id, args = {}) => {
    const ticket = args.rowIndex != null || args.ticketKey || args.ticketId;
    if (id === 'tickets' || id === 'records' && ticket) return ticket ? perform(() => showTicket(args)) : returnToList();
    if (id === 'records' && !args.indices && !args.rows && args.revision == null) return returnToList();
    return ctx.navigate(id, args);
  };
  async function ensureList() {
    if (listCleanup?.refresh && listRevision !== ctx.state.session?.revision) await listCleanup.refresh();
    if (!listCleanup) {
      list.replaceChildren(); listRevision = ctx.state.session?.revision;
      listCleanup = await renderRecordList({ ...ctx, root: list, params: listParams }, {
        onOpenTicket: (args, rows, focusKey) => { if (focusKey) lastFocus = focusKey; return perform(() => showTicket(args, rows)); },
        onRows: rows => { sequence = rows; listRevision = rows.revision; }
      });
      activeRow=activeRow??listCleanup?.currentRow?.()??null;listCleanup?.highlight?.(activeRow, currentTicket?.personal.id);
    }
  }
  // Brings the list, the position and the facts of the open ticket to the current collection.
  // The reader's editors stay as they are: a refresh is not a reason to lose a sentence.
  async function followList() {
    await ensureList(); drawSummary();
    if (!currentTicket) return;
    activeRow = listCleanup?.currentRow?.() ?? null;
    await readerCleanup?.followSource?.(activeRow);
    currentArgs = { ...currentArgs, rowIndex: activeRow ?? undefined, revision: ctx.state.session?.revision };
    drawPath();
  }
  async function mountReader(args, openingSignal) {
    readerCleanup = await renderTicketReader({ ...ctx, root: readerRoot, params: args, navigate: readerNavigate }, {
      openingSignal,
      onTicketOpened: (ticket, opened) => { currentTicket = ticket; currentArgs = opened; activeRow = opened.rowIndex ?? null; listCleanup?.updateCache?.(opened.rowIndex, ticket.cache, opened.revision); listCleanup?.highlight?.(activeRow, ticket.personal.id); drawPath(); drawResume(); },
      onTicketCacheChanged: (ticket, opened) => { currentTicket = ticket; listCleanup?.updateCache?.(opened?.rowIndex, ticket.cache, opened?.revision); drawPath(); drawResume(); },
      onSourceChanged: async () => { await followList(); updateLayout(); },
      onTicketClosed: () => { currentTicket = currentArgs = null; activeRow = null; drawPath(); drawResume(); }
    });
  }
  async function showTicket(args, rows) {
    if(isFileSource(source)){
      await ensureList();
      if(args.rowIndex!=null){const row=await ctx.api.call('records.list',{indices:[Number(args.rowIndex)],revision:ctx.state.session.revision,limit:1},{signal:ctx.signal});
        if(row.rows.length)dialog('Valeurs du fichier',el('dl',{},...row.headers.flatMap((name,index)=>[el('dt',{text:name}),el('dd',{text:row.rows[0].cells[index]||'—'})])));
      }else ctx.notify(fileSourceDetailHelp,'info');
      return;
    }
    if (rows) sequence = rows;
    else if(args.rowIndex!=null){await ensureList();await listCleanup?.reveal?.(args.rowIndex);}
    const reused = readerCleanup && sameTicket(args) && !args.section;
    const number = ticketNumber(args.ticketId), name = number ? 'Ticket ' + number : 'Ticket';
    rememberList(); showingDetail = true; updateLayout(); resumeHost.replaceChildren();
    // While the engine answers, no other ticket may stay under the reader's
    // eyes or hands: a note typed now would belong to the previous one.
    if (!reused) { readerRoot.hidden = true; opening.hidden = false; opening.textContent = `Ouverture · ${name.toLowerCase()}…`; drawPath(); }
    let failure = null; opener = new AbortController();
    const signal = ctx.signal ? AbortSignal.any([ctx.signal, opener.signal]) : opener.signal;
    try {
      if (!readerCleanup) await mountReader(args, signal);
      else if (!reused) await readerCleanup.openTicket(args, signal);
      else readerCleanup.resumeLiveRead?.();
    } catch (error) { failure = error; }
    opener = null; if (disposed || ctx.signal?.aborted) return;
    opening.hidden = true;
    if (failure) {
      await showList();
      const cancelled = failure.name === 'AbortError' || failure.code === 'CANCELLED';
      ctx.notify(cancelled ? `${name} : ouverture annulée.` : `${name} non ouvert. ${failure.message}`, cancelled ? 'info' : 'danger');
      return;
    }
    if (listRevision !== ctx.state.session?.revision) await followList();
    readerRoot.hidden = false; drawPath(); detail.scrollTop = 0; scrollHost.scrollTop = 0; focusReader();
  }
  async function showList() {
    readerCleanup?.pauseLiveRead?.();
    await ensureList(); if (disposed || ctx.signal?.aborted) return;
    showingDetail = false; updateLayout(); drawResume();
    requestAnimationFrame(() => {
      if (disposed || showingDetail || ctx.signal?.aborted) return;
      listCleanup?.resume?.(); scrollHost.scrollTop = listPosition.top; scrollHost.scrollLeft = listPosition.left;
      const target = lastFocus ? [...list.querySelectorAll('[data-focus-key]')].find(node => node.dataset.focusKey === lastFocus) : null;
      (target || list.querySelector('[aria-label="Recherche du relevé"]'))?.focus({ preventScroll: true });
    });
  }
  async function savedDossiers() {
    const search = input('', { 'aria-label': 'Rechercher dans les dossiers conservés', placeholder: 'ID, titre ou note personnelle', maxLength: 300 });
    const body = el('div', { class: 'tickets-saved-list' }); let page = 0, serial = 0;
    const modal = dialog('Dossiers conservés', el('div', { class: 'stack' }, el('p', { class: 'help', text: 'Dossiers et notes conservés même si le ticket n’est plus dans le relevé courant.' }), toolbar(search, button('Rechercher', () => { page = 0; return load(); })), body));
    const load = async () => {
      const version = ++serial; const data = await ctx.api.call('workplace.ticket.list', { saved: true, search: search.value, page }, { signal: ctx.signal });
      if (version !== serial || !modal.element.isConnected) return;
      replaceChildren(body, ...data.rows.map(row => el('article', { class: 'tickets-saved-item' }, el('div', {}, badge(`#${row.id}`), el('strong', { text: row.title }), el('p', { class: 'help', text: row.status })),
        button('Ouvrir le dossier', () => { modal.close(); return perform(() => showTicket({ ticketKey: row.ticketKey })); }, { icon: 'ticket' }))),
        data.total ? toolbar(badge(`${formatNumber(data.total)} dossiers`), button('Précédent', () => { page--; return load(); }, { disabled: page === 0 }), button('Suivant', () => { page++; return load(); }, { disabled: (page + 1) * data.pageSize >= data.total })) : empty('Aucun dossier conservé', 'Ouvrir un ticket ou l’ajouter à la file personnelle pour conserver son dossier.'));
    };
    search.addEventListener('keydown', event => { if (event.key === 'Enter') { page = 0; load().catch(error => ctx.notify(error.message, 'error')); } });
    await load();
  }

  await showList();
  if (ctx.params?.rowIndex != null || ctx.params?.ticketKey || ctx.params?.ticketId) await showTicket({ ...ctx.params, rowIndex: ctx.params.rowIndex == null ? undefined : Number(ctx.params.rowIndex), revision: ctx.params.revision == null ? undefined : Number(ctx.params.revision) });
  else if (resumeActive || ctx.params?.resumeTicket) { const work = await ctx.api.call('workplace.get', {}, { signal: ctx.signal }); if (work.activeTicketKey) await showTicket({ ticketKey: work.activeTicketKey, section: ctx.params?.section }); }
  const cleanup=async () => { releaseNavigation();opener?.abort();readerCleanup?.pauseLiveRead?.(); await queue; await readerCleanup?.(); await listCleanup?.(); disposed = true;  if (ctx.root.dataset.workspace === 'records') delete ctx.root.dataset.workspace; };
  // « Actualiser » and the end of a collection keep the page: search, sort, selection and open ticket.
  const kind = session => JSON.stringify([!!session?.loaded, isSimulation(session), isFileSource(session), !!session?.cachedSource, !!session?.historical]);
  const openedOn = kind(source);
  cleanup.refresh = () => perform(async () => {
    if (kind(ctx.state.session) !== openedOn || !listCleanup?.refresh) return void ctx.navigate('records').catch(error => ctx.notify(error.message, 'danger'));
    if (listRevision === ctx.state.session?.revision) { await listCleanup.refresh(); drawSummary(); }
    else await followList();
  });
  cleanup.identityParams=()=>({...listCleanup?.identityParams?.(),...(showingDetail?currentArgs:{ticketKey:undefined,rowIndex:undefined,section:undefined,resumeTicket:false})});
  return cleanup;
}
