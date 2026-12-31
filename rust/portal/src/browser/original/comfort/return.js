 // A bookmark belongs to this in-memory search view, never to the saved
 // query, URL or the GLPI request. The native list owns identity and scope.
 const bookmark=recordBookmarks.get(view)||{};
 recordBookmarks.set(view,bookmark);
 let relocated; // undefined = no move, null = do not reuse the previous focus key
 function rememberCell(row,column){
  lastCell={row,column};
  bookmark.cell=lastCell;
  bookmark.row=row;
 }
 function keepTicket(row){
  if(row!==null){
   if(relocated&&relocated.row!==row)relocated=undefined;
   if(bookmark.cell?.row!==row){bookmark.cell=null;lastCell=null;}
   bookmark.row=row;
  }
 }
 function returnedKey(fallback){
  if(relocated===undefined)return fallback;
  if(relocated===null||relocated.row!==activeRow)return null;
  const {row,column}=relocated;
  const keys=[column!=null?'cell-'+row+'-'+column:null,'open-'+row,'row-'+row];
  const nodes=[...grid.querySelectorAll('[data-focus-key]')];
  return keys.find(key=>key!=null&&nodes.some(node=>node.dataset.focusKey===key))||null;
 }
 function showReturned(){
  const target=returnedKey(null);
  if(!target||suspended||signal.aborted||!grid.getClientRects().length)return;
  const item=[...grid.querySelectorAll('[data-focus-key]')].find(node=>node.dataset.focusKey===target);
  if(!item)return;
  const focused=document.activeElement;
  if(focused!==document.body&&!grid.contains(focused))return;
  item.focus({preventScroll:true});
  item.scrollIntoView({block:'nearest',inline:'nearest'});
  persistGrid();relocated=undefined;
 }
 async function followCollection(args,requestSignal){
  const next=state.session.revision;
  const prior=lastCell||bookmark.cell, row=suspended?activeRow:(bookmark.row??activeRow??prior?.row);
  const header=prior&&row===prior.row?view.headers?.[prior.column]:null;
  const chosen=[...view.selected].map(i=>view.numbers.get(i)).filter(Boolean);
  const number=row==null?null:view.numbers.get(row)||null;
  const anchor={scope:bookmark.scope||null,number,header:header||null};
  // Reuse the pinned UI's column-name mapping for the new query. No
  // requested number is resolved in this preliminary schema probe.
  const probe=await api.call('records.list',{limit:1,revision:next},{signal:requestSignal});
  const headers=view.headers||probe.headers,follow=rule=>({...rule,column:probe.headers.indexOf(headers[rule.column])});
  args.transform={filters:view.transform.filters.map(follow).filter(rule=>rule.column>=0),sorts:view.transform.sorts.map(follow).filter(rule=>rule.column>=0)};
  args.revision=next;args.offset=0;args.indices=undefined;
  return {anchor,chosen,row};
 }
 function acceptCollection(move,args,next){
  const {chosen,row}=move, found=next.numberRows||{}, position=next.returnTo;
  const previous=view.selected.size;
  view.numbers=new Map(chosen.filter(n=>found[n]!=null).map(n=>[found[n],n]));
  view.selected=new Set(view.numbers.keys());
  view.transform=args.transform;
  view.offset=args.offset=next.offset;
  view.scrollTop=0;
  activeRow=position?.rowIndex??null;
  activeNumber=activeRow==null?'':move.anchor.number;
  lastCell=position?.column!=null?{row:activeRow,column:position.column}:null;
  bookmark.row=activeRow;bookmark.cell=lastCell;
  relocated=activeRow==null?null:{row:activeRow,column:position.column};
  columnDrafts.clear();
  if(indices){indices=null;view.locationScope=null;notify('La liste a été actualisée. Elle montre de nouveau tous les tickets.','info');}
  const notices={
   missing:'Le ticket ne figure plus dans le relevé.',
   ambiguous:'Le numéro du ticket apparaît plusieurs fois. Sélectionnez la bonne ligne.',
   filtered:'Le ticket ne figure plus dans la recherche actuelle.',
   changed:'La source, le profil ou le périmètre a changé. Sélectionnez le ticket dans la nouvelle liste.',
   none:'Cette ligne n’avait pas de numéro de ticket unique. Sélectionnez-la à nouveau.'
  };
  if(row!=null&&activeRow==null)notify(notices[position?.state]||notices.changed,'warning');
  if(previous>view.selected.size)notify(formatNumber(previous-view.selected.size)+' sélection(s) sans correspondance unique dans la liste actualisée.','warning');
  revision=view.revision=next.revision;committedArgs=null;
 }
 async function fetchRecordPage(){
  readController?.abort();readController=new AbortController();
  const generation=++serial, requestSignal=AbortSignal.any([signal,readController.signal]);
  const args=structuredClone(scopeArgs());
  const current=state.session.revision;
  const fresh=()=>!requestSignal.aborted&&generation===serial&&current===state.session.revision;
  const changed=current!==(bookmark.revision??view.revision??revision)||current!==revision;
  const move=changed?await followCollection(args,requestSignal):null;
  if(!fresh())return;
  const payload={...args,rememberPosition:true};
  if(move){payload.numbers=move.chosen;payload.returnTo=move.anchor;}
  const next=await api.call('records.list',payload,{signal:requestSignal});
  if(!fresh()||next.revision!==current)return;
  if(move)acceptCollection(move,args,next);
  else if(bookmark.scope&&bookmark.scope!==next.returnScope){
   relocated=null;activeRow=null;activeNumber='';lastCell=null;
   bookmark.cell=null;bookmark.row=null;view.numbers.clear();
   if(view.selected.size){view.selected.clear();notify('Le périmètre a changé. La sélection a été retirée.','info');}
  }
  bookmark.scope=next.returnScope;bookmark.revision=next.revision;
  return {args,next};
 }
