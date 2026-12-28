// Reader adapted from BrowserObjectArchive.ReadObjectList (6.3.1).
// Navigation, policy, storage, search and export remain in Rust.
arg => {
  const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
  const txt=e=>(e?.innerText||'').trim();
  if(location.origin+location.pathname!==arg.baseUrl)throw Error('adresse');
  const owners=[...document.querySelectorAll('form[data-search-itemtype],form[name^="massform"]')].filter(e=>visible(e)&&
    (e.dataset.searchItemtype||e.name.slice(8)).toLowerCase()===arg.key);
  if(owners.length>1)throw Error('liste');
  const owner=owners[0]||document;
  // GLPI 9.5 can omit the mass-action form for a read-only profile.
  // In that case the URL, the unique legacy result table, row IDs and
  // pager ranges must together identify the list.
  const tables=[...owner.querySelectorAll(owners.length?'table.search-results,table.tab_cadrehov,table.tab_cadre_fixehov':'table.tab_cadrehov,table.tab_cadre_fixehov')].filter(visible);
  if(tables.length!==1)throw Error('tableau');
  const table=tables[0], legacy=!owners.length||!owner.hasAttribute('data-count');
  let start,total,size;
  if(legacy){
    const pagers=[...document.querySelectorAll('table.tab_cadre_pager')].filter(visible);
    const ranges=pagers.flatMap(p=>[...p.querySelectorAll('td.b')].map(e=>(txt(e).match(/\d[\d \u00a0\u202f]*/g)||[]).map(v=>Number(v.replace(/\s/g,''))))).filter(a=>a.length===3);
    const limits=pagers.flatMap(p=>[...p.querySelectorAll('[name=glpilist_limit]')].map(e=>Number(e.value)));
    if(!ranges.length||!limits.length||ranges.some(r=>r.join()!==ranges[0].join())||limits.some(v=>v!==limits[0]))throw Error('plage');
    [start,,total]=ranges[0]; start=total===0?0:start-1;size=limits[0];
    if(ranges[0][1]!==Math.min(total,start+size))throw Error('plage');
  }else{
    const number=n=>/^\d+$/.test(owner.dataset[n]||'')?Number(owner.dataset[n]):-1;
    start=number('start');total=number('count');size=number('limit');
  }
  if(![start,total,size].every(Number.isSafeInteger)||size<1||total<0||start>total)throw Error('plage');
  const heading=[...table.querySelectorAll('thead tr')].filter(r=>r.closest('table')===table);
  if(heading.length!==1)throw Error('colonnes');
  const columns=[...heading[0].cells];
  if(columns.length>500||columns.some(c=>c.colSpan!==1))throw Error('colonnes');
  const sensitive=/mot de passe|password|passphrase|secret|(?:api|access|auth|private|privée?|ssh|session)[ -]?(?:token|key|cl[ée])|cl[ée][ -](?:api|privée?|ssh|accès)|jeton|token/i;
  const keep=columns.map((e,i)=>({i,h:txt(e)})).filter(({i,h})=>visible(columns[i])&&h&&!sensitive.test(h));
  if(!keep.length)throw Error('colonnes');
  const Headers=keep.map(x=>x.h);
  const base=new URL(arg.baseUrl), path=base.pathname.slice(0,-4)+'.form.php';
  const Rows=[];let chars=0;
  for(const row of table.tBodies.length?[...table.tBodies].flatMap(b=>[...b.rows]):[]){
    if(!visible(row)||[...row.cells].every(c=>c.localName==='th'))continue;
    const links=[...row.querySelectorAll('a[href]')].filter(a=>a.closest('tr')===row && visible(a)).map(a=>[a,new URL(a.href,document.baseURI)])
      .filter(([a,u])=>u.origin===base.origin&&u.pathname===path&&!u.username&&!u.password&&u.searchParams.getAll('id').length===1&&/^[1-9]\d{0,19}$/.test(u.searchParams.get('id')));
    if(!links.length&&total===0)continue;
    if(!links.length||row.cells.length!==columns.length||new Set(links.map(([,u])=>u.searchParams.get('id'))).size!==1)throw Error('identité');
    const Cells=keep.map(x=>txt(row.cells[x.i]));
    const safeLink=links.find(([a])=>keep.some(({i})=>row.cells[i].contains(a)));
    if (!safeLink) throw Error('identité');
    const Title=txt(safeLink[0]).slice(0,1000);
    chars+=Cells.reduce((n,x)=>n+x.length,0);
    if(chars>1000000)throw Error('volume de page');
    Rows.push({Id:links[0][1].searchParams.get('id'),Title,Cells});
  }
  if(Rows.length!==Math.min(size,total-start)||new Set(Rows.map(r=>r.Id)).size!==Rows.length)throw Error('couverture');
  const forms=[...document.querySelectorAll('form[name^="searchform" i],form.search-form-container')].filter(f=>new URL(f.action||location.href,document.baseURI).pathname===base.pathname);
  const context=[...document.querySelectorAll('#header_top,#c_ssmenu2,body>.page>header.navbar,body>.page>aside.navbar')].map(txt);
  const profile=[...document.querySelectorAll('select[name=newprofile],select[name=active_entity],input[name=newprofile],input[name=profiles_id],input[name=active_entity]')].map(e=>[e.name,e.value]);
  if(!context.some(Boolean)&&!profile.length)throw Error('périmètre');
  const filters=forms.flatMap(f=>[...f.elements].filter(e=>/^(?:meta)?criteria\[|^(?:is_deleted|savedsearches_id|sort|order)(?:\[|$)/.test(e.name)).map(e=>[e.name,e.value]));
  return {Start:start,Total:total,PageSize:size,Scope:JSON.stringify([context,profile,filters,Headers,arg.includeFields]),Headers,Rows};
}
