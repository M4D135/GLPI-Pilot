import { formatDate, formatNumber, isSimulation } from './ui.js';

// One receipt per window. Only the explicit button on Home asks the host to count.
let current;
const listeners = new Set();
export function ticketScope({ session: s, settings }) {
  return JSON.stringify([s.revision, s.source, s.sourceId, s.provenance?.scopeFingerprint, s.accountScope, s.entityScope, s.profile?.active,
    s.loaded, s.date, s.cachedSource, s.cachedSavedAt, s.historical, s.demo, isSimulation(s), s.fileSource,
    settings?.activeSourceId, settings?.portalUrl, settings?.browserChannel, settings?.ticketDetails]);
}
export function hasGlpiScope({ session: s, capabilities }) {
  return s.profile?.active !== 'user' && !s.demo && !isSimulation(s) && !s.fileSource &&
    (!s.historical || s.cachedSource) && capabilities?.includes('library.tickets.total');
}
export function watchTicketTotal(api, state, render) {
  listeners.add(render);
  if (current?.state !== state || current.scope !== ticketScope(state)) void readTicketTotal(api, state);
  else render(current);
  return () => listeners.delete(render);
}
export function countingTickets() { return current?.pending && current.refresh; }
export async function readTicketTotal(api, state, { refresh = false, signal } = {}) {
  const scope = ticketScope(state), available = hasGlpiScope(state);
  if (refresh && (!available || state.session.cachedSource || current?.scope !== scope || !current.value?.canRefresh)) return;
  const request = { state, scope, refresh, pending: available, value: refresh ? current.value : null };
  current = request;
  const paint = () => {
    if (current === request && scope === ticketScope(state))
      for (const render of listeners) render(request);
  };
  paint();
  if (!available) return;
  try {
    request.value = await api.call('library.tickets.total', { refresh }, { signal });
  } catch (error) {
    request.error = error;
  } finally {
    request.pending = false;
    paint();
  }
}

export function ticketFigures(session, value) {
  const known = Number.isSafeInteger(value?.total), indexed = value?.indexed;
  const total = known ? 'Total GLPI ' + formatNumber(value.total) + (value.total === 1 ? ' ticket' : ' tickets') + ' tous statuts' : 'Total GLPI non vérifié';
  const date = known && value.observedAt ? 'Vérifié le ' + formatDate(value.observedAt) : '';
  const table = session.loaded ? 'Tableau ' + formatNumber(session.rows) + (session.rows === 1 ? ' ligne' : ' lignes') : '';
  const titles = Number.isSafeInteger(indexed) ? formatNumber(indexed) + (indexed === 1 ? ' titre indexé' : ' titres indexés')
    + (value.complete ? ' · index local complet' : ' · index local partiel') : '';
  return { total, date, table, titles };
}
