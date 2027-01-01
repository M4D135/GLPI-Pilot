// Each native frame gets the original page. Only the owner holds the bridge.
function tabWindow({shell,area,tabs,allowed,caption,move,index,close,bindContent,visit}){
 const held=new Map(),last=new WeakMap();
 let focusTurn=0;
 const editors=tabEditors({area,bind,back,backAll,held,offsets,focus,visit});
 function bind(node){
   bindContent(node);
   node.addEventListener('focusin',e=>last.set(node,e.target))
 }
 bind(content);
 function offsets(root){
   const saved=[root,...root.querySelectorAll('*')].filter(n=>n.scrollTop||n.scrollLeft).map(n=>[n,n.scrollLeft,n.scrollTop]);
   return ()=>{for(const [n,x,y] of saved){n.scrollLeft=x;n.scrollTop=y}}
 }
 function focusEditor(content,fallback){
   const lastFocus=last.get(content);
   const doc=content.ownerDocument;
   if(lastFocus&&content.contains(lastFocus)&&lastFocus.getClientRects().length){
     lastFocus.focus({preventScroll:true});
     if(doc.activeElement===lastFocus)return
   }
   fallback?.focus({preventScroll:true})
 }
 function editing(){
   const field=document.activeElement;
   return document.querySelector('dialog[open],[aria-modal=true]:not([hidden])')||
      field?.isContentEditable||field?.matches('input,textarea,select,[role=textbox]')||
      field?.closest('.gp-popup:not([hidden])')
 }
 function mark(){tabs.querySelectorAll('.gp-insert').forEach(n=>n.classList.remove('gp-insert'))}
 function paint(){
   for(const id of [...held.keys()])if(!caption(id))back(id,null,true);
   for(const button of tabs.querySelectorAll('[data-tab]')){
     const id=button.dataset.tab,item=held.get(id),badge=button.querySelector('.gp-out');
     if(item&&!badge){
       const glyph=icon('external');glyph.classList.add('gp-out');button.append(glyph)
     }
     if(!item)badge?.remove();
     button.setAttribute('aria-label',caption(id)+(item?' · Activer la fenêtre détachée':''))
   }
   for(const item of held.values())if(item.box){
     item.box.querySelector('small').textContent=held.size+' fenêtre'+(held.size>1?'s détachées':' détachée')+' · Alt + R ici pour tout rattacher. Dans une fenêtre, Alt + Espace permet de choisir son écran.'
   }
 }
 async function activate(item){
   const turn=++focusTurn,{id,rev}=item;
   const pending=()=>focusTurn===turn&&held.get(id)===item&&state.session.revision===rev;
   try{
     // Never repeat the activation. Read the OS result after the GUI has
     // processed its activation messages. A later gesture wins.
     for(const wait of [0,60,120,240]){
       if(wait)await new Promise(resolve=>setTimeout(resolve,wait));
       if(!pending())return;
       const answer=await sessionApi.call('pilot.desktop',{revision:rev,request:{op:wait?'foreground':'focus',tab:id}});
       if(!pending()||answer?.focused)return
     }
     notify('Windows a conservé le premier plan. Sélectionnez la fenêtre '+caption(id)+' avec Alt + Tab.','info')
   }catch{if(pending())back(id,null,true)}
 }
 function focus(id){
   const item=held.get(id);
   if(!item)return false;
   if(item.rev!==state.session.revision||item.child.closed){back(id,null,true);return false}
   close();
   if(window.chrome?.webview)activate(item);
   else item.child.focus();
   return true
 }
 function backAll(quiet=false){
   for(const id of [...held.keys()])back(id,null,quiet)
 }
 function back(id=current,to,quiet=false){
   const item=held.get(id);if(!item)return;
   if(source===item)source=null;
   held.delete(id);mark();clearInterval(item.timer);item.theme?.disconnect();
   const {box,child,work,node}=item;
   if(box?.isConnected){
     // An unrelated WM_CLOSE must not take the caret from the operator.
     const preserve=editing(),restore=offsets(node),scroll=work.scrollTop;
     box.replaceWith(node);node.dispatchEvent(new Event('pilot:document'));area.scrollTop=scroll;restore();
     if(!quiet&&!preserve&&!editing())focusEditor(node,tabs.querySelector('[data-tab][aria-current]'))
   }else if(item.mounted)editors.deposit(item,offsets(node));
   if(!child.closed){
     for(const dialog of [...child.document.querySelectorAll('dialog[open]')].reverse()){
       dialog.dispatchEvent(new Event('cancel',{cancelable:true}))
     }
     child.close()
   }
   paint();
   if(!quiet&&Number.isInteger(to)&&allowed())move(id,to)
 }
 function wire(item,label){
   let drag;
   const stop=()=>{drag=null;mark()};
   const child=item.child;
   for(const event of ['pointerdown','keydown','contextmenu']){
     child.addEventListener(event,()=>{source=item},true)
   }
   label.addEventListener('pointerdown',e=>{
     if(e.button!==0)return;
     label.setPointerCapture(e.pointerId);
     drag={id:e.pointerId,x:e.screenX,y:e.screenY}
   });
   label.addEventListener('pointermove',e=>{
     if(!drag||drag.id!==e.pointerId)return;
     mark();drag.to=null;
     if(Math.hypot(e.screenX-drag.x,e.screenY-drag.y)<7)return;
     const r=tabs.getBoundingClientRect(),x=e.screenX-window.screenX,y=e.screenY-window.screenY-(window.outerHeight-window.innerHeight);
     if(x<r.left||x>r.right||y<r.top||y>r.bottom)return;
     const entries=Array.from(tabs.querySelectorAll('.gp-tab'));
     const target=entries.find(n=>x<=n.getBoundingClientRect().right)||entries.at(-1);
     if(target){target.classList.add('gp-insert');drag.to=target.querySelector('[data-tab]').dataset.tab}
   });
   label.addEventListener('pointerup',e=>{
     if(drag?.id!==e.pointerId)return;
     const target=drag.to;stop();
     if(target)back(item.id,index(target))
   });
   label.addEventListener('lostpointercapture',stop);
   child.addEventListener('blur',stop);
   child.addEventListener('keydown',e=>{
     if(e.key==='Escape')stop();
     if(e.altKey&&!e.ctrlKey&&!e.metaKey&&e.key.toLowerCase()==='r'){e.preventDefault();back(item.id)}
   },true);
   child.addEventListener('pagehide',()=>{if(held.get(item.id)===item)back(item.id)}, {once:true});
 }
 function mount(item){
   const {child,id,node}=item,d=child.document;
   d.title=caption(id)+' · GLPI Pilot';d.documentElement.lang='fr';
   const sync=()=>{
     for(const a of document.documentElement.attributes)if(a.name==='class'||a.name==='style'||a.name.startsWith('data-'))d.documentElement.setAttribute(a.name,a.value);
     d.body.className=document.body.className
   };
   sync();item.theme=new MutationObserver(sync);
   item.theme.observe(document.documentElement,{attributes:true});
   const links=[];
   for(const s of document.querySelectorAll('head link[rel=stylesheet],head style')){
     const n=s.cloneNode(true);
     if(s.href){n.href=s.href;links.push(n)}
     d.head.append(n)
   }
   const frame=shell.cloneNode(false),app=el('div',{id:'app'}),work=area.cloneNode(false);
   frame.classList.add('gp-window');
   const label=el('strong',{tabIndex:-1,text:'GLPI Pilot  /  '+caption(id),title:'Glisser ce titre vers la barre des onglets'});
   const button=(text,handler)=>el('button',{type:'button',onClick:handler},icon('copy'),text);
   const header=el('header',{class:'gp-window-title'},label,button('Rattacher',()=>back(id)));
   const box=el('section',{class:'gp-return'},icon('external'),el('strong',{text:caption(id)+' · Fenêtre interactive'}),
      el('button',{type:'button',onClick:()=>focus(id)},icon('external'),'Activer la fenêtre'),button('Rattacher ici',()=>back(id)),el('small'));
   frame.append(header,work);app.append(frame);d.body.append(app);
   item.work=work;item.box=box;
   wire(item,label);
   item.install=()=>{
     if(!links.every(n=>n.sheet))return;
     if(held.get(id)!==item||!allowed()||content!==node)return;
     const restore=offsets(node),scroll=area.scrollTop;
     // Document adoption restarts CSS entry animations, including the blur.
     node.querySelector(':scope>.page-content')?.classList.remove('page-enter');
     node.replaceWith(box);work.append(node);node.dispatchEvent(new Event('pilot:document'));work.scrollTop=scroll;restore();
     editors.transferred(node);item.mounted=true;item.install=null;paint();focusEditor(node,label);
   }
 }
 function open(resuming=false){
   if(!allowed()||focus(current))return;
   if(resuming!==true&&!navigator.userActivation.isActive){notify('Utilisez le menu de l’onglet pour le détacher.');return}
   close();
   const id=current,rev=state.session.revision;
   const child=window.open('about:blank','GLPI_'+id+'_'+rev,'popup,width=1180,height=760');
   const fail=()=>{back(id);notify('Fenêtre indisponible. L’onglet reste dans le bureau.','danger')};
   if(!child){fail();return}
   const item={id,rev,child,node:content},start=performance.now();
   held.set(id,item);
   item.timer=setInterval(()=>{
     if(held.get(id)!==item)return;
     if(child.closed||rev!==state.session.revision){back(id,null,true);return}
     if(item.mounted)return;
     if(current!==id||performance.now()-start>9500){fail();return}
     try{
       if(!item.box&&child.document?.body&&child.location.href==='about:blank'&&child.opener===window)mount(item);
       item.install?.()
     }catch{fail()}
   },40)
 }
 // Menus and editors belong to the window where the gesture took place.
 // Their callbacks still go through the sole bridge and native confirmations.
 let source;
 for(const event of ['pointerdown','keydown','contextmenu']){
   window.addEventListener(event,()=>{source=null},true)
 }
 document.pilotDialogOwner=()=>{
   if(!source||held.get(source.id)!==source||source.child.closed||source.rev!==state.session.revision||
      changingContext||profileReloading||document.querySelector('dialog[open]'))return document;
   return source.child.document
 };
 window.addEventListener('pilot:recall',e=>{if(held.has(e.detail))back(e.detail)});
 window.addEventListener('pagehide',()=>backAll(true));
 return {...editors,paint,open,back,backAll,mounted:id=>!!held.get(id)?.mounted,count:()=>held.size,active:(id=current)=>held.has(id)}
}
