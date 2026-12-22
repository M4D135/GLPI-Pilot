'use strict';
// Invented engine replies for the production screens. The rules copied from the C# engine
// (search, revision, opening by number, drafts) are tested for themselves in the C# suites.
module.exports = async function install(page, options = {}) {
 await page.evaluate(async options => {
  const root = document.querySelector('#root'); root.id = 'app'; root.removeAttribute('style');
  const { api } = await window.importProduction('/web/js/bridge.js');
  const listeners = new Map();
  api.available = true;
  api.on = (event, callback) => { if (!listeners.has(event)) listeners.set(event, new Set()); listeners.get(event).add(callback); return () => listeners.get(event)?.delete(callback); };
  const emit = (event, data) => { for (const callback of listeners.get(event) || []) callback(data); };
  const headers = ['ID', 'Titre', 'Statut', 'Priorité', 'Date d\'ouverture', 'Attribué à - Technicien', 'Catégorie'];
  const subjects = ['Téléphone sans tonalité', 'Imprimante bloquée au 2e étage', 'Accès refusé au dossier partagé', 'Écran noir au démarrage', 'Mot de passe expiré'];
  const statuses = ['Nouveau', 'En cours (Attribué)', 'En attente', 'En cours (Planifié)'];
  const priorities = ['Moyenne', 'Haute', 'Basse', 'Très haute', 'Très basse'];
  const days = ['02-11-2026 08:12', '15-01-2026 09:40', '30-06-2026 14:05', '09-12-2026 11:30', '21-03-2026 16:55'];
  const grouped = number => String(number).replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
  const digits = text => String(text ?? '').replace(/\D/g, '');
  const cells = index => [grouped(48300 + index), subjects[index % 5], statuses[index % 4], priorities[index % 5], days[index % 5], index % 3 ? 'Alex Bernard' : 'Sam Martin', index % 2 ? 'Poste de travail' : 'Réseau > Téléphonie'];
  let rows = Array.from({ length: options.rows || 240 }, (_, index) => cells(index)), revision = 7;
  const session = () => ({ loaded: true, revision, rows: rows.length, columns: headers.length, complete: true, demo: false, testMode: false, title: 'Tickets', status: 'Prêt', sourceKind: 'glpi', date: '2026-12-22T08:05:00+01:00', quality: { sourceRows: rows.length, receptionComplete: true }, cachedSource: false, historical: false });
  const settings = { theme: 'light', portalUrl: 'https://assistance.example/front/ticket.php', interfaceZoomPercent: 100, interface: { motion: 'reduced' }, sources: [], dashboard: { personalTechnician: '', columnMappings: {} }, automation: {}, history: {}, cities: { cities: [], sites: [] }, ticketDetails: {} };
  const dossiers = new Map(), recent = [];
  const host = window.host = {
   calls: [], unexpected: [], refuse: {}, hold: null, sent: [], failSave: false, rules: [], incidents: [], notices: [], dossiers, emit,
   ops: name => host.calls.filter(call => call.op === name),
   rowOf: number => rows.findIndex(row => digits(row[0]) === String(number)),
   // A collection finished elsewhere: a new ticket takes the first row and every row moves.
   collect() { rows = [[grouped(49000 + revision), 'Ticket arrivé pendant la lecture', 'Nouveau', 'Haute', '22-12-2026 08:00', '', 'Réseau > Téléphonie'], ...rows]; revision++; emit('session.changed', session()); }
  };
  const fold = text => String(text).normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/(\d)\s(?=\d{3}(?!\d))/g, '$1');
  const current = args => { if (args.revision != null && args.revision !== revision) throw new Error('Le relevé a changé. Actualisez cet écran avant de poursuivre.'); };
  const query = args => {
   let found = rows.map((row, index) => ({ index, cells: row }));
   if (Array.isArray(args.indices)) found = found.filter(row => args.indices.includes(row.index));
   const words = fold(args.search || '').replace(/^(#|n°)\s*(?=\d)/, '').split(' ').filter(Boolean);
   if (words.length) found = found.filter(row => words.every(word => row.cells.some(cell => fold(cell).includes(word))));
   for (const filter of args.transform?.filters || []) found = found.filter(row => fold(row.cells[filter.column] || '').includes(fold(filter.value || '')));
   for (const sort of [...(args.transform?.sorts || [])].reverse()) {
    const value = text => sort.type === 'number' ? Number(digits(text)) : sort.type === 'date' ? text.replace(/(\d\d)-(\d\d)-(\d{4})(.*)/, '$3$2$1$4') : fold(text);
    found.sort((a, b) => { const x = value(a.cells[sort.column]), y = value(b.cells[sort.column]); return (x < y ? -1 : x > y ? 1 : 0) * (sort.descending ? -1 : 1); });
   }
   return found;
  };
  const dossier = row => {
   const id = digits(row[0]), key = 'ticket-' + id;
   if (!dossiers.has(key)) dossiers.set(key, { key, id, url: 'https://assistance.example/front/ticket.form.php?id=' + id, title: row[1], notes: '', checklist: [], pinned: false, queueOrder: null, offline: false, followupDraft: '', readingPosition: {} });
   return dossiers.get(key);
  };
  const view = (p, rowIndex = null, listedNumber = '') => ({ revision, rowIndex, listedNumber, outsideList: !!listedNumber && rowIndex == null, personal: structuredClone(p), title: p.title, canRead: !!options.canRead, readReason: options.canRead ? '' : 'Lecture en ligne indisponible dans cet essai.', loaded: false, warnings: [], summary: [], sections: [], tabs: [] });
  const quiet = ['app.ready', 'app.closeReady', 'host.editor', 'operations.cancel', 'workplace.ticket.position', 'workplace.actions.invalidate', 'app.appearance', 'automation.tick', 'workplace.reminders.check'];
  const replies = {
   'app.bootstrap': () => ({ version: '6.0.0', session: session(), settings, capabilities: [], deployment: { offer: { available: false } } }),
   'collect.run': () => { host.collect(); return { session: session() }; },
   'cache.state': () => ({ available: false }),
   'workplace.overview': () => ({ hasSource: true, revision, metrics: [], priority: [] }),
   'workplace.day.get': () => ({ rows: [], total: 0, search: '', scope: 0, templates: {} }),
   'calendar.summary': () => ({ summary: { interventions: 0 }, upcoming: [], issues: [] }),
   'calendar.reminders': () => ({ items: [], count: 0 }),
   'alerts.get': () => structuredClone({ incidents: host.incidents, health: [], rules: host.rules, notices: host.notices }),
   'alerts.measures': () => [{ key: 'active', label: 'Tickets actifs', value: 240, unit: 'tickets' }, { key: 'overdue', label: 'Échéance dépassée', value: 12, unit: 'tickets' }, { key: 'overdue-pending', label: 'Échéance passée, en attente', value: null, unit: 'tickets' }],
   'alerts.rules': args => { host.rules = args.rules; return args.rules; },
   'workplace.day.handover': args => {
    if (args.waitingFor !== undefined) return { saved: true };
    return { now: '2026-12-22T08:00:00+01:00', end: '2026-12-22T20:00:00+01:00', extractedAt: '2026-12-22T07:50:00+01:00', items: [
     { ticketKey: 'ticket-48301', id: '48301', title: 'Imprimante bloquée au 2e étage', inferred: 'team', waitingFor: '', noNext: true, waiting: true, due: '2026-12-21T09:00:00+01:00', basis: 'Dernier suivi du demandeur', at: '2026-12-21T17:00:00+01:00' }] };
   },
   'workplace.day.outages': () => ({ revision, day: '22/12/2026', complete: true, groups: [{ service: 'Téléphonie', site: 'Annexe nord', timed: true, range: '08:05 – 08:40', terms: ['tonalité'], symptoms: [],
    tickets: [0, 5, 10].map(index => ({ id: String(48300 + index), title: subjects[0], rowIndex: index, time: '08:1' + index % 10 })) }] }),
   'dashboard.business.bootstrap': () => ({ focus: [], groups: [], hasSource: true }),
   'library.get': () => ({ sources: [] }),
   'library.search': () => ({ rows: [], total: 0 }),
   'records.views': () => [],
   'records.schema': () => ({ available: false }),
   'records.list': args => {
    current(args); const found = query(args), offset = args.offset || 0, limit = args.limit || 100;
    return { rows: structuredClone(found.slice(offset, offset + limit)), headers, total: found.length, sourceTotal: rows.length, revision, offset, limit, columnTypes: ['number', 'text', 'text', 'text', 'date', 'text', 'text'],
     numberRows: args.numbers ? Object.fromEntries(args.numbers.map(number => [number, host.rowOf(number)]).filter(([, index]) => index >= 0)) : null,
     focusPosition: args.locateRow != null ? found.findIndex(row => row.index === args.locateRow) : null, columns: headers.map((_, sourceIndex) => ({ sourceIndex, displayIndex: sourceIndex, visible: true, width: 160 })), session: session() };
   },
   'records.export': () => host.exportReply || { path: 'essai.xlsx', rows: 2, truncatedCells: 0 },
   'workplace.scope': () => ({ technicians: [], profile: {}, personalTechnician: '' }),
   'workplace.get': () => ({ checklistTemplates: { Intervention: ['Vérifier le contexte'] }, tabs: [], openTickets: recent.map(key => dossiers.get(key)), tickets: [...dossiers.values()], sectionOrder: [], favoriteSections: [], activeTicketKey: recent.at(-1) || '' }),
   'workplace.ticket.open': args => {
    const known = args.ticketKey ? dossiers.get(args.ticketKey) : null;
    let index = null;
    if (!known) {
     index = args.ticketId ? host.rowOf(args.ticketId) : (current(args), args.rowIndex);
     if (index < 0) index = null;
    }
    const p = known || dossier(index == null ? [String(args.ticketId), 'Ticket ' + args.ticketId] : rows[index]);
    if (host.refuse[p.id]) throw Object.assign(new Error(host.refuse[p.id]), { name: host.refuse[p.id] === 'annulé' ? 'AbortError' : 'Error' });
    if (!recent.includes(p.key)) recent.push(p.key);
    return view(p, index, known ? '' : args.ticketId || '');
   },
   'workplace.personal.save': args => {
    if (host.failSave) throw new Error('Le disque est plein.');
    const p = dossiers.get(args.ticketKey);
    for (const key of ['notes', 'pinned', 'offline', 'checklist', 'reminderAt', 'snoozedUntil', 'snoozeReason']) if (args[key] !== undefined) p[key] = args[key];
    return structuredClone(p);
   },
   'workplace.draft.get': args => ({ text: dossiers.get(args.ticketKey).followupDraft, templates: [] }),
   'workplace.draft.save': args => { if (host.failSave) throw new Error('Le disque est plein.'); dossiers.get(args.ticketKey).followupDraft = args.text; return { saved: true }; },
   'workplace.draft.compose': args => { const p = dossiers.get(args.ticketKey), text = 'Constat : ' + (args.findings || 'à préciser'); p.followupDraft = p.followupDraft ? p.followupDraft + '\n\n' + text : text; return { text: p.followupDraft, saved: true }; },
   'workplace.actions.get': () => ({ canWrite: true, candidates: host.noForms ? [] : [{ key: 'suivi', name: 'Suivi', kind: 'followup', choices: [], otherFields: 'Visibilité : publique' }, { key: 'solution', name: 'Solution', kind: 'solution', choices: [] }], adapters: [], receipts: [], legacyReceipt: '' }),
   'workplace.actions.preview': args => { host.preview = args; return { token: 'essai-1', ticket: { id: host.previewId || dossiers.get(args.ticketKey).id, url: dossiers.get(args.ticketKey).url }, operation: 'Ajouter un suivi', before: '(vide)', after: args.value, otherFields: 'Visibilité : publique', expiresAt: new Date(Date.now() + 120000).toISOString() }; },
   'workplace.actions.confirm': args => { const p = dossiers.get(args.ticketKey); host.sent.push({ ticket: p.id, text: host.preview.value }); if (p.followupDraft.trim() === host.preview.value.trim()) p.followupDraft = ''; return { id: args.token, state: 'verified', operation: 'Ajouter un suivi', requestedAt: new Date().toISOString(), before: '', after: host.preview.value, otherFields: '', message: 'Suivi relu dans GLPI.' }; },
   'workplace.ticket.read': args => view(dossiers.get(args.ticketKey))
  };
  replies['workplace.actions.inspect'] = args => replies['workplace.actions.get'](args);
  api.call = async (op, args = {}, { signal } = {}) => {
   host.calls.push({ op, args: structuredClone(args) });
   if (host.hold?.op === op) {
    const hold = host.hold; if (hold.answered) { const reply = replies[op](args); await hold.wait; return reply; }
    await Promise.race([hold.wait, new Promise((_, reject) => signal?.addEventListener('abort', () => reject(new DOMException('Opération annulée.', 'AbortError')), { once: true }))]);
   }
   if (quiet.includes(op)) return {};
   if (replies[op]) return replies[op](args);
   host.unexpected.push(op); throw new Error('Unexpected fixture operation ' + op);
  };
  // Keeps one operation waiting until `host.release`. `answered`: the engine has already replied, the reply is on its way.
  host.holdNext = (op, answered = false) => { let release; host.hold = { op, answered, wait: new Promise(resolve => { release = resolve; }) }; host.release = () => { host.hold = null; release(); }; };
  await window.importProduction('/web/js/app.js');
 }, options);
 await page.locator('body[data-ready=true]').waitFor();
};
