// A transferred page still belongs to the original host. Never reconstruct
// its listeners or serialize entered values to carry them between documents.
function tabEditors({area,bind,back,backAll,held,offsets,focus,visit}){
 const parked=new Map(), transferred=new WeakSet(),watched=new WeakSet();
 function watch(node){
   transferred.add(node);
   if(watched.has(node))return;
   watched.add(node);
   node.addEventListener('input',e=>{
     if(node.ownerDocument===document||!e.target.closest('.form-grid'))return;
     if(node===content)dirtyEditor=true;
     else for(const view of parked.values())if(view.node===node)view.dirty=true;
     reportEditor()
   })
 }
 function applyFrame(frame){
   for(const v of parked.values()){
     v.node.pilotFrame=frame;
     v.node.dispatchEvent(new CustomEvent('pilot:frame',{detail:frame}))
   }
 }
 function unsaved(){
   for(const [id,v] of parked){
     if(['records','interventions'].includes(id))continue;
     for(const form of v.node.querySelectorAll('.form-grid')){
       if(form.pilotHasUnsavedChanges?form.pilotHasUnsavedChanges():v.dirty)return true
     }
   }
   return false
 }
 async function dispose(id){
   back(id,null,true);
   const v=parked.get(id);
   if(!v)return;
   if(v.saving)return v.saving;
   v.saving=Promise.resolve().then(()=>v.cleanup?.()).then(()=>{
     v.controller?.abort();
     if(parked.get(id)===v){parked.delete(id);reportEditor()}
   }).finally(()=>{v.saving=null});
   return v.saving
 }
 async function flushAll(){
   backAll(true);
   for(const id of [...parked.keys()])await dispose(id)
 }
 function expire(){
   backAll(true);
   for(const v of parked.values())v.controller?.abort();
   parked.clear();transferred.delete(content)
 }
 async function leave(id,nextParams,options){
   if(Object.keys(nextParams).length||options.preserveScroll||parked.get(id)?.saving)await dispose(id);
   const item=held.get(current);
   if(id!==current&&transferred.has(content)&&!rendering&&!cleanupPending){
     if(item&&!item.box?.isConnected)back(current,null,true);
     const slot=item?.box?.isConnected?item.box:content;
     const next=el('div',{id:'content',tabIndex:-1});
     bind(next);
     parked.set(current,{node:content,controller,cleanup,params,dirty:dirtyEditor,
       rev:state.session.revision,restore:offsets(content),scroll:area.scrollTop});
     slot.replaceWith(next);content=next;
     controller=cleanup=null;dirtyEditor=false;
     return
   }
   back(current,null,true);
   await flushCurrentPage(true);transferred.delete(content)
 }
 function deposit(item,restore){
   const v=parked.get(item.id);
   if(!v||v.node!==item.node)return;
   v.restore=restore;v.scroll=item.work.scrollTop;
   document.adoptNode(item.node);
   item.node.dispatchEvent(new Event('pilot:document'))
 }
 function resume(id){
   const v=parked.get(id);
   if(!v)return false;
   parked.delete(id);
   if(v.controller?.signal.aborted||v.rev!==state.session.revision||v.saving){
     v.controller?.abort();return false
   }
   controller?.abort();controller=v.controller;params=v.params;cleanup=v.cleanup;dirtyEditor=v.dirty;
   content.replaceWith(v.node);content=v.node;content.dispatchEvent(new Event('pilot:document'));
   area.scrollTop=v.scroll;v.restore();updatePageContext();reportEditor();visit();
   return true
 }
 async function refresh(signal){
   for(const v of parked.values()){
     if(v.controller?.signal===signal&&!signal.aborted&&!v.saving&&v.rev===state.session.revision)return v.cleanup?.refresh?.()
   }
 }
 return {focus,applyFrame,leave,resume,refresh,dispose,flushAll,expire,unsaved,deposit,
   transferred:watch}
}
