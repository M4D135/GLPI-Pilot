

// Optional compact layout. Keep the 6.4 layout on every new window.
const densityClass = 'pilot-dense-tickets';
function denseMenuAction(action, grid, paint) {
  const page = document.documentElement;
  const dense = page.classList.contains(densityClass);
  return action(dense ? 'Revenir à la présentation 6.4' : 'Affichage compact sur portable', () => {
    page.classList.toggle(densityClass, !dense);
    paint();
    const tools = grid.closest('.tickets-source-list')?.querySelector('.tickets-search-rail .button:last-child');
    tools?.focus({preventScroll:true});
  }, {attributes:{dataset:{pilotDensity:'toggle'},'aria-pressed':String(dense)}});
}

function compactRows(grid) {
  if (!document.documentElement.classList.contains(densityClass) || !grid.classList.contains('tickets-compact-grid')) return;
  for (const row of grid.querySelectorAll('tbody tr')) {
    const identity = row.querySelector('.tickets-list-identity');
    const context = row.querySelector('.tickets-list-context');
    if (!identity || !context || context.querySelector('.pilot-row-details')) continue;
    const title = identity.querySelector('.tickets-list-title');
    if (title) title.title = title.textContent;
    const meta = identity.querySelector('.tickets-row-meta');
    const items = [...context.children].slice(1);
    const details = document.createElement('details');
    details.className = 'pilot-row-details';
    const summary = document.createElement('summary');
    summary.textContent = 'Détails';
    const number = identity.querySelector('.tickets-row-id')?.textContent || '';
    summary.setAttribute('aria-label', 'Détails et actions ' + number);
    details.append(summary);
    if (meta) details.append(meta);
    details.append(...items);
    details.addEventListener('click', event => event.stopPropagation());
    details.addEventListener('keydown', event => {
      event.stopPropagation();
      if (event.key === 'Escape' && details.open) {
        details.open = false;
        summary.focus();
      }
    });
    context.append(details);
  }
}

import {permitsDesk} from '../command-palette.js';
const markWatchers=new WeakMap();

async function pendingDrafts(ctx,revision) {
  const valid=()=>!ctx.signal?.aborted&&permitsDesk(ctx.state.session)&&ctx.state.session.revision===revision;
  if(!valid())throw new DOMException('Relevé changé','AbortError');
  const {items}=await ctx.api.call('pilot.draft',{revision,action:'list',payload:{}},{signal:ctx.signal});
  if(!valid())throw new DOMException('Relevé changé','AbortError');
  return items;
}

export function pendingRepliesAction(action,ctx,revision) {
  if(!permitsDesk(ctx.state.session))return null;
  return action('Mes réponses en cours',async()=>{
    const drafts=await pendingDrafts(ctx,revision);
    const indices=[...new Set(drafts.filter(d=>d.visibility==='public').map(d=>d.rowIndex))];
    if(!indices.length){ctx.notify('Aucun projet de réponse publique dans le relevé actuel.');return;}
    return ctx.navigate('records',{indices,revision});
  });
}

export function watchDraftMarks(ctx,grid,revision) {
  if(!permitsDesk(ctx.state.session))return;
  let watch=markWatchers.get(grid);
  if(!watch){
    watch={serial:0};
    markWatchers.set(grid,watch);
    const refresh=async()=>{
      const generation=++watch.serial;
      grid.querySelectorAll('[data-draft-mark]').forEach(n=>n.remove());
      try{
        const items=await pendingDrafts(ctx,watch.revision);
        if(!grid.isConnected||generation!==watch.serial)return;
        const byIndex=new Map();
        for(const item of items){
          if(!byIndex.has(item.rowIndex))byIndex.set(item.rowIndex,[]);
          byIndex.get(item.rowIndex).push(item);
        }
        for(const row of grid.querySelectorAll('tbody tr[data-focus-key]')){
          const key=row.dataset.focusKey;
          if(!/^row-[0-9]+$/.test(key))continue;
          const matches=byIndex.get(Number(key.slice(4)));
          if(!matches?.length)continue;
          const mark=badge(matches.length===1?'Brouillon':matches.length+' brouillons','info');
          mark.dataset.draftMark='true';
          mark.title='Reprendre avec Ctrl+K · Brouillons · #'+matches[0].ticket;
          (row.querySelector('.tickets-list-reference')||row.querySelector('.tickets-cache-cell'))?.append(mark);
        }
      }catch{
        // Never keep a mark after a failed read. The explicit menu reports the error.
      }
    };
    watch.reload=()=>{clearTimeout(watch.timer);watch.serial++;watch.timer=setTimeout(refresh,100);};
    window.addEventListener('pilot:drafts-changed',watch.reload,{signal:ctx.signal});
    ctx.signal?.addEventListener('abort',()=>{
      clearTimeout(watch.timer);watch.serial++;
      grid.querySelectorAll('[data-draft-mark]').forEach(n=>n.remove());
    },{once:true});
  }
  watch.revision=revision;
  watch.reload();
}
