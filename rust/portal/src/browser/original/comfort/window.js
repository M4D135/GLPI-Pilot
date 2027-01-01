
// Move the actual editor, including its listeners. The parent keeps the only
// session and bridge. Returning precedes navigation, disposal and modal UI.
function tabWindow({shell,area,tabs,allowed,caption,move,close}){
 let held=null,lastFocus=null;
 const remember=e=>{if(content.contains(e.target))lastFocus=e.target};
 content.addEventListener('focusin',remember);
 function offsets(root){
   const saved=[root,...root.querySelectorAll('*')].filter(n=>n.scrollTop||n.scrollLeft).map(n=>[n,n.scrollLeft,n.scrollTop]);
   return ()=>{for(const [n,x,y] of saved){n.scrollLeft=x;n.scrollTop=y}}
 }
 function focusEditor(fallback){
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
 function back(to,quiet=false){
   const item=held;if(!item)return;
   held=null;mark();clearInterval(item.timer);item.theme?.disconnect();
   const {box,child,work,id}=item;
   if(box?.isConnected){
     // WM_CLOSE can arrive while a different field has the caret in the owner.
     const preserve=editing(),restore=offsets(content),scroll=work.scrollTop;
     box.replaceWith(content);content.dispatchEvent(new Event('pilot:document'));area.scrollTop=scroll;restore();
     if(!quiet&&!preserve&&!editing())focusEditor(tabs.querySelector('[data-tab][aria-current]'));
   }
   if(!child.closed)child.close();
   if(!quiet&&Number.isInteger(to)&&allowed())move(id,to);
 }
 function wire(item,label){
   let drag;
   const stop=()=>{drag=null;mark()};
   const child=item.child;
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
     if(target)back(item.order.indexOf(target))
   });
   label.addEventListener('lostpointercapture',stop);
   child.addEventListener('blur',stop);
   child.addEventListener('keydown',e=>{
     if(e.key==='Escape')stop();
     if(e.altKey&&!e.ctrlKey&&!e.metaKey&&e.key.toLowerCase()==='r'){e.preventDefault();back()}
   },true);
   child.addEventListener('pagehide',()=>{if(held===item)back()}, {once:true});
 }
 function mount(item){
   const {child,id}=item,d=child.document;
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
   const header=el('header',{class:'gp-window-title'},label,button('Rattacher',()=>back()));
   const box=el('section',{class:'gp-return'},icon('external'),el('strong',{text:caption(id)+' · Fenêtre interactive'}),
      button('Rattacher ici',()=>back()),el('small',{text:'Alt + R pour réunir. L’ouverture d’une autre section rappelle cet onglet.'}));
   frame.append(header,work);app.append(frame);d.body.append(app);
   item.work=work;item.box=box;
   wire(item,label);
   item.install=()=>{
     if(!links.every(n=>n.sheet))return;
     if(held!==item||!allowed())return;
     const restore=offsets(content),scroll=area.scrollTop;
     // Document adoption restarts CSS entry animations, including the blur.
     content.querySelector(':scope>.page-content')?.classList.remove('page-enter');
     content.replaceWith(box);work.append(content);content.dispatchEvent(new Event('pilot:document'));work.scrollTop=scroll;restore();
     focusEditor(label);item.install=null;
   }
 }
 function open(order){
   if(held||!allowed())return;
   if(!navigator.userActivation.isActive){notify('Utilisez le menu de l’onglet pour le détacher.');return}
   close();
   const id=current,rev=state.session.revision;
   const child=window.open('about:blank','GLPI_'+id+'_'+rev,'popup,width=1180,height=760');
   const fail=()=>{back();notify('Fenêtre indisponible. L’onglet reste dans le bureau.','danger')};
   if(!child){fail();return}
   const item=held={id,rev,child,order},start=performance.now();
   item.timer=setInterval(()=>{
     if(held!==item)return;
     if(child.closed||current!==id||rev!==state.session.revision||!allowed()){back(null,true);return}
     if(!item.box?.isConnected&&performance.now()-start>9500){fail();return}
     try{
       if(!item.box&&child.document?.body&&child.location.href==='about:blank'&&child.opener===window)mount(item);
       item.install?.()
     }catch{fail()}
   },40)
 }
 window.addEventListener('pilot:recall',()=>back());
 window.addEventListener('pagehide',()=>back(null,true));
 return {open,back,active:()=>!!held}
}
