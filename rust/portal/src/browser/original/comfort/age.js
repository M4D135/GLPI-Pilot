
// Provenance of the observation remains independent of the last ticket read.
// Never request a read, describe a person or treat a recent list as complete.
const pilotStamp = new Intl.DateTimeFormat('fr-FR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'});
export function collectionInstant(value) {
  if(typeof value!=='string')return NaN;
  const m=/^(\d{4})-(\d{2})-(\d{2})T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d(?:\.\d{1,9})?(Z|[+-](?:0\d|1[0-4]):[0-5]\d)$/i.exec(value);
  if(!m || Number(m[1])<1000 || m[4]==='-00:00' || /^[+-]14:(?!00)/.test(m[4]))return NaN;
  const date=new Date(Date.UTC(+m[1],+m[2]-1,+m[3]));
  if(date.getUTCFullYear()!==+m[1] || date.getUTCMonth()+1!==+m[2] || date.getUTCDate()!==+m[3])return NaN;
  return Date.parse(value);
}
export function stampInfo(cache,session,now=Date.now()) {
  if (!session?.loaded || !['admin','tech'].includes(session.profile?.active) ||
      session.sourceKind!=='browser' || session.demo || session.simulation || session.testMode || session.fileSource) return null;
  const observed=cache?.sourceObservedAt ?? session.provenance?.finishedAt ?? session.loadedAt ?? session.date;
  // Calendar dates without an explicit time zone cannot establish freshness.
  const instant=collectionInstant(observed);
  const age=now-instant;
  const known=Number.isFinite(age) && age>=0;
  const date=known?pilotStamp.format(instant):'date à vérifier';
  const elapsed=!known?'inconnu':age<60_000?'moins de 1 min':
    age<3_600_000?Math.floor(age/60_000)+' min':age<86_400_000?Math.floor(age/3_600_000)+' h':Math.floor(age/86_400_000)+' j';
  const quality=session.quality;
  const partial=session.complete===false || session.provenance?.complete===false ||
    session.truncated===true || cache?.truncated===true || cache?.sourceComplete===false ||
    quality?.allPagesRequested===false || quality?.rowCountVerified===false ||
    quality?.finalTotalVerified===false || quality?.scopeStable===false ||
    [session.expectedTotal,quality?.expectedRows,quality?.sourceRows].some(n=>
      Number.isSafeInteger(n)&&Number.isSafeInteger(session.rows)&&n!==session.rows);
  const state=[partial?'partiel':session.complete!==true?'couverture inconnue':'',
    session.cachedSource?'hors ligne':session.historical?'archive':''].filter(Boolean).join(' · ');
  const short=[known?'Relevé · '+elapsed:'Relevé à dater',state].filter(Boolean).join(' · ');
  const full=['Relevé du ticket',date,known?'il y a '+elapsed:'',state].filter(Boolean).join(' · ');
  return {short,full,warning:!known||!!state};
}
export function ticketCacheIndicator(cache,session) {
  if(session && !['tech','admin'].includes(session.profile?.active)){
    return el('span',{class:'ticket-cache-indicator',role:'img','aria-label':'Détails du relevé réservés',text:'—'});
  }
  const marker=rawIndicator(cache);
  const info=stampInfo(cache,session);
  if(!info)return marker;
  marker.title+='\n'+info.full;
  marker.setAttribute('aria-label',marker.title);
  marker.classList.add('pilot-stamped');
  marker.append(el('span',{class:'pilot-age'+(info.warning?' needs-review':''),text:info.short,'aria-hidden':'true'}));
  return marker;
}
export function ticketCacheDates(cache,session) {
  if(session && !['tech','admin'].includes(session.profile?.active)){
    return el('p',{class:'ticket-cache-dates',hidden:true});
  }
  const dates=rawDates(cache);
  const info=stampInfo(cache,session);
  if(info)dates.prepend(el('strong',{text:info.full,class:info.warning?'pilot-age needs-review':'pilot-age'}));
  return dates;
}
